using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MiniScreen.Core;

/// <summary>Все темы пользователя: по файлу на тему в themes/layouts.</summary>
public sealed class LayoutStore
{
    public const string Main = "main";

    private readonly string _folder;
    private readonly SortedDictionary<string, Layout> _layouts = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public LayoutStore(string root)
    {
        _folder = Path.Combine(root, "themes", "layouts");
        Directory.CreateDirectory(_folder);
        Rescan();
        if (!_layouts.ContainsKey(Main)) _layouts[Main] = new Layout { Title = "Основная" };
    }

    private readonly HashSet<string> _broken = new();

    /// <summary>Подхватывает темы, чьи файлы появились в папке: перезапускать программу не нужно.</summary>
    public void Rescan()
    {
        lock (_lock)
        foreach (var file in Directory.GetFiles(_folder, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (_layouts.ContainsKey(id) || _broken.Contains(id)) continue;
            try
            {
                CheckId(id);
                _layouts[id] = Engine.Validate(JsonSerializer.Deserialize<Layout>(File.ReadAllText(file), Engine.Json)!);
            }
            catch (Exception e)
            {
                // Испорченный файл не трогаем, просто не показываем.
                _broken.Add(id);
                Console.Error.WriteLine($"Тема {id} не прочиталась: {e.Message}");
            }
        }
    }

    private static void CheckId(string id)
    {
        if (id.Length is 0 or > 30 || !id.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Недопустимое имя темы");
    }

    /// <summary>Имя файла темы на экране.</summary>
    public static string ScreenName(string id) => id == Main ? "MiniPC" : "MiniPC" + id;

    // Темы об одном и том же стоят рядом: процессор, ядра, видеокарта, память. Остальные по имени файла.
    private static string Place(string id) => id switch { "cores" => "cpu1", "gpu" => "cpu2", "ram" => "cpu3", _ => id };

    public IReadOnlyList<(string Id, Layout Layout)> All
    {
        get { lock (_lock) return _layouts.OrderBy(p => p.Key != Main).ThenBy(p => Place(p.Key), StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToList(); }
    }

    public Layout Get(string id)
    {
        lock (_lock)
            return _layouts.TryGetValue(id, out var layout) ? layout : throw new ArgumentException("Такой темы нет");
    }

    public void Save(string id, Layout layout)
    {
        CheckId(id);
        Engine.Validate(layout);
        lock (_lock)
        {
            _layouts[id] = layout;
            var path = Path.Combine(_folder, id + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(layout, Engine.Json));
            File.Move(path + ".tmp", path, true);
        }
    }

    /// <summary>Новая тема — копия указанной.</summary>
    public string Copy(string from)
    {
        lock (_lock)
        {
            var copy = JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(Get(from), Engine.Json), Engine.Json)!;
            copy.Title += " (копия)";
            copy.Auto = new AutoRule();
            var number = 1;
            while (_layouts.ContainsKey($"t{number}") || File.Exists(Path.Combine(_folder, $"t{number}.json"))) number++;
            Save($"t{number}", copy);
            return $"t{number}";
        }
    }

    /// <summary>Убирает тему; файл остаётся рядом с расширением .deleted.</summary>
    public void Delete(string id)
    {
        lock (_lock)
        {
            if (id == Main) throw new ArgumentException("Основную тему удалить нельзя");
            Get(id);
            _layouts.Remove(id);
            var path = Path.Combine(_folder, id + ".json");
            if (File.Exists(path)) File.Move(path, path + ".deleted", true);
        }
    }
}
