using System;
using System.Diagnostics;
using System.Threading;

namespace MiniScreen.App;

public sealed record Health(double Cpu, double MemoryMb, double PeakMemoryMb, int Threads, double UptimeMinutes, string Warning);

/// <summary>
/// Сторож: следит за расходом программы и за тем, что опрос датчиков не завис.
/// Считает проверки подряд, а не время: после сна компьютера ложной тревоги не будет.
/// </summary>
public sealed class Watchdog : IDisposable
{
    // Считается выделенная память: с включённым голосом модель распознавания берёт про запас около 700 МБ
    // (в работе из них заметно меньше), поэтому пороги выше этого.
    public const double WarnMb = 900, LimitMb = 1500;
    private const int Period = 5000, StuckChecks = 8, HeavyChecks = 6;

    private readonly Func<long> _beat;
    private readonly Action<string> _restart;
    private readonly Process _self = Process.GetCurrentProcess();
    private readonly Timer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastBeat = -1;
    private int _stuck, _heavy;
    private TimeSpan _cpu;
    private double _at;

    public Health Current { get; private set; } = new(0, 0, 0, 0, 0, "");

    /// <param name="beat">Число, которое растёт, пока программа жива.</param>
    /// <param name="restart">Вызывается с причиной, когда пора перезапуститься.</param>
    public Watchdog(Func<long> beat, Action<string> restart)
    {
        (_beat, _restart) = (beat, restart);
        _cpu = _self.TotalProcessorTime;
        _timer = new Timer(_ => Check(), null, Period, Period);
    }

    private void Check()
    {
        try
        {
            _self.Refresh();
            var now = _clock.Elapsed.TotalMilliseconds;
            var used = _self.TotalProcessorTime;
            // Доля от всего процессора, как в диспетчере задач.
            var cpu = 100 * (used - _cpu).TotalMilliseconds / (now - _at) / Environment.ProcessorCount;
            (_cpu, _at) = (used, now);
            var memory = _self.PrivateMemorySize64 / 1048576.0;
            var reason = Judge(_beat(), memory);
            Current = new Health(cpu, memory, Math.Max(memory, Current.PeakMemoryMb), _self.Threads.Count,
                _clock.Elapsed.TotalMinutes, memory > WarnMb ? $"Программа занимает много памяти: {memory:F0} МБ" : "");
            if (reason is not null) _restart(reason);
        }
        catch (Exception e) { Console.Error.WriteLine($"Сторож: {e.Message}"); }
    }

    /// <summary>Одна проверка. Возвращает причину перезапуска или null.</summary>
    public string? Judge(long beat, double memoryMb)
    {
        _stuck = beat == _lastBeat ? _stuck + 1 : 0;
        _lastBeat = beat;
        _heavy = memoryMb > LimitMb ? _heavy + 1 : 0;
        if (_stuck >= StuckChecks) { _stuck = 0; return "опрос датчиков завис"; }
        if (_heavy >= HeavyChecks) { _heavy = 0; return $"память выросла до {memoryMb:F0} МБ"; }
        return null;
    }

    public void Dispose() => _timer.Dispose();
}
