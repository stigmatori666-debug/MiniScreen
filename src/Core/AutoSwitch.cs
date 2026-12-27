using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>Какую тему показывать сейчас по правилам пользователя.</summary>
public static class AutoSwitch
{
    /// <returns>null, если ни у одной темы нет правил; иначе тема (по умолчанию основная).</returns>
    public static string? Pick(IReadOnlyList<(string Id, Layout Layout)> layouts, TimeSpan now, Func<string, bool> running)
    {
        var ruled = layouts.Where(l => !l.Layout.Auto.Empty).ToList();
        if (ruled.Count == 0) return null;
        // Запущенная программа важнее расписания.
        var byApp = ruled.FirstOrDefault(l => l.Layout.Auto.App.Length > 0 && running(l.Layout.Auto.App)
                                              && InTime(l.Layout.Auto, now, whenEmpty: true));
        if (byApp.Id is not null) return byApp.Id;
        var byTime = ruled.FirstOrDefault(l => l.Layout.Auto.App.Length == 0 && InTime(l.Layout.Auto, now, whenEmpty: false));
        return byTime.Id ?? LayoutStore.Main;
    }

    /// <summary>Действующая сцена: сначала по запущенной программе, потом по часам; null — ни одна.</summary>
    public static Scene? Current(IReadOnlyList<Scene> scenes, TimeSpan now, Func<string, bool> running)
    {
        AutoRule Rule(Scene s) => new() { From = s.From, To = s.To, App = s.App };
        return scenes.FirstOrDefault(s => s.App.Length > 0 && running(s.App) && InTime(Rule(s), now, whenEmpty: true))
               ?? scenes.FirstOrDefault(s => s.App.Length == 0 && InTime(Rule(s), now, whenEmpty: false));
    }

    private static bool InTime(AutoRule rule, TimeSpan now, bool whenEmpty)
    {
        if (!TimeSpan.TryParse(rule.From, CultureInfo.InvariantCulture, out var from) ||
            !TimeSpan.TryParse(rule.To, CultureInfo.InvariantCulture, out var to)) return whenEmpty;
        return from <= to ? now >= from && now < to : now >= from || now < to; // промежуток через полночь
    }
}
