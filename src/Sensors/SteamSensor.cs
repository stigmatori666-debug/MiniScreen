using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>Загрузки Steam для экрана «Загрузка игры».</summary>
public sealed class SteamSensor : ISensor
{
    private readonly SteamDownloads _downloads = new();
    private readonly string _steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", "") as string ?? "").Replace('/', '\\');
    private Dictionary<string, object> _values = new();
    private DateTime _next, _folders;
    private List<string> _libraries = new();
    private (string Id, string Path) _art;

    public void Read(IDictionary<string, object> data)
    {
        if (_steam.Length == 0) return;
        var now = DateTime.UtcNow;
        if (now >= _next)
        {
            _next = now.AddSeconds(2);
            _values = new();
            try
            {
                if (now >= _folders) (_libraries, _folders) = (SteamDownloads.Libraries(_steam).ToList(), now.AddMinutes(5));
                var games = _libraries.Where(Directory.Exists).SelectMany(l => Directory.EnumerateFiles(l, "appmanifest_*.acf"))
                    .Select(Manifest).OfType<SteamDownloads.Game>().ToList();
                _downloads.Read(games, now, _values);
                if (_values.TryGetValue("steam.id", out var id))
                {
                    if (_art.Id != (string)id) _art = ((string)id, SteamDownloads.Art(_steam, (string)id));
                    _values["steam.art"] = _art.Path;
                }
            }
            // Steam как раз переписывает файл — прочитаем через две секунды.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Steam: {e.Message}"); }
        }
        foreach (var (key, value) in _values) data[key] = value;
    }

    // Занятый файл пропускаем по одному и не мешаем Steam его переписывать.
    private static SteamDownloads.Game? Manifest(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var text = new StreamReader(file);
            return SteamDownloads.Parse(text.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
