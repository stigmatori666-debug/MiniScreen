using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using MiniScreen.Core;

namespace MiniScreen.Live;

/// <summary>
/// Тема, которую рисует компьютер и шлёт на экран картинкой: переключение мгновенное,
/// без загрузки темы самим экраном. Перерисовывается, только когда сменилась тема или пришли новые данные.
/// </summary>
public sealed unsafe class ThemePicture : IPicture
{
    public const string Source = "themes";

    private readonly Engine _engine;
    private readonly Func<string> _shown;
    private readonly Stopwatch _age = new();
    private Scaler? _scaler;
    private string? _id;
    private long _beat;

    private const double SlideSeconds = 0.6, GlideSeconds = 0.6;
    private const int FrameMs = 50; // с анимацией — двадцать кадров в секунду

    private readonly Func<bool> _animate;
    private readonly Stopwatch _clock = Stopwatch.StartNew(), _gliding = new();
    private Dictionary<string, object> _from = new(), _to = new();
    private long _read = -1;
    private bool _moves;
    private readonly Func<bool> _slide;
    private readonly Stopwatch _moving = new();
    private byte[] _old = new byte[FrameCodec.Width * FrameCodec.Height * 4], _new = new byte[FrameCodec.Width * FrameCodec.Height * 4];

    /// <param name="slide">Перелистывать ли темы вбок при смене.</param>
    /// <param name="animate">Живой фон и плавные цифры.</param>
    public ThemePicture(Engine engine, Func<string> shown, Func<bool> slide, Func<bool> animate) =>
        (_engine, _shown, _slide, _animate) = (engine, shown, slide, animate);

    public bool Grab(byte[] output)
    {
        var (id, beat) = (_shown(), _engine.Beat);
        if (_moving.IsRunning) return Slide(output);
        // Раз в секунду перерисовываем и без новых данных: макет могли поправить в редакторе.
        // Пока идёт игра, анимации стоят: кадры нужнее ей.
        _moves = _animate() && !_engine.Data.ContainsKey("game.fps");
        if (_age.IsRunning && id == _id && _age.ElapsedMilliseconds < (_moves ? FrameMs : beat == _beat ? 1000 : 0)) return false;
        var turn = _id is not null && id != _id && _slide();
        (_id, _beat) = (id, beat);
        _age.Restart();
        if (turn) (_old, _new) = (_new, _old);
        Render(id, _new);
        if (turn) { _moving.Restart(); return Slide(output); }
        _new.CopyTo(output, 0);
        return true;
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

    private void Render(string id, byte[] output)
    {
        using var bitmap = _engine.Render(_engine.Layouts.Get(id), true, _moves ? Glide() : null, _moves ? _clock.Elapsed.TotalSeconds + 1 : 0);
        if (_scaler is null || _scaler.SourceWidth != bitmap.Width || _scaler.SourceHeight != bitmap.Height)
            _scaler = new Scaler(bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { _scaler.Fit((byte*)data.Scan0, data.Stride, output); }
        finally { bitmap.UnlockBits(data); }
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
