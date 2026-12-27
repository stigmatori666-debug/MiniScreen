using System;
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

    public ThemePicture(Engine engine, Func<string> shown) => (_engine, _shown) = (engine, shown);

    public bool Grab(byte[] output)
    {
        var (id, beat) = (_shown(), _engine.Beat);
        // Раз в секунду перерисовываем и без новых данных: макет могли поправить в редакторе.
        if (_age.IsRunning && id == _id && beat == _beat && _age.ElapsedMilliseconds < 1000) return false;
        (_id, _beat) = (id, beat);
        _age.Restart();
        using var bitmap = _engine.Render(_engine.Layouts.Get(id));
        if (_scaler is null || _scaler.SourceWidth != bitmap.Width || _scaler.SourceHeight != bitmap.Height)
            _scaler = new Scaler(bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { _scaler.Fit((byte*)data.Scan0, data.Stride, output); }
        finally { bitmap.UnlockBits(data); }
        return true;
    }

    public void Dispose() { }
}
