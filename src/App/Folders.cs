using System;
using System.IO;

namespace MiniScreen.App;

/// <summary>
/// Где лежит сама программа и где то, что принадлежит пользователю. У установленной копии это
/// разные папки, поэтому обновление не трогает темы и настройки; при разработке — одна.
/// </summary>
public sealed record Folders(string Code, string Data, bool Installed)
{
    /// <summary>Такой файл кладёт рядом с программой установщик.</summary>
    public const string Marker = "installed.txt";

    /// <summary>Темы самого первого выпуска: их могли удалить ещё до того, как удалённые стали помечаться. Все остальные из обновлений добавляются сами.</summary>
    private static readonly string[] First = { "main.json", "clock.json", "cores.json", "neon.json", "safe.json", "t1.json" };

    public static Folders Find()
    {
        var code = Directory.GetCurrentDirectory();
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Directory.Exists(Path.Combine(folder.FullName, "web")) && Directory.Exists(Path.Combine(folder.FullName, "device")))
            {
                code = folder.FullName;
                break;
            }
        if (!File.Exists(Path.Combine(code, Marker))) return new Folders(code, code, false);
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MiniScreen");
        Seed(code, data);
        return new Folders(code, data, true);
    }

    /// <summary>Кладёт стандартные темы, которых ещё нет (и новые из обновления). Имеющиеся и удалённые не трогает.</summary>
    public static void Seed(string code, string data)
    {
        var to = Path.Combine(data, "themes", "layouts");
        var first = !Directory.Exists(to);
        Directory.CreateDirectory(to);
        var from = Path.Combine(code, "themes", "layouts");
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.GetFiles(from, "*.json"))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(to, name);
            // После первого запуска добавляем только новые темы: удалённые пользователем не возвращаются.
            if (!File.Exists(target) && !File.Exists(target + ".deleted") && (first || Array.IndexOf(First, name) < 0))
                File.Copy(file, target);
        }
    }
}
