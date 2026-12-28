using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MiniScreen.Core;

/// <summary>Узнаёт игру по пути её программы. Обложки берутся из Steam на этом компьютере, в сеть не ходим.</summary>
public static class GameLibrary
{
    /// <summary>Программы, которые тоже рисуют кадры на весь экран, но играми не являются.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "msedgewebview2", "firefox", "opera", "browser", "brave", "vivaldi", "explorer", "dwm",
        "vlc", "mpc-hc", "mpc-hc64", "mpc-be64", "PotPlayerMini64", "wmplayer", "Video.UI", "Microsoft.Media.Player",
        "Photos", "ApplicationFrameHost", "mstsc", "Zoom", "Teams", "ms-teams", "Discord", "Telegram", "obs64",
        "Code", "devenv", "POWERPNT", "WINWORD", "EXCEL", "claude", "MiniScreen", "steam", "steamwebhelper",
        "SearchHost", "StartMenuExperienceHost", "LockApp", "ScreenClippingHost",
    };

    /// <param name="exe">Полный путь программы впереди.</param>
    /// <param name="steam">Папка Steam (там кэш обложек); пусто, если неизвестна.</param>
    /// <param name="described">Название из свойств файла, для игр не из Steam.</param>
    /// <param name="gpuLoad">Загрузка видеокарты: незнакомую программу считаем игрой, только когда она занята.</param>
    public static GameInfo? Find(int process, string exe, string steam, string described, float gpuLoad)
    {
        var name = Path.GetFileNameWithoutExtension(exe.Replace('\\', '/'));
        if (NotGames.Contains(name)) return null;
        var parts = exe.Replace('\\', '/').Split('/');
        var at = Array.FindLastIndex(parts, p => p.Equals("steamapps", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 3 < parts.Length && parts[at + 1].Equals("common", StringComparison.OrdinalIgnoreCase))
        {
            var apps = string.Join('/', parts.Take(at + 1));
            var (id, title) = Manifest(apps, parts[at + 2]);
            var art = id.Length > 0 ? Path.Combine(steam.Length > 0 ? steam : Path.GetDirectoryName(apps)!, "appcache", "librarycache") : "";
            return new GameInfo(process, "steam:" + (id.Length > 0 ? id : parts[at + 2]), Clean(title.Length > 0 ? title : parts[at + 2]),
                Art(art, id, "library_hero") is { Length: > 0 } hero ? hero : Art(art, id, "header"), Art(art, id, "logo"));
        }
        var known = parts.Any(p => p.Equals("Games", StringComparison.OrdinalIgnoreCase) || p.Equals("Epic Games", StringComparison.OrdinalIgnoreCase)
            || p.Equals("XboxGames", StringComparison.OrdinalIgnoreCase) || p.Equals("GOG Galaxy", StringComparison.OrdinalIgnoreCase));
        if (!known && gpuLoad < 40) return null;
        return new GameInfo(process, "exe:" + name.ToLowerInvariant(), Clean(described.Trim().Length > 0 ? described : name));
    }

    private static string Clean(string title) => Regex.Replace(title, "[™®©]", "").Trim();

    private static (string Id, string Title) Manifest(string apps, string folder)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(file);
                if (string.Equals(Value(text, "installdir"), folder, StringComparison.OrdinalIgnoreCase))
                    return (Value(text, "appid"), Value(text, "name"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Steam: {e.Message}"); }
        return ("", "");
    }

    private static string Value(string text, string key) =>
        Regex.Match(text, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase).Groups[1].Value;

    /// <summary>Steam хранит обложки то как «id_имя.jpg», то в папке «id», иногда ещё глубже.</summary>
    private static string Art(string cache, string id, string name)
    {
        if (cache.Length == 0) return "";
        try
        {
            foreach (var ext in new[] { ".jpg", ".png" })
            {
                var flat = Path.Combine(cache, $"{id}_{name}{ext}");
                if (File.Exists(flat)) return flat;
                var folder = Path.Combine(cache, id);
                if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, name + ext, SearchOption.AllDirectories).FirstOrDefault() is { } found)
                    return found;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Обложки Steam: {e.Message}"); }
        return "";
    }
}
