using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>
/// Разбор голосовой фразы в действие. Само распознавание речи сюда не входит: ему достаточно
/// отдать услышанный текст. Действия те же, что у клавиш: next, light, theme:имя, и secret.
/// </summary>
public static class VoiceCommands
{
    private static string[] Words(string text) => text.ToLowerInvariant().Replace('ё', 'е')
        .Split(new[] { ' ', ',', '.', '!', '?', '(', ')', '«', '»', ':', '-' }, StringSplitOptions.RemoveEmptyEntries);

    /// <returns>Действие или null, если фраза не команда.</returns>
    public static string? Parse(string phrase, IEnumerable<(string Id, string Title)> themes, string secret = "")
    {
        var said = Words(phrase);
        if (said.Length == 0) return null;
        var hidden = Words(secret);
        if (hidden.Length > 0 && hidden.All(said.Contains)) return "secret";
        if (said.Any(w => w.StartsWith("следующ") || w == "дальше")) return "next";
        if (said.Any(w => w is "подсветка" or "подсветку" or "свет")) return "light";
        // Тема по названию: берём самое длинное название, все слова которого прозвучали.
        return themes.Select(t => (t.Id, Name: Words(t.Title)))
            .Where(t => t.Name.Length > 0 && t.Name.All(said.Contains))
            .OrderByDescending(t => t.Name.Length)
            .Select(t => "theme:" + t.Id)
            .FirstOrDefault();
    }
}
