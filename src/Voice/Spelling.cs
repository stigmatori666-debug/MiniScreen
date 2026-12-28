using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniScreen.Voice;

/// <summary>
/// Распознаватель слышит только слова из своего словаря. Если придуманное слово («любва») там нет,
/// слушаем похожие: с теми же согласными и другими гласными («любовь», «любви»).
/// </summary>
public static class Spelling
{
    private const string Vowels = "аеиоуыэюяь";

    /// <summary>Знакомые словарю слова, отличающиеся от данного не больше чем двумя гласными; ближайшие первыми.</summary>
    public static IReadOnlyList<string> Similar(string word, Func<string, bool> known, int max = 8)
    {
        var found = new List<string>();
        var seen = new HashSet<string> { word };
        var layer = new List<string> { word };
        for (var depth = 0; depth < 2 && word.Length <= 12; depth++)
        {
            layer = layer.SelectMany(Edits).Where(seen.Add).ToList();
            found.AddRange(layer.Where(known).OrderByDescending(w => Prefix(w, word)).ThenBy(w => w.Length).ThenBy(w => w, StringComparer.Ordinal));
        }
        return found.Take(max).ToList();
    }

    /// <summary>Секретные варианты через запятую плюс замены для незнакомых слов; note — что сказать пользователю.</summary>
    public static (string Secret, string Note) Expand(string secret, Func<string, bool> known)
    {
        var all = new List<string>();
        var notes = new List<string>();
        foreach (var variant in secret.Split(',').Select(s => Core.VoiceCommands.Words(s)).Where(w => w.Length > 0))
        {
            all.Add(string.Join(' ', variant));
            for (var i = 0; i < variant.Length; i++)
            {
                if (known(variant[i])) continue;
                var similar = Similar(variant[i], known);
                notes.Add(similar.Count > 0
                    ? $"Слова «{variant[i]}» нет в словаре распознавателя, поэтому слушаю похожие: {string.Join(", ", similar)}."
                    : $"Слова «{variant[i]}» нет в словаре распознавателя, голосом оно не сработает. Придумайте другое.");
                all.AddRange(similar.Select(s => string.Join(' ', variant.Select((w, n) => n == i ? s : w))));
            }
        }
        return (string.Join(',', all.Distinct()), string.Join(' ', notes));
    }

    private static IEnumerable<string> Edits(string word)
    {
        for (var i = 0; i <= word.Length; i++)
        {
            foreach (var v in Vowels)
            {
                yield return word[..i] + v + word[i..];
                if (i < word.Length && Vowels.Contains(word[i])) yield return word[..i] + v + word[(i + 1)..];
            }
            if (i < word.Length && Vowels.Contains(word[i])) yield return word.Remove(i, 1);
        }
    }

    private static int Prefix(string a, string b) => a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
}
