using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MiniScreen.Device;

namespace MiniScreen.Live;

/// <summary>
/// Гонит кадры на экран, где уже запущен device/cast.c. Один поток снимает и сжимает,
/// второй передаёт. Видео сжимает видеокарта, а распаковывает видеодекодер экрана (до 58 кадров в секунду).
/// Если не вышло там или там, кадры идут своим простым сжатием <see cref="FrameCodec"/> (до 40).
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
    private byte[] _ready = new byte[8 + FrameCodec.Size], _spare = new byte[8 + FrameCodec.Size];
    private int _readySize, _spareSize;
    private readonly byte[] _seen = new byte[FrameCodec.Width * FrameCodec.Height * 4];
    private bool _fresh;
    private static volatile bool _noVideo; // видео не вышло: до перезапуска программы обходимся без него
    private volatile bool _stop;
    private int _light = -1; // новая яркость 0..255, ждёт отправки
    private string? _error;

    public string Source => _source;
    public bool Video { get; private set; }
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
        if (_preview?.Invoke() is { } whole) return whole;
        byte[] seen;
        byte[]? backdrop;
        lock (_lock) (seen, backdrop) = ((byte[])_seen.Clone(), _backdrop);
        if (backdrop is not null) Overlay.Under(seen, backdrop);
        return seen;
    }

    private byte[]? _backdrop; // фон, который сейчас рисует сам экран
    private volatile Func<byte[]?>? _preview;

    /// <summary>Просит закончить и ждёт, пока порт освободится.</summary>
    public void Stop()
    {
        _stop = true;
        if (Thread.CurrentThread != _send) _send.Join(8000);
    }

    /// <summary>Меняет яркость, не прерывая картинку.</summary>
    public void SetLight(int raw) => Interlocked.Exchange(ref _light, raw);

    /// <summary>Темы почти неподвижны: ради них видеокарту не будим. Таблицу цвета показываем без лишних преобразований.</summary>
    private VideoEncoder? OpenVideo()
    {
        if (_noVideo || _source is "calibrate" or ThemePicture.Source) return null;
        try { return new VideoEncoder(FrameCodec.Width, FrameCodec.Height, 60, 20_000_000); }
        catch (IOException) { _noVideo = true; return null; }
    }

    private byte[] Corrected(byte[] backdrop)
    {
        var scene = (byte[])backdrop.Clone();
        _color.Apply(scene.AsSpan(1, scene.Length - 5));
        return scene;
    }

    private void CaptureLoop()
    {
        VideoEncoder? video = null;
        try
        {
            var table = _source == "calibrate"; // её поправлять нельзя, по ней измеряют
            using IPicture desktop = table ? new CalibrationPicture() : _open(_source);
            video = OpenVideo();
            if (desktop is ILayered layered) _preview = layered.Preview;
            var effectsSent = new ScreenEffects.Sent(); // что из пламени и вентиляторов уже на экране
            var codec = new FrameCodec();
            var picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];
            var sent = new byte[picture.Length];
            var message = new byte[8 + FrameCodec.Size];
            var clock = new Stopwatch();
            var sinceSent = Stopwatch.StartNew();
            var sinceChange = Stopwatch.StartNew();
            var repeats = 0;
            var time = Stopwatch.StartNew();
            double due = 0;
            byte[]? scene = null; // описание фона, уже отправленное на экран
            var moving = Array.Empty<byte>(); // и список полосок с графиками
            while (!_stop)
            {
                clock.Restart();
                if (desktop.Grab(picture) && !table) _color.Apply(picture);
                if (_noVideo && video is not null) { video.Dispose(); video = null; repeats = 0; }
                var backdrop = (desktop as ILayered)?.Backdrop;
                if ((backdrop is null) != (scene is null)) { Array.Clear(sent); repeats = 0; }
                var newScene = backdrop is not null && (scene is null || !Corrected(backdrop).AsSpan().SequenceEqual(scene));
                var items = backdrop is null ? Array.Empty<byte>() : ((ILayered)desktop).Items;
                var newItems = backdrop is not null && (scene is null || !items.AsSpan().SequenceEqual(moving));
                byte[]? fx = null;
                if (backdrop is null) effectsSent.Forget();
                else
                {
                    if (scene is null) effectsSent.Forget();
                    fx = ScreenEffects.Message(((ILayered)desktop).Effects, effectsSent, _color.Table);
                }
                if (!newScene && !newItems && fx is null && (backdrop is not null || scene is null) && picture.AsSpan().SequenceEqual(sent))
                {
                    // Та же картинка: не гоняем кабель. Раз в полсекунды всё же шлём, чтобы экран не счёл связь пропавшей.
                    // Декодер показывает кадр, только получив следующий, поэтому последний сразу повторяем.
                    if (sinceSent.ElapsedMilliseconds < 500 && (video is null || repeats >= 2))
                    {
                        Thread.Sleep(sinceChange.ElapsedMilliseconds > 1000 ? 50 : 10);
                        continue;
                    }
                    repeats++;
                }
                else { sinceChange.Restart(); repeats = 0; }
                int size, length;
                var need = backdrop is not null ? Overlay.Most + 32768 + (fx?.Length ?? 0) : 8 + FrameCodec.Size;
                if (message.Length < need) message = new byte[need];
                if (backdrop is not null)
                {
                    // Описание фона (если сменилось) и изменившиеся куски слоя уходят одной посылкой.
                    var at = 0;
                    var full = scene is null;
                    var turn = ((ILayered)desktop).TakeTurn();
                    if (full) turn = 0;
                    if (newScene)
                    {
                        scene = Corrected(backdrop);
                        "MPSC"u8.CopyTo(message);
                        BitConverter.TryWriteBytes(message.AsSpan(4), scene.Length);
                        scene.CopyTo(message, 8);
                        at = 8 + scene.Length;
                    }
                    if (newItems)
                    {
                        moving = items;
                        "MPIT"u8.CopyTo(message.AsSpan(at));
                        BitConverter.TryWriteBytes(message.AsSpan(at + 4), items.Length);
                        items.CopyTo(message, at + 8);
                        at += 8 + items.Length;
                    }
                    if (fx is not null)
                    {
                        "MPFX"u8.CopyTo(message.AsSpan(at));
                        BitConverter.TryWriteBytes(message.AsSpan(at + 4), fx.Length);
                        fx.CopyTo(message, at + 8);
                        at += 8 + fx.Length;
                    }
                    size = Overlay.Pack(picture, sent, full, turn, message, at + 8);
                    "MPOV"u8.CopyTo(message.AsSpan(at));
                    BitConverter.TryWriteBytes(message.AsSpan(at + 4), size);
                    length = at + 8 + size;
                }
                else
                {
                    scene = null;
                    if (video is not null) size = video.Encode(picture, ref message, 8);
                    else { codec.Encode(picture, message, 8); size = FrameCodec.Size; }
                    (video is not null ? "MPCV"u8 : "MPCF"u8).CopyTo(message);
                    BitConverter.TryWriteBytes(message.AsSpan(4), size);
                    length = 8 + size;
                }
                Video = video is not null;
                CaptureMs = CaptureMs * 0.9 + clock.Elapsed.TotalMilliseconds * 0.1;
                var limit = _limit();
                if (limit > 0)
                {
                    // Срок следующего кадра считаем от прошлого срока: опоздание Sleep не копится.
                    due = Math.Max(due + 1000.0 / limit, time.Elapsed.TotalMilliseconds - 1000.0 / limit);
                    var wait = due - time.Elapsed.TotalMilliseconds;
                    if (wait >= 1) Thread.Sleep((int)wait);
                }
                picture.CopyTo(sent, 0);
                sinceSent.Restart();
                lock (_lock)
                {
                    (message, _spare) = (_spare, message);
                    _spareSize = length;
                    _backdrop = scene;
                    picture.CopyTo(_seen, 0);
                    _fresh = true;
                    Monitor.PulseAll(_lock);
                    // Снимаем следующий кадр, только когда этот забрали: лишняя работа не нужна.
                    while (_fresh && !_stop) Monitor.Wait(_lock, 200);
                }
            }
        }
        catch (Exception e) { _error = e.Message; _stop = true; }
        finally { video?.Dispose(); }
    }

    /// <summary>Что сообщил о себе сам экран: занятость двух ядер (%), частота (МГц), температура (°C), свободная память (МБ).</summary>
    public sealed record ScreenState(int Core0, int Core1, int Mhz, double Temp, int FreeMb);
    public ScreenState? Screen { get; private set; }
    private readonly System.Text.StringBuilder _state = new();

    private void ReadState(char c)
    {
        if (c == '<') { _state.Clear().Append(c); return; }
        if (_state.Length == 0) return;
        if (c != '>') { if (_state.Length < 90) _state.Append(c); return; }
        var p = _state.ToString(1, _state.Length - 1).Split(' ');
        _state.Clear();
        if (p.Length == 5 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b) && int.TryParse(p[2], out var khz)
            && int.TryParse(p[3], out var temp) && int.TryParse(p[4], out var free))
            Screen = new(a, b, khz / 1000, temp > 1000 ? temp / 1000.0 : temp, free / 1024);
    }

    private void SendLoop()
    {
        var answer = new byte[4096];
        var clock = Stopwatch.StartNew();
        int waiting = 0, shown = 0;
        double since = 0, last = 0, worst = 0, asked = 0;
        try
        {
            while (!_stop)
            {
                var light = Interlocked.Exchange(ref _light, -1);
                if (light >= 0) _port.Write(new byte[] { (byte)'M', (byte)'P', (byte)'C', (byte)'B', (byte)light, 0, 0, 0 });
                if (clock.Elapsed.TotalMilliseconds - asked >= 1000) // раз в секунду спрашиваем, как там экран
                {
                    asked = clock.Elapsed.TotalMilliseconds;
                    _port.Write(new byte[] { (byte)'M', (byte)'P', (byte)'S', (byte)'T', 0, 0, 0, 0 });
                }
                if (waiting < 2)
                {
                    lock (_lock)
                    {
                        if (!_fresh) Monitor.Wait(_lock, 200);
                        if (!_fresh) continue;
                        (_ready, _spare) = (_spare, _ready);
                        _readySize = _spareSize;
                        _fresh = false;
                        Monitor.PulseAll(_lock);
                    }
                    _port.Write(_ready, _readySize);
                    waiting++;
                    if (waiting < 2) continue;
                }
                var count = _port.Read(answer);
                var now = clock.Elapsed.TotalMilliseconds;
                for (var i = 0; i < count; i++)
                {
                    ReadState((char)answer[i]);
                    if (answer[i] == 'N') ThemePicture.NoLayers = true;
                    if (answer[i] == 'X') { _noVideo = true; waiting--; last = now; }
                    if (answer[i] == 'K') { waiting--; shown++; worst = Math.Max(worst, now - last); last = now; }
                }
                if (now - last > 4000 && Video) _noVideo = true; // в следующий раз без видео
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
