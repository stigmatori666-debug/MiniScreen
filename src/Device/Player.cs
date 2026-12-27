using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace MiniScreen.Device;

/// <summary>Отдельное окно с роликом YouTube. Свой профиль: вкладки и вход пользователя не затрагиваются.</summary>
public sealed class Player : IDisposable
{
    public const string Title = "Мини-плеер";
    private Process? _browser;

    /// <summary>Код ролика из любой обычной ссылки YouTube или сам код.</summary>
    public static string VideoId(string link)
    {
        link = link.Trim();
        if (Regex.IsMatch(link, @"^[\w-]{11}$")) return link;
        var match = Regex.Match(link,
            @"^(?:https?://)?(?:(?:www\.|m\.|music\.)?youtube\.com/(?:watch\?(?:[^#]*&)?v=|shorts/|live/|embed/)|youtu\.be/)([\w-]{11})(?![\w-])");
        return match.Success ? match.Groups[1].Value : throw new ArgumentException("Не похоже на ссылку на ролик YouTube");
    }

    public void Open(string link, bool sound)
    {
        var id = VideoId(link);
        var exe = Browser() ?? throw new ArgumentException("Нужен Chrome или Edge");
        Close();
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniPCMonitor", "player");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var argument in new[]
        {
            $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--hide-crash-restore-bubble",
            "--autoplay-policy=no-user-gesture-required",
            // Без этих двух снимок окна на HDR-мониторе пересвечен.
            "--force-color-profile=srgb", "--disable-direct-composition",
            // Плеер должен рисовать, даже когда его закрыли другие окна.
            "--disable-features=CalculateNativeWindowOcclusion", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
            "--window-size=1000,620", $"--app=http://127.0.0.1:5599/player.html?v={id}{(sound ? "&sound=1" : "")}",
        }) start.ArgumentList.Add(argument);
        _browser = Process.Start(start);
        for (var i = 0; i < 40; i++)
        {
            Thread.Sleep(250);
            if (DesktopCapture.Exists(Title)) return;
        }
        throw new ArgumentException("Окно плеера не открылось");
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
