using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MiniScreen.Core;

/// <summary>Что за игра сейчас впереди: процесс, название и её картинки на этом компьютере.</summary>
public sealed record GameInfo(int Process, string Key, string Title, string Hero = "", string Logo = "");

/// <summary>Итоги одного запуска игры.</summary>
public sealed record GameStats(int Average, int Low, int PeakGpu, int PeakCpu, int GpuLoad, int CpuLoad);

/// <summary>
/// Игровой режим: следит, идёт ли игра, и копит статистику по секундам. Ничего от Windows не требует:
/// какая программа впереди и жив ли её процесс, ему говорят снаружи.
/// </summary>
public sealed class GameMode
{
    /// <summary>Столько секунд подряд должны идти кадры, чтобы это считать игрой.</summary>
    public const int StartAfter = 5;
    /// <summary>Короче этого итоги не показываем и не запоминаем.</summary>
    public const int MinSamples = 60;
    private const int Loading = 10; // первые секунды игры грузятся, в минимум они не идут

    private readonly Func<GameInfo?> _front;
    private readonly Func<int, bool> _alive;
    private readonly string _records;
    private readonly List<float> _fps = new();
    private float _peakGpu, _peakCpu, _gpuLoad, _cpuLoad;
    private int _seen;
    private GameInfo? _candidate;

    public GameInfo? Game { get; private set; }
    public bool Enabled { get; set; } = true;

    /// <summary>Игра началась; второе — итоги прошлого раза, если были.</summary>
    public event Action<GameInfo, GameStats?>? Started;
    /// <summary>Игра закрылась; итоги null, если играли меньше минуты.</summary>
    public event Action<GameInfo, GameStats?, GameStats?, float[]>? Ended;

    public GameMode(string root, Func<GameInfo?> front, Func<int, bool> alive) =>
        (_front, _alive, _records) = (front, alive, Path.Combine(root, "data", "games.json"));

    private readonly List<Action> _events = new();

    /// <summary>Сообщает о начале и конце игры — после того как свежие показания уже разошлись.</summary>
    public void Flush()
    {
        foreach (var raise in _events) raise();
        _events.Clear();
    }

    /// <summary>Раз в секунду: получает показания и дописывает в них значения игры.</summary>
    public void Update(IDictionary<string, object> data)
    {
        var playing = data.TryGetValue("game.fps", out var v) && v is float fps && fps >= 5;
        if (Game is not null && (!Enabled || !_alive(Game.Process))) Stop();
        if (Game is null)
        {
            var front = Enabled && playing ? _front() : null;
            _seen = front is not null && front.Process == _candidate?.Process ? _seen + 1 : front is null ? 0 : 1;
            _candidate = front;
            if (front is null || _seen < StartAfter) return;
            Game = front;
            _fps.Clear();
            (_peakGpu, _peakCpu, _gpuLoad, _cpuLoad, _seen) = (0, 0, 0, 0, 0);
            var last = Load().GetValueOrDefault(front.Key);
            _events.Add(() => Started?.Invoke(front, last));
        }
        // Свернули игру — кадры другой программы в статистику не идут.
        if (playing && _front()?.Process == Game.Process)
        {
            _fps.Add((float)data["game.fps"]);
            _peakGpu = Math.Max(_peakGpu, Number(data, "gpu.temp"));
            _peakCpu = Math.Max(_peakCpu, Number(data, "cpu.temp"));
            _gpuLoad += Number(data, "gpu.load");
            _cpuLoad += Number(data, "cpu.load");
        }
        Put(data, Game, Stats());
    }

    public static void Put(IDictionary<string, object> data, GameInfo game, GameStats? stats)
    {
        data["game.title"] = game.Title;
        data["game.hero"] = game.Hero;
        data["game.logo"] = game.Logo;
        if (stats is null) return;
        data["game.avg"] = (float)stats.Average;
        data["game.low"] = (float)stats.Low;
        data["game.peak.gpu"] = (float)stats.PeakGpu;
        data["game.peak.cpu"] = (float)stats.PeakCpu;
    }

    private static float Number(IDictionary<string, object> data, string key) =>
        data.TryGetValue(key, out var v) && v is float f ? f : 0;

    private GameStats? Stats()
    {
        if (_fps.Count == 0) return null;
        // «Минимум» — один процент самых медленных секунд, без загрузки в начале: одиночный провал на меню не в счёт.
        var sorted = _fps.Skip(_fps.Count > 3 * Loading ? Loading : 0).OrderBy(f => f).ToList();
        return new GameStats((int)Math.Round(_fps.Average()), (int)Math.Round(sorted[sorted.Count / 100]),
            (int)Math.Round(_peakGpu), (int)Math.Round(_peakCpu),
            (int)Math.Round(_gpuLoad / _fps.Count), (int)Math.Round(_cpuLoad / _fps.Count));
    }

    private void Stop()
    {
        var game = Game!;
        var stats = _fps.Count >= MinSamples ? Stats() : null;
        var records = Load();
        var before = records.GetValueOrDefault(game.Key);
        if (stats is not null)
        {
            records[game.Key] = stats;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_records)!);
                File.WriteAllText(_records, JsonSerializer.Serialize(records, Engine.Json));
            }
            catch (IOException e) { Console.Error.WriteLine($"Статистика игр: {e.Message}"); }
        }
        Game = null;
        var frames = _fps.ToArray();
        _events.Add(() => Ended?.Invoke(game, stats, before, frames));
    }

    private Dictionary<string, GameStats> Load()
    {
        try
        {
            if (File.Exists(_records))
                return JsonSerializer.Deserialize<Dictionary<string, GameStats>>(File.ReadAllText(_records), Engine.Json) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException) { Console.Error.WriteLine($"Статистика игр не прочиталась: {e.Message}"); }
        return new();
    }
}
