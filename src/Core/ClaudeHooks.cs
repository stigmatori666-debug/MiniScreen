using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MiniScreen.Core;

/// <summary>
/// Переводит сигналы Claude Code (хуки, POST /api/claude/hook) в то, что показывает «Экран Claude».
/// Всё берётся из самих сигналов: нейросеть ничего для экрана не пишет и лимит не тратится.
/// </summary>
public static class ClaudeHooks
{
    private sealed class Session
    {
        public string Task = "";
        public bool Asking;
        public readonly SortedDictionary<string, (string Subject, bool Done)> Steps = new(StringComparer.Ordinal);
    }

    private static readonly Dictionary<string, Session> Sessions = new();

    public static ClaudeState.Report? Translate(JsonElement e)
    {
        static string Get(JsonElement o, string key) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        static string Line(string s) => s.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', ' ').Replace("**", "").Replace("`", "")).FirstOrDefault(l => l.Length > 0) ?? "";
        static string File(string path) => path.Split('/', '\\').Last();

        var (kind, id) = (Get(e, "hook_event_name"), Get(e, "session_id"));
        if (kind.Length == 0 || id.Length == 0) return null;
        // Помощники внутри Claude не должны перебивать главное дело; но их просьбы о разрешении важны.
        if (Get(e, "agent_id").Length > 0 && kind != "PermissionRequest") return null;
        var input = e.TryGetProperty("tool_input", out var ti) ? ti : default;
        var tool = Get(e, "tool_name");

        lock (Sessions)
        {
            if (kind == "SessionEnd" || kind == "StopFailure" || kind == "Notification" && Get(e, "notification_type") == "idle_prompt")
            {
                Sessions.Remove(id);
                return new(id, "gone", null, null, null, null, null, null, null, null);
            }
            if (!Sessions.TryGetValue(id, out var s))
            {
                if (Sessions.Count >= 50) Sessions.Clear();
                Sessions[id] = s = new Session();
            }
            ClaudeState.Report Tell(string state, string detail = "", string? question = null)
            {
                s.Asking = state == "waiting";
                var done = s.Steps.Values.Count(x => x.Done);
                var total = s.Steps.Count;
                var current = s.Steps.Values.FirstOrDefault(x => !x.Done).Subject;
                return new(id, state, question ?? (state == "working" && current is { Length: > 0 } ? current : s.Task), detail,
                    total > 0 ? Math.Min(done + 1, total) : 0, total, null, null, null, null);
            }

            switch (kind)
            {
                case "UserPromptSubmit":
                    // Служебная обёртка в угловых скобках вместо слов человека: показывать её незачем.
                    var prompt = Get(e, "prompt").TrimStart();
                    s.Task = prompt.StartsWith('<') ? "" : Line(prompt);
                    if (s.Steps.Values.All(x => x.Done)) s.Steps.Clear();
                    return Tell("working");

                case "PreToolUse" when tool == "AskUserQuestion":
                    var question = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("questions", out var q) && q.ValueKind == JsonValueKind.Array && q.GetArrayLength() > 0
                        ? Get(q[0], "question") : "";
                    return Tell("waiting", question: question.Length > 0 ? question : "Claude спрашивает");

                case "PreToolUse" when tool == "ExitPlanMode":
                    return Tell("waiting", question: "Одобрить план?");

                case "PreToolUse" when tool == "TodoWrite": // старый список дел приходит целиком
                    if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("todos", out var todos) && todos.ValueKind == JsonValueKind.Array)
                    {
                        s.Steps.Clear();
                        var n = 0;
                        foreach (var todo in todos.EnumerateArray())
                            s.Steps[$"{n++:000}"] = (Get(todo, "content"), Get(todo, "status") == "completed");
                    }
                    return Tell("working");

                case "PreToolUse":
                    var said = Get(input, "description");
                    var file = File(Get(input, "file_path"));
                    return Tell("working", tool switch
                    {
                        "Read" => "Читаю " + file,
                        "Edit" or "Write" or "NotebookEdit" => "Меняю " + file,
                        "Grep" or "Glob" => "Ищу в файлах",
                        "WebSearch" or "WebFetch" => "Смотрю в интернете",
                        "Bash" or "PowerShell" => said.Length > 0 ? said : "Выполняю команду",
                        _ => said,
                    });

                case "PermissionRequest":
                    var what = Get(input, "description") is { Length: > 0 } d ? d
                        : Get(input, "file_path") is { Length: > 0 } f ? (tool == "Read" ? "прочитать " : "изменить ") + File(f)
                        : Get(input, "command") is { Length: > 0 } c ? Line(c) : tool;
                    // Для вопроса и плана разрешение спрашивают тоже: их текст уже на экране.
                    return tool is "AskUserQuestion" or "ExitPlanMode" ? null : Tell("waiting", question: "Разрешить: " + what);

                case "PostToolUse" or "PostToolUseFailure":
                    return Tell("working");

                case "Notification" when Get(e, "notification_type") is "permission_prompt" or "elicitation_dialog":
                    return s.Asking ? null : Tell("waiting", question: "Claude ждёт ваш ответ");

                case "TaskCreated":
                    s.Steps[Get(e, "task_id").PadLeft(6, '0')] = (Get(e, "task_subject"), false);
                    return Tell("working");

                case "TaskCompleted":
                    s.Steps[Get(e, "task_id").PadLeft(6, '0')] = (Get(e, "task_subject"), true);
                    return Tell("working");

                case "Stop":
                    var answer = Line(Get(e, "last_assistant_message"));
                    return Tell("done", question: answer.Length > 0 ? answer : s.Task);

                default:
                    return null;
            }
        }
    }

    /// <summary>Расход лимитов: Claude Code в терминале отдаёт его строке состояния. Отвечаем текстом этой строки.</summary>
    public static (ClaudeState.Report? Report, string Line) Limits(JsonElement e)
    {
        float? five = null, week = null;
        long? resetFive = null, resetWeek = null;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
        {
            (five, resetFive) = Window("five_hour");
            (week, resetWeek) = Window("seven_day");

            (float?, long?) Window(string name)
            {
                if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return (null, null);
                float? used = w.TryGetProperty("used_percentage", out var u) && u.ValueKind == JsonValueKind.Number ? (float)u.GetDouble() : null;
                long? reset = w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.Number ? (long)r.GetDouble() : null;
                return (used, reset);
            }
        }
        var line = string.Join(" · ", new[] { five is { } a ? $"5 ч {a:0}%" : null, week is { } b ? $"неделя {b:0}%" : null }.Where(x => x is not null));
        return (five is null && week is null ? null : new(null, null, null, null, null, null, five, week, resetFive, resetWeek), line);
    }
}
