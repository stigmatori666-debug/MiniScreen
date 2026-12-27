using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MiniScreen.Device;

namespace MiniScreen.Live;

/// <summary>
/// Гонит кадры на экран, где уже запущен device/cast.c. Один поток снимает и сжимает,
/// второй передаёт: передача по кабелю занимает большую часть времени.
/// </summary>
public sealed class LiveCast
{
    private readonly ComPort _port;
    private readonly string _source;
    private readonly ScreenColor _color;
    private readonly Action<string?> _ended;
    private readonly Func<int> _limit;
    private readonly Func<string, IPicture> _open;
    private readonly Thread _capture, _send;
    private readonly object _lock = new();
    private byte[] _ready = Message(), _spare = Message();
    private bool _fresh;
    private volatile bool _stop;
    private int _light = -1; // новая яркость 0..255, ждёт отправки
    private string? _error;

    public string Source => _source;
    public double Fps { get; private set; }
    public double CaptureMs { get; private set; }
    public double WorstGapMs { get; private set; }

    /// <param name="ended">Вызывается один раз в конце; текст ошибки или null.</param>
    public LiveCast(ComPort port, string source, ScreenColor color, Func<string, IPicture> open, Func<int> limit, Action<string?> ended)
    {
        (_port, _source, _color, _limit, _ended) = (port, source, color, limit, ended);
        _open = open;
        _capture = new Thread(CaptureLoop) { IsBackground = true, Name = "live-capture" };
        _send = new Thread(SendLoop) { IsBackground = true, Name = "live-send" };
        _capture.Start();
        _send.Start();
    }

    /// <summary>Последний отправленный кадр таким, каким его видно на экране (BGRA).</summary>
    public byte[] Shown()
    {
        lock (_lock) return FrameCodec.Decode(_ready.AsSpan(8).ToArray());
    }

    /// <summary>Просит закончить и ждёт, пока порт освободится.</summary>
    public void Stop()
    {
        _stop = true;
        if (Thread.CurrentThread != _send) _send.Join(8000);
    }

    /// <summary>Меняет яркость, не прерывая картинку.</summary>
    public void SetLight(int raw) => Interlocked.Exchange(ref _light, raw);

    private static byte[] Message()
    {
        var message = new byte[8 + FrameCodec.Size];
        "MPCF"u8.CopyTo(message);
        BitConverter.GetBytes(FrameCodec.Size).CopyTo(message, 4);
        return message;
    }

    private void CaptureLoop()
    {
        try
        {
            var table = _source == "calibrate"; // её поправлять нельзя, по ней измеряют
            using IPicture desktop = table ? new CalibrationPicture() : _open(_source);
            var codec = new FrameCodec();
            var picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];
            var packed = new byte[FrameCodec.Size];
            var clock = new Stopwatch();
            var sent = new byte[FrameCodec.Size];
            var sinceSent = Stopwatch.StartNew();
            var sinceChange = Stopwatch.StartNew();
            while (!_stop)
            {
                clock.Restart();
                if (desktop.Grab(picture))
                {
                    if (!table) _color.Apply(picture);
                    codec.Encode(picture, packed);
                }
                CaptureMs = CaptureMs * 0.9 + clock.Elapsed.TotalMilliseconds * 0.1;
                if (packed.AsSpan().SequenceEqual(sent))
                {
                    // Та же картинка: не гоняем кабель. Раз в полсекунды всё же шлём, чтобы экран не счёл связь пропавшей.
                    if (sinceSent.ElapsedMilliseconds < 500)
                    {
                        Thread.Sleep(sinceChange.ElapsedMilliseconds > 1000 ? 50 : 10);
                        continue;
                    }
                }
                else sinceChange.Restart();
                var limit = _limit();
                if (limit > 0)
                {
                    var wait = 1000.0 / limit - sinceSent.Elapsed.TotalMilliseconds;
                    if (wait >= 1) Thread.Sleep((int)wait);
                }
                packed.CopyTo(sent, 0);
                sinceSent.Restart();
                lock (_lock)
                {
                    packed.CopyTo(_spare, 8);
                    _fresh = true;
                    Monitor.PulseAll(_lock);
                    // Снимаем следующий кадр, только когда этот забрали: лишняя работа не нужна.
                    while (_fresh && !_stop) Monitor.Wait(_lock, 200);
                }
            }
        }
        catch (Exception e) { _error = e.Message; _stop = true; }
    }

    private void SendLoop()
    {
        var answer = new byte[4096];
        var clock = Stopwatch.StartNew();
        int waiting = 0, shown = 0;
        double since = 0, last = 0, worst = 0;
        try
        {
            while (!_stop)
            {
                var light = Interlocked.Exchange(ref _light, -1);
                if (light >= 0) _port.Write(new byte[] { (byte)'M', (byte)'P', (byte)'C', (byte)'B', (byte)light, 0, 0, 0 });
                if (waiting < 2)
                {
                    lock (_lock)
                    {
                        if (!_fresh) Monitor.Wait(_lock, 200);
                        if (!_fresh) continue;
                        (_ready, _spare) = (_spare, _ready);
                        _fresh = false;
                        Monitor.PulseAll(_lock);
                    }
                    _port.Write(_ready);
                    waiting++;
                    if (waiting < 2) continue;
                }
                var count = _port.Read(answer);
                var now = clock.Elapsed.TotalMilliseconds;
                for (var i = 0; i < count; i++)
                    if (answer[i] == 'K') { waiting--; shown++; worst = Math.Max(worst, now - last); last = now; }
                if (now - last > 4000) throw new IOException("Экран перестал показывать кадры");
                if (now - since < 2000) continue;
                (Fps, WorstGapMs) = (shown * 1000 / (now - since), worst);
                (shown, since, worst) = (0, now, 0);
            }
            _port.Write(new byte[] { (byte)'M', (byte)'P', (byte)'C', (byte)'F', 0, 0, 0, 0 });
        }
        catch (Exception e) { _error ??= e.Message; }
        _stop = true;
        _capture.Join(2000);
        _ended(_error);
    }
}
