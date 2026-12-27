using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MiniScreen.Core;
using MiniScreen.Live;

namespace MiniScreen.Device;

/// <summary>Настоящий экран. Ничего не отправляет, пока пользователь не нажал «Подключить».</summary>
public sealed class ScreenLink : IOutput
{
    private readonly object _lock = new();
    private readonly List<byte> _incoming = new();
    private ComPort? _port;
    private readonly Dictionary<string, uint> _sent = new(); // что уже лежит на экране с этого запуска
    private static readonly int Pause = int.TryParse(Environment.GetEnvironmentVariable("MINIPC_PAUSE"), out var p) ? p : 1000;
    private DateTime _uploadedAt; // частые перезаливки вешают программу экрана

    private LiveCast? _live;
    private bool _castSent; // приёмник уже в памяти экрана (живёт до отключения питания)

    public string Name => "screen";
    public LiveCast? Live => _live;

    /// <summary>Откуда брать картинку по её названию.</summary>
    public Func<string, IPicture> Pictures { get; set; } = source => new DesktopCapture(source);

    /// <summary>Предел кадров живой картинки; 0 — без предела.</summary>
    public Func<int> FrameLimit { get; set; } = () => 0;
    public ScreenColor Color { get; } = new(Path.Combine(Directory.GetCurrentDirectory(), "themes", "screen-gamma.txt"));
    public string Status { get; private set; } = "Не подключён";
    public bool Connected { get { lock (_lock) return _port is not null; } }
    public string[] Themes { get; private set; } = Array.Empty<string>();

    public void Connect()
    {
        // После обрыва связи экран иногда отвечает только со второй-третьей попытки.
        for (var attempt = 0; attempt < 3 && !Connected; attempt++) TryConnect();
    }

    private void TryConnect()
    {
        lock (_lock)
        {
            if (_port is not null) return;
            try
            {
                var name = ComPort.FindScreen() ?? throw new IOException("Экран не найден по USB");
                _port = new ComPort(name);
                _castSent = false;
                _incoming.Clear();
                _port.Write(Protocol.AbortTransfer);
                _port.Write(Protocol.Build(Command.Ping));
                var info = Protocol.DecodeMap(Request(Command.ScreenInfo).Payload);
                var themes = Protocol.DecodeMap(Request(Command.ListThemes).Payload);
                var size = $"{info.GetValueOrDefault("screen_width")}x{info.GetValueOrDefault("screen_height")}";
                // Экран помнит и удалённые файлы: пробную тему из первых опытов не показываем.
                Themes = themes.Keys.Where(k => k.Contains($"/{size}/") && !k.EndsWith("/MiniPCprobe.Theme")).OrderBy(k => k).ToArray();
                Status = $"Подключён: {name}, {size}";
            }
            catch (Exception e) { Drop(e.Message); }
        }
    }

    public void Disconnect() { StopLive(); lock (_lock) Drop("Не подключён"); }

    public void SelectTheme(string path)
    {
        if (!Themes.Contains(path)) throw new ArgumentException("Такой темы на экране нет");
        Do(Command.SelectTheme, Encoding.UTF8.GetBytes(path));
    }

    /// <param name="percent">5..100; меньше не даём, чтобы экран не погас совсем.</param>
    public void SetBrightness(int percent)
    {
        var raw = percent <= 0 ? 0 : (int)Math.Round(Math.Clamp(percent, 5, 100) * 255 / 100.0); // 0 — подсветка выключена
        if (_live is { } live) { live.SetLight(raw); return; }
        Do(Command.Brightness, Encoding.ASCII.GetBytes(raw.ToString(CultureInfo.InvariantCulture)));
    }

    public void Send(IReadOnlyDictionary<string, object> data)
    {
        lock (_lock)
        {
            if (_port is null || _live is not null) return;
            Do(Command.Data, Protocol.EncodeMap(DataCatalog.Items.Select(i => (i.Key, i.Text(data))).ToArray()));
        }
    }

    /// <summary>Загружает тему в память экрана и включает её.</summary>
    public void Upload(string name, int width, int height, Func<string, byte[]> build)
    {
        lock (_lock)
        {
            if (_port is null) throw new ArgumentException("Сначала подключите экран");
            if (_live is not null) throw new ArgumentException(LiveFirst);
            // Пишем не в тот файл, что сейчас на экране: перезапись показанной темы гасит экран.
            var current = Slot(name);
            var content = Protocol.Crc32(build(name));
            var shown = $"/data/theme/{width}x{height}/{current}.Theme";
            if (_sent.TryGetValue(name, out var sent) && sent == content && Themes.Contains(shown))
            {
                Do(Command.SelectTheme, Encoding.UTF8.GetBytes(shown)); // ничего не изменилось
                return;
            }
            if (DateTime.UtcNow - _uploadedAt < TimeSpan.FromSeconds(15))
                throw new ArgumentException("Экрану нужна передышка: отправляйте не чаще раза в 15 секунд");
            _uploadedAt = DateTime.UtcNow;
            var next = current == name ? name + "b" : name;
            var file = build(next);
            var crc = Protocol.Crc32(file);
            var path = $"/data/theme/{width}x{height}/{next}.Theme";
            var step = "начало";
            try
            {
                _port.Write(Protocol.AbortTransfer);
                Thread.Sleep(Pause); // PC Monitor тоже выдерживает паузу перед передачей
                Request(Command.BeginUpload, Protocol.EncodeMap(new[] { (path, file.Length.ToString(CultureInfo.InvariantCulture)) }));
                step = "передача файла";
                for (var at = 0; at < file.Length; at += 4095)
                    _port.Write(file.AsSpan(at, Math.Min(4095, file.Length - at)).ToArray());
                Thread.Sleep(Pause); // иначе экран принимает команду за продолжение файла
                step = "проверка файла экраном";
                Request(Command.EndUpload, Protocol.EncodeMap(new[] { (path, crc.ToString(CultureInfo.InvariantCulture)) }));
                _sent[name] = content;
                step = "включение темы";
                Request(Command.SelectTheme, Encoding.UTF8.GetBytes(path));
                File.WriteAllText(SlotFile(name), next);
                if (!Themes.Contains(path)) Themes = Themes.Append(path).OrderBy(k => k).ToArray();
            }
            catch (Exception e)
            {
                Drop($"Загрузка не удалась ({step}): {e.Message}");
                throw new ArgumentException(Status);
            }
        }
    }

