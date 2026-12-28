using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using MiniScreen.Core;

namespace MiniScreen.Live;

/// <summary>
/// Тема, которую рисует компьютер и шлёт на экран картинкой: переключение мгновенное,
/// без загрузки темы самим экраном. Перерисовывается, только когда сменилась тема или пришли новые данные.
/// </summary>
public sealed unsafe class ThemePicture : ILayered
{
    public const string Source = "themes";

    private readonly Engine _engine;
    private readonly Func<string> _shown;
    private readonly Stopwatch _age = new();
    private Scaler? _scaler;
    private string? _id;
    private long _beat;

    private const double SlideSeconds = 0.6, GlideSeconds = 0.9;
    private const int FrameMs = 33; // с анимацией — тридцать кадров в секунду

    private readonly Func<bool> _animate;
    private readonly Func<int> _gameFrames;
    private readonly Stopwatch _clock = Stopwatch.StartNew(), _gliding = new();
    private Dictionary<string, object> _from = new(), _to = new();
    private long _read = -1;
    private bool _moves;
    private readonly Func<bool> _slide;
    private readonly Stopwatch _moving = new();
    private byte[] _old = new byte[FrameCodec.Width * FrameCodec.Height * 4], _new = new byte[FrameCodec.Width * FrameCodec.Height * 4];

    /// <summary>Экран не умеет слои: до перезапуска программы шлём кадры целиком.</summary>
    public static volatile bool NoLayers;

    private int _turn; // 0 — без перелистывания, 1 — вперёд, 2 — назад
    private bool _back;

    public byte[]? Backdrop { get; private set; }

    public byte[] Items { get; private set; } = Array.Empty<byte>();

    public ScreenEffects? Effects { get; private set; }

