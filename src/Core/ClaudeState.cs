using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>
/// Чем занят Claude. Сообщают сами сеансы (POST /api/claude), их может быть несколько сразу:
/// показываем того, кто ждёт ответа, иначе самого свежего. Молчащий сеанс забывается.
/// </summary>
public sealed class ClaudeState : ISensor
{
    public sealed record Report(string? Session, string? State, string? Task, string? Detail, float? Step, float? Total,
        float? Limit5, float? Limit7, long? Reset5, long? Reset7);

    private sealed record Seen(string State, string Task, string Detail, float? Step, float? Total, DateTime Since, DateTime At);

    private static readonly Dictionary<string, Seen> Sessions = new();
    private static (float Percent, DateTime Until)? _five, _week;

    private static TimeSpan Life(string state) => state switch
    {
        "waiting" => TimeSpan.FromHours(2),    // вопрос ждёт, пока на него не ответят
        "working" => TimeSpan.FromMinutes(12), // одна долгая команда может молчать до десяти минут
        _ => TimeSpan.FromSeconds(25),         // «Готово» показали и хватит
    };

    public static void Accept(Report r, DateTime now)
    {
        lock (Sessions)
        {
            if (r.Limit5 is { } five) _five = (Math.Clamp(five, 0, 100), Until(r.Reset5, now.AddHours(5)));
            if (r.Limit7 is { } week) _week = (Math.Clamp(week, 0, 100), Until(r.Reset7, now.AddDays(7)));
            if (r.State is null) return;
            var id = Cut(r.Session, 80);
            if (r.State == "gone") { Sessions.Remove(id); return; }
            if (r.State is not ("working" or "waiting" or "done")) throw new ArgumentException("Неизвестное состояние");
            var old = Sessions.GetValueOrDefault(id);
            // Чего в сообщении нет, остаётся прежним: шаги приходят отдельно от дела.
            Sessions[id] = new Seen(r.State, r.Task is null ? old?.Task ?? "" : Cut(r.Task, 90), r.Detail is null ? old?.Detail ?? "" : Cut(r.Detail, 90),
                r.Step ?? old?.Step, r.Total ?? old?.Total, old?.State == r.State ? old.Since : now, now);
        }

        static string Cut(string? s, int most) => (s ?? "").ReplaceLineEndings(" ").Trim() is var t && t.Length > most ? t[..(most - 1)] + "…" : t;
        static DateTime Until(long? unix, DateTime fallback) => unix is > 0 and < 32503680000 ? DateTimeOffset.FromUnixTimeSeconds(unix.Value).UtcDateTime : fallback;
    }

    public void Read(IDictionary<string, object> data) => Read(data, DateTime.UtcNow);

    public static void Read(IDictionary<string, object> data, DateTime now)
    {
        lock (Sessions)
        {
            foreach (var id in Sessions.Where(s => now - s.Value.At > Life(s.Value.State)).Select(s => s.Key).ToList()) Sessions.Remove(id);
            // После сброса лимита старое число уже неправда.
            if (_five is { } five && five.Until > now) (data["claude.limit5"], data["claude.reset5"]) = (five.Percent, (float)(five.Until - now).TotalMinutes);
            if (_week is { } week && week.Until > now) (data["claude.limit7"], data["claude.reset7"]) = (week.Percent, (float)(week.Until - now).TotalMinutes);
            if (Sessions.Count == 0) return;
            var one = Sessions.Values.OrderByDescending(s => s.State == "waiting").ThenByDescending(s => s.State == "working").ThenByDescending(s => s.At).First();
            data["claude.state"] = one.State;
            data["claude.task"] = one.Task;
            data["claude.detail"] = one.Detail;
            data["claude.since"] = (float)(now - one.Since).TotalSeconds;
            data["claude.count"] = (float)Sessions.Values.Count(s => s.State != "done");
            if (one is { Step: { } step, Total: { } total } && total > 0) (data["claude.step"], data["claude.total"]) = (Math.Clamp(step, 0, total), total);
        }
    }
}