    private const string LiveFirst = "Сначала остановите живую картинку";

    // Штатная программа экрана ставится на паузу и продолжает, как только приёмник закончит.
    private const string CastScript = "chmod +x /tmp/cast\np=$(pidof PCMonitorLinux)\n[ -n \"$p\" ] || { echo no program; exit; }\n" +
        "kill -STOP $p\n/tmp/cast\necho exit $?\nkill -CONT $p\n#MINIPC-READY\n";

    /// <summary>Показывает монитор или окно вживую. На карту экрана пишется только маленький файл с командой.</summary>
    public void StartLive(string source, byte[] receiver)
    {
        StopLive();
        lock (_lock)
        {
            if (_port is null) throw new ArgumentException("Сначала подключите экран");
            try
            {
                if (!_castSent) SendFile("/tmp/cast", receiver);
                _castSent = true;
                SendFile("/data/minipc.cmd", Encoding.ASCII.GetBytes(CastScript));
                WaitFor("MINICAST-READY", 10000);
                _incoming.Clear();
                Status = "Живая картинка";
                _live = new LiveCast(_port, source, Color, Pictures, FrameLimit, LiveEnded);
            }
            catch (IOException e) { Drop($"Живая картинка не запустилась: {e.Message}"); throw; }
        }
    }

    public void StopLive() => _live?.Stop();

    private void LiveEnded(string? error)
    {
        lock (_lock)
        {
            _live = null;
            if (error is not null) Console.Error.WriteLine($"Живая картинка остановлена: {error}");
            try
            {
                if (_port is null) return;
                WaitFor("MINIPC-END", 8000);
                Thread.Sleep(300);
                _incoming.Clear();
                _port.Write(Protocol.AbortTransfer);
                Status = error is null ? "Подключён" : $"Подключён. Живая картинка остановлена: {error}";
            }
            catch (Exception e) { Drop(error ?? e.Message); }
        }
    }

    private void SendFile(string path, byte[] file)
    {
        _port!.Write(Protocol.AbortTransfer);
        Thread.Sleep(Pause);
        Request(Command.BeginUpload, Protocol.EncodeMap(new[] { (path, file.Length.ToString(CultureInfo.InvariantCulture)) }));
        for (var at = 0; at < file.Length; at += 4095)
            _port.Write(file.AsSpan(at, Math.Min(4095, file.Length - at)).ToArray());
        Thread.Sleep(Pause);
        Request(Command.EndUpload, Protocol.EncodeMap(new[] { (path, Protocol.Crc32(file).ToString(CultureInfo.InvariantCulture)) }));
        _port.Write(Protocol.AbortTransfer); // без этого экран пропускает следующий файл
    }

    private void WaitFor(string text, int milliseconds)
    {
        var buffer = new byte[4096];
        for (var timer = Stopwatch.StartNew(); timer.ElapsedMilliseconds < milliseconds;)
        {
            if (Encoding.ASCII.GetString(_incoming.ToArray()).Contains(text)) return;
            _incoming.AddRange(buffer.Take(_port!.Read(buffer)));
        }
        throw new IOException("помощник на экране не ответил");
    }

    private static string SlotFile(string name) => Path.Combine(Directory.GetCurrentDirectory(), "themes", $"slot-{name}.txt");

    /// <summary>Имя файла на экране, в котором сейчас лежит свежая версия темы.</summary>
    public static string Slot(string name) =>
        File.Exists(SlotFile(name)) && File.ReadAllText(SlotFile(name)).Trim() == name + "b" ? name + "b" : name;

    private void Do(Command command, byte[] payload)
    {
        lock (_lock)
        {
            if (_port is null) return;
            if (_live is not null) throw new ArgumentException(LiveFirst);
            try { Request(command, payload); }
            catch (Exception e) { Drop(e.Message); }
        }
    }

    private Message Request(Command command, byte[]? payload = null)
    {
        _port!.Write(Protocol.Build(command, payload));
        var buffer = new byte[4096];
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < (command == Command.EndUpload ? 6000 : 2000))
        {
            while (Protocol.TryParse(_incoming) is { } message)
                if (message.Direction == 2 && message.Command == command) return message;
            var read = _port.Read(buffer);
            _incoming.AddRange(buffer.Take(read));
        }
        throw new IOException("Экран не отвечает");
    }

    private void Drop(string status)
    {
        _port?.Dispose();
        _port = null;
        Status = status;
    }
}
