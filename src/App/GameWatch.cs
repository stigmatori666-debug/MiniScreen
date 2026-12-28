using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using MiniScreen.Core;

namespace MiniScreen.App;

/// <summary>Какая программа сейчас впереди. Только спрашивает Windows, в игру ничего не встраивает.</summary>
public sealed class GameWatch
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    private readonly string _steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", "") as string ?? "";
    private (int Process, GameInfo? Info) _last;

    /// <summary>Занята ли видеокарта: для незнакомых программ это признак игры.</summary>
    public Func<float> GpuLoad { get; set; } = () => 0;

    public GameInfo? Front()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        GetWindowThreadProcessId(window, out var process);
        if (process == _last.Process && _last.Info is not null) return _last.Info;
        // Права «только спросить имя»: их дают и для игр с античитом.
        var handle = OpenProcess(0x1000, false, process);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            if (!QueryFullProcessImageName(handle, 0, path, ref size)) return null;
            var exe = path.ToString();
            var described = "";
            try { described = FileVersionInfo.GetVersionInfo(exe).FileDescription ?? ""; }
            catch (System.IO.IOException) { } // нет доступа — возьмём имя файла
            _last = (process, GameLibrary.Find(process, exe, _steam, described, GpuLoad()));
            return _last.Info;
        }
        finally { CloseHandle(handle); }
    }

    public static bool Alive(int process)
    {
        try { using var found = Process.GetProcessById(process); return true; }
        catch (ArgumentException) { return false; }
    }
}
