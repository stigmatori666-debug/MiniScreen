using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>
/// Температура процессора и вентиляторы платы. Их читает отдельная маленькая программа с правами
/// администратора (папка helper) и присылает сюда по каналу. Нет её — значений просто нет.
/// </summary>
public sealed class BoardSensor : ISensor
{
    private readonly object _lock = new();
    private Dictionary<string, float> _values = new();
    private long _at;
    private bool _listening;

    public void Read(IDictionary<string, object> data)
    {
        lock (_lock)
        {
            if (!_listening)
            {
                _listening = true;
                new Thread(Listen) { IsBackground = true, Name = "board-sensors" }.Start();
            }
            if (Environment.TickCount64 - _at > 6000) return; // помощник замолчал: старое не показываем
            foreach (var (key, value) in _values) data[key] = value;
        }
    }

    private void Listen()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream("MiniScreen.sensors", PipeDirection.In, 1);
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe);
                while (reader.ReadLine() is { } line)
                {
                    var values = Parse(line);
                    lock (_lock) (_values, _at) = (values, Environment.TickCount64);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Канал датчиков: {e.Message}");
                Thread.Sleep(5000);
            }
        }
    }

    /// <summary>Берёт только знакомые ключи с разумными числами.</summary>
    public static Dictionary<string, float> Parse(string line)
    {
        var values = new Dictionary<string, float>();
        if (line.Length > 1000) return values;
        foreach (var pair in line.Split(';'))
        {
            var at = pair.IndexOf('=');
            if (at < 0) continue;
            var key = pair[..at];
            if (key is not ("cpu.temp" or "cpu.clock" or "cpu.power" or "ram.temp" or "gpu.hotspot" or "gpu.memtemp"
                or "game.fps" or "game.frametime" or "frames.all") && !key.StartsWith("fan.")) continue;
            if (float.TryParse(pair[(at + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && value >= 0 && value < 100000) values[key] = value;
        }
        if (values.TryGetValue("fan.1", out var first)) values["cpu.fan"] = first; // разъём CPU_FAN идёт первым
        return values;
    }
}
