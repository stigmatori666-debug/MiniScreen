using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MiniScreen.Core;

/// <summary>
/// Что сейчас качает Steam: читаем его файлы на этом компьютере (steamapps/appmanifest_*.acf), в сеть не ходим.
/// Скорость и остаток времени считаем сами по тому, как растёт число скачанных байтов.
/// </summary>
public sealed class SteamDownloads
{
    public sealed record Game(string Id, string Name, long Done, long Total, int Flags);

    private const int Paused = 512, Downloading = 1 << 20;

    private readonly Dictionary<string, (long Done, DateTime Moved)> _seen = new();
    private readonly Queue<(DateTime At, long Done)> _trail = new();
    private string _current = "";
    private Game? _finished, _last;
    private DateTime _finishedAt;

    private static string Value(string text, string key) =>
        Regex.Match(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value.Replace(@"\\", @"\").Replace("\\\"", "\"") : "";

    public static Game? Parse(string manifest)
    {
        static long Number(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var id = Value(manifest, "appid");
        return id.Length == 0 ? null : new Game(id, Value(manifest, "name"), Number(Value(manifest, "BytesDownloaded")), Number(Value(manifest, "BytesToDownload")), (int)Number(Value(manifest, "StateFlags")));
    }

    /// <summary>Папки с играми: сам Steam и добавленные библиотеки.</summary>
    public static IEnumerable<string> Libraries(string steam)
    {
        var folders = new List<string> { Path.Combine(steam, "steamapps") };
        var list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(list))
            folders.AddRange(Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\"").Select(m => Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps")));
        return folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Обложка игры из кэша самого Steam, пусто — не нашлась.</summary>
    public static string Art(string steam, string id)
    {
        var cache = Path.Combine(steam, "appcache", "librarycache");
        foreach (var name in new[] { "library_hero.jpg", "header.jpg" })
        {
            var flat = Path.Combine(cache, $"{id}_{name}");
            if (File.Exists(flat)) return flat;
            var folder = Path.Combine(cache, id);
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault() is { } found) return found;
        }
        return "";
    }

    /// <summary>Кладёт в data ключи steam.*; нет загрузки — не кладёт ничего.</summary>
    public void Read(IEnumerable<Game> games, DateTime now, IDictionary<string, object> data)
    {
        Game? active = null;
        var best = DateTime.MinValue;
        foreach (var game in games)
        {
            // «Движется» — байты выросли недавно или Steam сам пишет, что качает.
            var moved = !_seen.TryGetValue(game.Id, out var old) ? DateTime.MinValue : game.Done > old.Done ? now : old.Moved;
            _seen[game.Id] = (game.Done, moved);
            // Закончив, Steam может обнулить счётчики и оставить только «установлена» (4): берём прежний размер.
            if (game.Id == _current && (game.Total > 0 && game.Done >= game.Total || game.Flags == 4)) (_finished, _finishedAt, _current) = (_last, now, "");
            if (game.Total <= 0 || game.Done >= game.Total || (game.Flags & Paused) != 0) continue;
            if ((game.Flags & Downloading) == 0 && now - moved > TimeSpan.FromMinutes(2)) continue;
            if (active is null || moved > best || moved == best && game.Id == _current) (active, best) = (game, moved);
        }
        if (active is null)
        {
            if (_finished is { } done && now - _finishedAt < TimeSpan.FromSeconds(40))
                (data["steam.state"], data["steam.id"], data["steam.name"], data["steam.percent"], data["steam.total"]) =
                    ("done", done.Id, done.Name, 100f, done.Total / 1073741824f);
            _trail.Clear();
            return;
        }
        if (active.Id != _current) { _trail.Clear(); _current = active.Id; }
        _finished = null;
        _last = active;
        if (_trail.Count == 0 || _trail.Last().Done != active.Done) _trail.Enqueue((now, active.Done));
        while (_trail.Count > 2 && now - _trail.Peek().At > TimeSpan.FromSeconds(30)) _trail.Dequeue();
        data["steam.state"] = "loading";
        data["steam.id"] = active.Id;
        data["steam.name"] = active.Name;
        data["steam.percent"] = (float)(100.0 * active.Done / active.Total);
        data["steam.done"] = active.Done / 1073741824f;
        data["steam.total"] = active.Total / 1073741824f;
        var first = _trail.Peek();
        var seconds = (_trail.Last().At - first.At).TotalSeconds;
        // Давно не росло — скорость неизвестна, старую не показываем.
        if (seconds < 3 || now - _trail.Last().At > TimeSpan.FromSeconds(45)) return;
        var speed = (_trail.Last().Done - first.Done) / seconds;
        data["steam.speed"] = (float)(speed / 1048576);
        if (speed > 1000) data["steam.eta"] = (float)((active.Total - active.Done) / speed / 60);
    }
}
