using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.App;

/// <summary>
/// Голосовые команды самому компьютеру: звук, выключение через N минут с отменой и запуск программ из списка
/// пользователя. Всё на месте, без интернета. Ничего сверх списка здесь запустить нельзя.
/// Как добавить команду: фраза в <see cref="VoiceCommands"/> (разбор и список слов), действие здесь.
/// </summary>
public static class PcControl
{
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    /// <returns>Что сказать на экране; null — действие не для компьютера.</returns>
    public static string? Do(string action, IReadOnlyDictionary<string, string> programs)
    {
        switch (action)
        {
            case "vol:up": Press(0xAF, 5); return "Громче";
            case "vol:down": Press(0xAE, 5); return "Тише";
            case "vol:mute": Press(0xAD, 1); return "Звук выключен или включён";
            case "off:cancel": Shutdown("/a"); return "Выключение отменено";
        }
        if (action.StartsWith("off:") && int.TryParse(action[4..], out var minutes) && minutes is > 0 and <= 180)
        {
            Shutdown($"/s /t {minutes * 60}");
            return $"Выключу через {minutes} мин. Отмена: «отмени выключение»";
        }
        if (!action.StartsWith("open:") || !programs.TryGetValue(action[5..], out var path)) return null;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }); }
        catch (Exception e) when (e is Win32Exception or ArgumentException or FileNotFoundException)
        {
            Console.Error.WriteLine($"Запуск «{action[5..]}»: {e.Message}");
            return $"Не открылось: {action[5..]}";
        }
        return "Открываю: " + action[5..];
    }

    /// <summary>Строки «название = путь или ссылка» из настроек; название — то, что говорят после «открой».</summary>
    public static Dictionary<string, string> Programs(string text) => text.Split('\n')
        .Select(line => line.Split('=', 2)).Where(p => p.Length == 2)
        .Select(p => (Name: string.Join(' ', VoiceCommands.Words(p[0])), Path: p[1].Trim().Trim('"')))
        .Where(p => p.Name.Length > 0 && p.Path.Length > 0)
        .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Last().Path);

    private static void Press(byte key, int times)
    {
        for (var i = 0; i < times; i++) { keybd_event(key, 0, 0, IntPtr.Zero); keybd_event(key, 0, 2, IntPtr.Zero); }
    }

    private static void Shutdown(string arguments) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments) { CreateNoWindow = true, UseShellExecute = false });
}
