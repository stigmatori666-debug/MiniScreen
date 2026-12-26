using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MiniScreen.Core;

namespace MiniScreen.Device;

/// <summary>Настоящий экран. Ничего не отправляет, пока пользователь не нажал «Подключить».</summary>
public sealed class ScreenLink : IOutput
{
    private readonly object _lock = new();
    private readonly List<byte> _incoming = new();
    private ComPort? _port;

    public string Name => "screen";
    public string Status { get; private set; } = "Не подключён";
    public bool Connected { get { lock (_lock) return _port is not null; } }
    public string[] Themes { get; private set; } = Array.Empty<string>();

    public void Connect()
    {
        lock (_lock)
        {
            if (_port is not null) return;
            try
            {
                var name = ComPort.FindScreen() ?? throw new IOException("Экран не найден по USB");
                _port = new ComPort(name);
                _incoming.Clear();
                _port.Write(Protocol.AbortTransfer);
                _port.Write(Protocol.Build(Command.Ping));
                var info = Protocol.DecodeMap(Request(Command.ScreenInfo).Payload);
                var themes = Protocol.DecodeMap(Request(Command.ListThemes).Payload);
                var size = $"{info.GetValueOrDefault("screen_width")}x{info.GetValueOrDefault("screen_height")}";
                Themes = themes.Keys.Where(k => k.Contains($"/{size}/")).OrderBy(k => k).ToArray();
                Status = $"Подключён: {name}, {size}";
            }
            catch (Exception e) { Drop(e.Message); }
        }
    }

    public void Disconnect() { lock (_lock) Drop("Не подключён"); }

    public void SelectTheme(string path)
    {
        if (!Themes.Contains(path)) throw new ArgumentException("Такой темы на экране нет");
        Do(Command.SelectTheme, Encoding.UTF8.GetBytes(path));
    }

    /// <param name="percent">5..100; меньше не даём, чтобы экран не погас совсем.</param>
    public void SetBrightness(int percent)
    {
        var raw = (int)Math.Round(Math.Clamp(percent, 5, 100) * 255 / 100.0);
        Do(Command.Brightness, Encoding.ASCII.GetBytes(raw.ToString(CultureInfo.InvariantCulture)));
    }

    public void Send(IReadOnlyDictionary<string, object> data)
    {
        lock (_lock)
        {
            if (_port is null) return;
            string Value(string key, string format, string unit) =>
                data.TryGetValue(key, out var v) && v is float f
                    ? f.ToString(format, CultureInfo.InvariantCulture) + unit : "--";
            var now = DateTime.Now;
            var free = data.TryGetValue("ram.total", out var t) && data.TryGetValue("ram.used", out var u)
                ? ((float)t - (float)u).ToString("0.0", CultureInfo.InvariantCulture) + "GB" : "--";
            Do(Command.Data, Protocol.EncodeMap(new[]
            {
                ("time", now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
                ("date", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("Memory_Used", Value("ram.used", "0.0", "GB")),
                ("Memory_Load", Value("ram.load", "0", "%")),
                ("Memory_Available", free),
                ("Gpu_Load", Value("gpu.load", "0", "%")),
                ("Gpu_Fan", Value("gpu.fan", "0", "%")),
                ("GPU_Temp", Value("gpu.temp", "0", "℃")),
                ("Cpu_Temp", Value("cpu.temp", "0", "℃")),
                ("Cpu_Freq", Value("cpu.load", "0", "%")), // PC Monitor кладёт сюда загрузку
                ("Cpu_Fan", Value("cpu.fan", "0", "RPM")),
                ("Net_Down", Value("net.down", "0.00", "")), // своё поле для нашей темы
            }));
        }
    }

    /// <summary>Загружает тему в память экрана и включает её.</summary>
    public void Upload(string name, int width, int height, byte[] file)
    {
        lock (_lock)
        {
            if (_port is null) throw new ArgumentException("Сначала подключите экран");
            var path = $"/data/theme/{width}x{height}/{name}.Theme";
            try
            {
                _port.Write(Protocol.AbortTransfer);
                Request(Command.BeginUpload, Protocol.EncodeMap(new[] { (path, file.Length.ToString(CultureInfo.InvariantCulture)) }));
                for (var at = 0; at < file.Length; at += 4095)
                    _port.Write(file.AsSpan(at, Math.Min(4095, file.Length - at)).ToArray());
                Request(Command.EndUpload, Protocol.EncodeMap(new[] { (path, Protocol.Crc32(file).ToString(CultureInfo.InvariantCulture)) }));
                Request(Command.SelectTheme, Encoding.UTF8.GetBytes(path));
                if (!Themes.Contains(path)) Themes = Themes.Append(path).OrderBy(k => k).ToArray();
            }
            catch (Exception e)
            {
                Drop(e.Message);
                throw new ArgumentException($"Загрузка не удалась: {e.Message}");
            }
        }
    }

    private void Do(Command command, byte[] payload)
    {
        lock (_lock)
        {
            if (_port is null) return;
            try { Request(command, payload); }
            catch (Exception e) { Drop(e.Message); }
        }
    }

    private Message Request(Command command, byte[]? payload = null)
    {
        _port!.Write(Protocol.Build(command, payload));
        var buffer = new byte[4096];
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < (command == Command.EndUpload ? 15000 : 2000))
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
