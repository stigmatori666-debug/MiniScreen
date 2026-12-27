using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

/// <summary>
/// Кадры в секунду в игре. Считает их PresentMon от Intel (читает журнал событий Windows, в игру не
/// встраивается). Показываем только для окна впереди, занимающего весь монитор: это и есть игра.
/// </summary>
internal sealed class Frames : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

    private readonly object _lock = new();
    private Dictionary<int, int> _frames = new();
    private readonly Stopwatch _since = Stopwatch.StartNew();
    private Process? _monitor;

    public Frames()
    {
        SetProcessDPIAware(); // иначе при увеличенном масштабе размеры окна и монитора не совпадут
        var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PresentMon.exe");
        if (!File.Exists(exe)) return;
        _monitor = new Process
        {
            StartInfo = new ProcessStartInfo(exe, "--output_stdout --no_console_stats --stop_existing_session --session_name MiniScreen")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true },
        };
        var column = -1;
        _monitor.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var parts = e.Data.Split(',');
            if (column < 0) { column = Array.IndexOf(parts, "ProcessID"); return; } // первая строка: названия столбцов
            if (column < parts.Length && int.TryParse(parts[column], out var process))
                lock (_lock) { _frames.TryGetValue(process, out var count); _frames[process] = count + 1; }
        };
        _monitor.Start();
        _monitor.BeginOutputReadLine();
    }

    /// <summary>Добавляет значения за время с прошлого вызова.</summary>
    public void Read(IDictionary<string, float> values)
    {
        Dictionary<int, int> frames;
        float seconds;
        lock (_lock)
        {
            (frames, _frames) = (_frames, new Dictionary<int, int>());
            seconds = (float)_since.Elapsed.TotalSeconds;
            _since.Restart();
        }
        if (_monitor is null || seconds <= 0) return;
        var all = 0;
        foreach (var count in frames.Values) all += count;
        values["frames.all"] = all / seconds; // для проверки, что счёт идёт
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow() || !WholeMonitor(window)) return;
        GetWindowThreadProcessId(window, out var front);
        if (!frames.TryGetValue(front, out var shown) || shown / seconds < 5) return;
        values["game.fps"] = shown / seconds;
        values["game.frametime"] = 1000 * seconds / shown;
    }

    private static bool WholeMonitor(IntPtr window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        return GetWindowRect(window, out var r) && GetMonitorInfo(MonitorFromWindow(window, 2), ref info)
            && r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
    }

    public void Dispose()
    {
        if (_monitor is null) return;
        try { _monitor.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // уже закрылся
        _monitor.Dispose();
        _monitor = null;
    }
}
