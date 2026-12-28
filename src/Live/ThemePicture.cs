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

    private bool _turn;

    public byte[]? Backdrop { get; private set; }

    public byte[] Items { get; private set; } = Array.Empty<byte>();
    private (string? Id, long Beat) _sent;

    public bool TakeTurn() => (_turn, _turn = false).Item1;

    /// <param name="slide">Перелистывать ли темы вбок при смене.</param>
    /// <param name="animate">Живой фон и плавные цифры.</param>
    /// <param name="gameFrames">Кадров в секунду у анимированных тем во время игры, 0 — стоят.</param>
    public ThemePicture(Engine engine, Func<string> shown, Func<bool> slide, Func<bool> animate, Func<int> gameFrames, Func<int>? rotation = null) =>
        (_engine, _shown, _slide, _animate, _gameFrames, _rotation) = (engine, shown, slide, animate, gameFrames, rotation ?? (() => 0));

    /// <summary>Как стоит экран: 0, 90, 180 или 270 градусов.</summary>
    private readonly Func<int> _rotation;
    private int _turned;

    public bool Grab(byte[] output)
    {
        var (id, beat) = (_shown(), _engine.Beat);
        if (_engine.Effect is { } effect) return Play(effect, id, output);
        // Вентиляторы и пламя движутся только в полном кадре: слоями фон двигает экран, а цифры меняются раз в секунду.
        var spins = _engine.Layouts.Get(id).Widgets.Any(w => _engine.Widgets.GetValueOrDefault(w.Type) is IAnimated);
        if (_turned != _rotation()) { _turned = _rotation(); _age.Reset(); _moving.Reset(); } // повернули — рисуем сразу
        // Слои двигает сам экран и повернуть их не может: в повёрнутом виде шлём кадры целиком.
        if (_animate() && !NoLayers && !spins && _turned == 0) return Layer(output, id, beat);
        Backdrop = null;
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
        if (_playing != effect)
        {
            _playing = effect;
            _moves = true;
            Render(id, _old, turned: false);
        }
        else if (_age.ElapsedMilliseconds < 25) return false;
        _age.Restart();
        var time = effect.Elapsed;
        if (time >= effect.LiveFrom) Render(id, _old, turned: false);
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
    private bool Layer(byte[] output, string id, long beat)
    {
        _moving.Reset();
        if (Backdrop is not null && _age.IsRunning && id == _id && beat == _beat &&
            _age.ElapsedMilliseconds < 1000) return false;
        _turn |= _id is not null && id != _id && _slide();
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
        using var bitmap = _engine.Render(layout, true, null, 0, overlay: true,
            screenMoves: moving is not null);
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

    /// <summary>Старая тема уезжает влево, новая въезжает справа.</summary>
    private bool Slide(byte[] output)
    {
        var t = Math.Min(1, _moving.Elapsed.TotalSeconds / SlideSeconds);
        var shift = (int)Math.Round(t * t * (3 - 2 * t) * FrameCodec.Width) * 4; // мягкий разгон и торможение
        const int row = FrameCodec.Width * 4;
        for (var at = 0; at < output.Length; at += row)
        {
            Buffer.BlockCopy(_old, at + shift, output, at, row - shift);
            Buffer.BlockCopy(_new, at, output, at + row - shift, shift);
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
