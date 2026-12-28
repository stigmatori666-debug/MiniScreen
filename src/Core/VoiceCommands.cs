using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>
/// Разбор голосовой фразы в действие. Само распознавание речи сюда не входит: ему достаточно
/// отдать услышанный текст. Действия: next, light, secret, theme:имя (как у клавиш),
/// steam, claude, left («сколько осталось») и команды компьютеру: vol:up, vol:down, vol:mute, off:минуты,
/// off:cancel, open:название, tv и monitor — экран на телевизор и обратно (их выполняет App/PcControl).
/// </summary>
public static class VoiceCommands
{
    private static readonly string[] Numbers = { "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять" };
    private static readonly string[] Ordinals = { "первый", "второй", "третий", "четвертый", "пятый", "шестой", "седьмой", "восьмой", "девятый" };

    private static readonly (string Words, int Minutes)[] Delays =
        { ("минуту", 1), ("пять минут", 5), ("десять минут", 10), ("пятнадцать минут", 15), ("двадцать минут", 20), ("тридцать минут", 30), ("сорок минут", 40), ("час", 60) };

    public static string[] Words(string text) => text.ToLowerInvariant().Replace('ё', 'е')
        .Split(new[] { ' ', ',', '.', '!', '?', '(', ')', '«', '»', ':', '-' }, StringSplitOptions.RemoveEmptyEntries);

    /// <param name="secret">Секретное слово; несколько вариантов — через запятую.</param>
    /// <param name="keys">Клавиши нампада: «экран два» делает то же, что клавиша 2, если ей назначена тема.</param>
    /// <returns>Действие или null, если фраза не команда.</returns>
    public static string? Parse(string phrase, IReadOnlyList<(string Id, string Title)> themes, string secret = "",
        IReadOnlyDictionary<string, string>? keys = null, IEnumerable<string>? programs = null)
    {
        var said = Words(phrase);
        if (said.Length == 0) return null;
        if (secret.Split(',').Select(Words).Any(hidden => hidden.Length > 0 && hidden.All(said.Contains))) return "secret";
        if (Computer(said, programs) is { } command) return command;
        if (said.Any(w => w.StartsWith("следующ") || w == "дальше")) return "next";
        if (said.Any(w => w is "подсветка" or "подсветку" or "свет")) return "light";
        if (said.Any(w => w is "клод" or "клода" or "клоду" or "клодом" or "клоде")) return "claude";
        if (said.Contains("осталось")) return "left";
        // Тема по названию: берём самое длинное название, все слова которого прозвучали.
        var named = themes.Select(t => (t.Id, Name: Words(t.Title)))
            .Where(t => t.Name.Length > 0 && t.Name.All(said.Contains))
            .OrderByDescending(t => t.Name.Length)
            .Select(t => "theme:" + t.Id)
            .FirstOrDefault();
        if (named is not null) return named;
        if (said.Any(w => w.StartsWith("загрузк") || w.StartsWith("скачив") || w.StartsWith("качает"))) return "steam";
        // «Экран два», «тема номер три», «второй экран» или просто «два».
        var rest = said.Where(w => w is not ("экран" or "тема" or "тему" or "номер" or "покажи" or "включи")).ToArray();
        if (rest.Length != 1) return null;
        var number = Array.IndexOf(Numbers, rest[0]) + 1;
        if (number == 0) number = Array.IndexOf(Ordinals, rest[0]) + 1;
        if (number == 0 && !int.TryParse(rest[0], out number)) return null;
        if (keys is not null && keys.TryGetValue($"Num{number}", out var action) && action.StartsWith("theme:")) return action;
        return number >= 1 && number <= themes.Count ? "theme:" + themes[number - 1].Id : null;
    }

    private static string? Computer(string[] said, IEnumerable<string>? programs)
    {
        var line = $" {string.Join(' ', said)} ";
        if (said.Any(w => w.StartsWith("отмен")) && said.Any(w => w.StartsWith("выключени"))) return "off:cancel";
        // Выключаем только по полной фразе со сроком: случайное слово компьютер не тронет.
        if (said.Contains("компьютер") && said.Any(w => w is "выключи" or "выключить") && said.Contains("через"))
            return Delays.FirstOrDefault(d => line.EndsWith($" через {d.Words} ")) is { Minutes: > 0 } delay ? "off:" + delay.Minutes : null;
        if (said.Any(w => w is "телевизор" or "телевизоре" or "телек")) return "tv";
        if (said.Any(w => w is "монитор" or "мониторе")) return "monitor";
        if (said.Contains("тише")) return "vol:down";
        if (said.Contains("громче")) return "vol:up";
        if (said.Contains("звук")) return "vol:mute";
        if (!said.Any(w => w is "открой" or "запусти") || programs is null) return null;
        return programs.Where(n => line.Contains($" {n} ")).OrderByDescending(n => n.Length).Select(n => "open:" + n).FirstOrDefault();
    }

    /// <summary>Слова и фразы, которые должен уметь услышать распознаватель: ничего другого он не ищет.</summary>
    public static IReadOnlyList<string> Phrases(IEnumerable<string> titles, string wake, string secret, IEnumerable<string>? programs = null)
    {
        var list = new List<string>
        {
            "следующая тема", "следующий экран", "дальше", "подсветка", "выключи подсветку", "включи подсветку", "свет",
            "что там у клода", "что там по клоду", "покажи клод", "клод", "сколько осталось", "сколько осталось до конца загрузки",
            "покажи загрузку", "что качается", "загрузка", "экран", "тема", "номер", "покажи", "включи",
        };
        list.AddRange(new[] { "экран на телевизор", "переключи на телевизор", "на телевизор", "телевизор", "экран на монитор", "переключи на монитор", "на монитор", "монитор" });
        list.AddRange(new[] { "тише", "громче", "сделай тише", "сделай громче", "выключи звук", "включи звук", "отмени выключение" });
        list.AddRange(Delays.Select(d => "выключи компьютер через " + d.Words));
        list.AddRange((programs ?? Array.Empty<string>()).SelectMany(n => new[] { "открой " + n, "запусти " + n }));
        list.AddRange(Numbers);
        list.AddRange(Ordinals);
        list.AddRange(titles.Select(t => string.Join(' ', Words(t))));
        list.AddRange(secret.Split(',').Select(s => string.Join(' ', Words(s))));
        list.Add(string.Join(' ', Words(wake)));
        list.Add("[unk]"); // всё постороннее
        return list.Where(s => s.Length > 0).Distinct().ToList();
    }
}

/// <summary>Режим «постоянно»: команда считается, только если перед ней прозвучало слово-обращение.</summary>
public sealed class VoiceGate
{
    private DateTime _open;

    /// <returns>Текст команды; пустая строка — позвали и ждём команду; null — говорят не нам.</returns>
    public string? Hear(string phrase, string wake, DateTime now)
    {
        var said = VoiceCommands.Words(phrase);
        var name = VoiceCommands.Words(wake);
        if (said.Length == 0 || name.Length == 0) return null;
        for (var i = 0; i + name.Length <= said.Length; i++)
        {
            if (!said.Skip(i).Take(name.Length).SequenceEqual(name)) continue;
            var rest = string.Join(' ', said.Skip(i + name.Length));
            _open = rest.Length == 0 ? now.AddSeconds(6) : default;
            return rest;
        }
        if (now >= _open) return null;
        _open = default;
        return string.Join(' ', said);
    }
}