    public byte[]? Preview()
    {
        if (Effects is null || _id is not { } id) return null;
        var picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];
        using var bitmap = _engine.Render(_engine.Layouts.Get(id), true, null, _clock.Elapsed.TotalSeconds + 1);
        using var scaler = new Bitmap(FrameCodec.Width, FrameCodec.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaler)) g.DrawImage(bitmap, 0, 0, FrameCodec.Width, FrameCodec.Height);
        var data = scaler.LockBits(new Rectangle(0, 0, scaler.Width, scaler.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { System.Runtime.InteropServices.Marshal.Copy(data.Scan0, picture, 0, picture.Length); }
        finally { scaler.UnlockBits(data); }
        return picture;
    }

    private readonly Func<bool> _screenDraws;
    private (string? Id, long Beat) _sent;

    public int TakeTurn() => (_turn, _turn = 0).Item1;

    /// <param name="slide">Перелистывать ли темы вбок при смене.</param>
    /// <param name="animate">Живой фон и плавные цифры.</param>
    /// <param name="gameFrames">Кадров в секунду у анимированных тем во время игры, 0 — стоят.</param>
    public ThemePicture(Engine engine, Func<string> shown, Func<bool> slide, Func<bool> animate, Func<int> gameFrames, Func<int>? rotation = null, Func<bool>? screenDraws = null) =>
        (_engine, _shown, _slide, _animate, _gameFrames, _rotation, _screenDraws) =
        (engine, shown, slide, animate, gameFrames, rotation ?? (() => 0), screenDraws ?? (() => true));

    /// <summary>Как стоит экран: 0, 90, 180 или 270 градусов.</summary>
    private readonly Func<int> _rotation;
    private int _turned;

    public bool Grab(byte[] output)
    {
        var (id, beat) = (_shown(), _engine.Beat);
        if (_engine.Effect is { } effect) return Play(effect, id, output);
        // Вентиляторы и пламя экран рисует сам (IOnScreen), остальное движущееся — только в полном кадре.
        var moves = _engine.Layouts.Get(id).Widgets.Select(w => _engine.Widgets.GetValueOrDefault(w.Type)).Where(w => w is IAnimated).ToList();
        var spins = moves.Count > 0;
        // Во время тревоги о перегреве всё рисует компьютер: плашка должна лежать поверх.
        var onScreen = spins && moves.All(w => w is IOnScreen) && _screenDraws() &&
                       Engine.AlertText(_engine.Data, _engine.CpuAlert, _engine.GpuAlert).Length == 0;
        if (_turned != _rotation()) { _turned = _rotation(); _age.Reset(); _moving.Reset(); } // повернули — рисуем сразу
        // Слои двигает сам экран и повернуть их не может: в повёрнутом виде шлём кадры целиком.
        if (_animate() && !NoLayers && (!spins || onScreen) && _turned == 0) return Layer(output, id, beat, onScreen);
        Backdrop = null;
        Effects = null;
        if (_moving.IsRunning) return Slide(output);
        // Раз в секунду перерисовываем и без новых данных: макет могли поправить в редакторе.
        // Пока идёт игра, кадры нужнее ей: анимированные темы идут реже, остальные стоят.
        var frames = !_engine.Data.ContainsKey("game.fps") ? 1000 / FrameMs : spins ? _gameFrames() : 0;
        _moves = _animate() && frames > 0;
        if (_age.IsRunning && id == _id && _age.ElapsedMilliseconds < (_moves ? 1000 / frames : beat == _beat ? 1000 : 0)) return false;
        var turn = _id is not null && id != _id && _slide();
        (_id, _beat) = (id, beat);
        _age.Restart();
        if (turn) (_old, _new) = (_new, _old);
        // Кадры перевёрнутого экрана уже повёрнуты: сдвиг тоже разворачиваем.
        if (turn) _back = _engine.TakeBack() ^ (_rotation() == 180);
        Render(id, _new);
        if (turn) { _moving.Restart(); return Slide(output); }
        _new.CopyTo(output, 0);
        return true;
    }

    private Effect? _playing;

    /// <summary>Сценка: берёт текущий кадр темы за основу и рисует поверх, пока не кончится.</summary>
    private bool Play(Effect effect, string id, byte[] output)
    {
        Backdrop = null;
        Effects = null;
        if (_playing != effect)
        {
            _playing = effect;
            _moves = true;
            Render(id, _old, turned: false);
        }
        else if (_age.ElapsedMilliseconds < 25) return false;
        _age.Restart();
        var time = effect.Elapsed;
        effect.Draw(_old, output, Math.Min(time, effect.Seconds));
        // Сценки нарисованы для лежачего экрана: вверх ногами переворачиваем их целиком.
        if (_rotation() == 180) System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(output.AsSpan()).Reverse();
        if (time < effect.Seconds) return true;
        effect.Finish();
        if (effect.Hold) return true;
        if (_engine.Effect == effect) _engine.Effect = null;
        _playing = null;
        _age.Reset(); // тему рисуем заново сразу
        return true;
    }

    /// <summary>Только карточки и цифры: перерисовываются, пока числа доезжают, фон крутит сам экран.</summary>
    private bool Layer(byte[] output, string id, long beat, bool onScreen)
    {
        _moving.Reset();
        if (Backdrop is not null && (Effects is not null) == onScreen && _age.IsRunning && id == _id && beat == _beat &&
            _age.ElapsedMilliseconds < 1000) return false;
        if (_id is not null && id != _id && _slide()) _turn = _engine.TakeBack() ? 2 : 1;
        (_id, _beat) = (id, beat);
        _age.Restart();
        var layout = _engine.Layouts.Get(id);
        // Полоски и графики отдаём экрану, когда макет ровно по его размеру: координаты совпадают.
        var moving = (layout.Width, layout.Height) == (FrameCodec.Width, FrameCodec.Height) ? _engine.Moving(layout) : null;
        if (_sent != (id, beat))
        {
            Items = Overlay.Items(moving ?? Array.Empty<ScreenItem>(), _sent.Id == id);
            _sent = (id, beat);
        }
        // Цифры меняются раз в секунду, без «докрутки»: шумные показания иначе мельтешат без остановки.
        var effects = onScreen ? new ScreenEffects() : null;
        using var bitmap = _engine.Render(layout, true, null, 0, overlay: true,
            screenMoves: moving is not null, effects: effects);
        Effects = effects;
        Fit(bitmap, output);
        Backdrop = Describe(layout);
        return true;
    }

    private static byte[] Describe(Layout layout)
    {
        var aurora = layout.Widgets.FirstOrDefault(w => w.Type == "aurora");
        var accent = Motion.Accent(layout);
        var colors = new[]
        {
            Paint.Parse(layout.BackgroundTop), Paint.Parse(layout.BackgroundBottom),
            accent, Color.FromArgb(accent.B, accent.R, accent.G),
            Paint.Parse(aurora?.Str("color1", "#14b8a6") ?? "#000000"),
            Paint.Parse(aurora?.Str("color2", "#6366f1") ?? "#000000"),
            Paint.Parse(aurora?.Str("color3", "#f59e0b") ?? "#000000"),
        };
        var scene = new byte[1 + colors.Length * 3 + 4];
        scene[0] = (byte)(aurora is null ? 0 : 1);
        for (var i = 0; i < colors.Length; i++)
            (scene[1 + i * 3], scene[2 + i * 3], scene[3 + i * 3]) = (colors[i].B, colors[i].G, colors[i].R);
        BitConverter.TryWriteBytes(scene.AsSpan(1 + colors.Length * 3), aurora?.Num("shape", 0) ?? 0f);
        return scene;
    }

    private void Fit(Bitmap bitmap, byte[] output)
    {
        if (_scaler is null || _scaler.SourceWidth != bitmap.Width || _scaler.SourceHeight != bitmap.Height)
            _scaler = new Scaler(bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { _scaler.Fit((byte*)data.Scan0, data.Stride, output); }
        finally { bitmap.UnlockBits(data); }
    }

    /// <summary>Вперёд: старая тема уезжает влево, новая въезжает справа. Назад: наоборот.</summary>
    private bool Slide(byte[] output)
    {
        var t = Math.Min(1, _moving.Elapsed.TotalSeconds / SlideSeconds);
        var shift = (int)Math.Round(t * t * (3 - 2 * t) * FrameCodec.Width) * 4; // мягкий разгон и торможение
        const int row = FrameCodec.Width * 4;
        for (var at = 0; at < output.Length; at += row)
        {
            if (_back)
            {
                Buffer.BlockCopy(_new, at + row - shift, output, at, shift);
                Buffer.BlockCopy(_old, at, output, at + shift, row - shift);
            }
            else
            {
                Buffer.BlockCopy(_old, at + shift, output, at, row - shift);
                Buffer.BlockCopy(_new, at, output, at + row - shift, shift);
            }
        }
        if (t >= 1) _moving.Reset();
        return true;
    }

    private void Render(string id, byte[] output, bool turned = true)
    {
        using var bitmap = _engine.Render(_engine.Layouts.Get(id), true, _moves ? Glide() : null, _moves ? _clock.Elapsed.TotalSeconds + 1 : 0);
        // Макет стоя (600×1024) кладём набок под матрицу экрана; лежачий — только вверх ногами.
        var tall = bitmap.Height > bitmap.Width;
        var rotation = _rotation();
        if (tall) bitmap.RotateFlip(turned && rotation == 270 ? RotateFlipType.Rotate270FlipNone : RotateFlipType.Rotate90FlipNone);
        else if (turned && rotation == 180) bitmap.RotateFlip(RotateFlipType.Rotate180FlipNone);
        Fit(bitmap, output);
    }

    private Dictionary<string, object> Glide()
    {
        if (_engine.Beat != _read)
        {
            _from = Motion.Between(_from, _to, _gliding.Elapsed.TotalSeconds / GlideSeconds); // с того, что сейчас на экране
            _to = _engine.Data;
            _read = _engine.Beat;
            _gliding.Restart();
        }
        return Motion.Between(_from, _to, _gliding.Elapsed.TotalSeconds / GlideSeconds);
    }

    public void Dispose() { }
}
