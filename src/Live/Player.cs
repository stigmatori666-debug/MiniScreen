using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace MiniScreen.Live;

/// <summary>
/// Окно с роликом YouTube. Живёт за краем экрана, без кнопки на панели задач: пользователь его не видит.
/// Свой профиль: вкладки и вход пользователя не затрагиваются.
/// </summary>
public sealed class Player : IDisposable
{
    public const string Title = "Мини-плеер";
    private Process? _browser;
    private IntPtr _job;

    private delegate bool EnumProc(IntPtr window, IntPtr value);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr value);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, byte[] info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Код ролика из любой обычной ссылки YouTube или сам код.</summary>
    public static string VideoId(string link)
    {
        link = link.Trim();
        if (Regex.IsMatch(link, @"^[\w-]{11}$")) return link;
        var match = Regex.Match(link,
            @"^(?:https?://)?(?:(?:www\.|m\.|music\.)?youtube\.com/(?:watch\?(?:[^#]*&)?v=|shorts/|live/|embed/)|youtu\.be/)([\w-]{11})(?![\w-])");
        return match.Success ? match.Groups[1].Value : throw new ArgumentException("Не похоже на ссылку на ролик YouTube");
    }

    /// <returns>Окно плеера, которое и надо снимать.</returns>
    public IntPtr Open(string link, bool sound)
    {
        var id = VideoId(link);
        var exe = Browser() ?? throw new ArgumentException("Нужен Chrome или Edge");
        Close();
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniPCMonitor", "player");
        // Левее всех мониторов.
        int x = GetSystemMetrics(76) - 3000, y = GetSystemMetrics(77);
        var before = GetForegroundWindow();
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var argument in new[]
        {
            $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--hide-crash-restore-bubble",
            "--autoplay-policy=no-user-gesture-required",
            // Без этих двух снимок окна на HDR-мониторе пересвечен.
            "--force-color-profile=srgb", "--disable-direct-composition",
            // С видеокартой плеер замирает чёрным, как только монитор компьютера засыпает.
            "--disable-gpu",
            // Плеер должен рисовать, даже когда его закрыли другие окна.
            "--disable-features=CalculateNativeWindowOcclusion", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
            "--force-device-scale-factor=1", "--window-size=1040,660", $"--window-position={x},{y}", $"--app=http://127.0.0.1:5599/player.html?v={id}{(sound ? "&sound=1" : "")}",
        }) start.ArgumentList.Add(argument);
        _browser = Process.Start(start)!;
        Tie(_browser);
        for (var i = 0; i < 400; i++)
        {
            Thread.Sleep(25);
            var window = WindowOf(_browser.Id);
            if (window == IntPtr.Zero) continue;
            Hide(window, x, y);
            Fit(window);
            if (before != IntPtr.Zero) SetForegroundWindow(before);
            return window;
        }
        Close();
        throw new ArgumentException("Окно плеера не открылось");
    }

    /// <summary>Если программу закроют или убьют, браузер с роликом не останется играть невидимым.</summary>
    private void Tie(Process process)
    {
        _job = CreateJobObject(IntPtr.Zero, null);
        var limits = new byte[144]; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64
        BitConverter.GetBytes(0x2000).CopyTo(limits, 16); // закрыть всё вместе с заданием
        SetInformationJobObject(_job, 9, limits, limits.Length);
        AssignProcessToJobObject(_job, process.Handle);
    }

    private static IntPtr WindowOf(int process)
    {
        var found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != process || !IsWindowVisible(window) || GetWindowTextLength(window) == 0) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static void Hide(IntPtr window, int x, int y)
    {
        ShowWindow(window, 0);
        // Служебное окно: нет кнопки на панели задач и в Alt+Tab, фокус не забирает.
        SetWindowLong(window, -20, (GetWindowLong(window, -20) | 0x80 | 0x08000000) & ~0x40000);
        SetWindowPos(window, new IntPtr(1), x, y, 0, 0, 0x0001 | 0x0010);
        ShowWindow(window, 8);
    }

    /// <summary>Подгоняет окно, чтобы страница была ровно с экран: тогда картинку не приходится масштабировать.</summary>
    private static void Fit(IntPtr window)
    {
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4)); // настоящие пиксели
        try
        {
            for (var i = 0; i < 40; i++)
            {
                var page = DesktopCapture.Page(window);
                if (page != window && GetWindowRect(window, out var all) && GetWindowRect(page, out var inner))
                {
                    int w = FrameCodec.Width - (inner.Right - inner.Left), h = FrameCodec.Height - (inner.Bottom - inner.Top);
                    if (w == 0 && h == 0) return;
                    SetWindowPos(window, IntPtr.Zero, 0, 0, all.Right - all.Left + w, all.Bottom - all.Top + h, 0x0002 | 0x0004 | 0x0010);
                }
                Thread.Sleep(50);
            }
        }
        finally { SetThreadDpiAwarenessContext(old); }
    }

    /// <summary>Закрывает только то окно, которое открыла эта программа.</summary>
    public void Close()
    {
        try
        {
            if (_browser is { HasExited: false })
            {
                _browser.Kill(entireProcessTree: true);
                _browser.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException) { } // уже закрыт
        _browser?.Dispose();
        _browser = null;
        if (_job != IntPtr.Zero) CloseHandle(_job);
        _job = IntPtr.Zero;
    }

    private static string? Browser()
    {
        foreach (var name in new[] { "chrome.exe", "msedge.exe" })
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var key = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{name}");
                if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
            }
        return null;
    }

    public void Dispose() => Close();
}
