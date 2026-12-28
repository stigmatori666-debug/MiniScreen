using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniScreen.App;

/// <summary>
/// Подключает Claude Code к программе: дописывает в его настройки (~/.claude/settings.json), куда слать сигналы.
/// Только по кнопке пользователя; перед изменением кладётся копия, «Отключить» убирает только своё.
/// </summary>
public static class ClaudeLink
{
    private const string Base = "http://127.0.0.1:5599/api/claude/";
    private const string Hook = Base + "hook";
    private const string Status = "curl.exe -s -m 2 -H \"Content-Type: application/json\" --data-binary \"@-\" " + Base + "status";

    private static readonly string[] Events =
    {
        "UserPromptSubmit", "PreToolUse", "PermissionRequest", "PostToolUse", "PostToolUseFailure", "Notification",
        "TaskCreated", "TaskCompleted", "Stop", "StopFailure", "SessionEnd",
    };

    public static string File => Path.Combine(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } custom ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
        "settings.json");

    public static bool Connected(string file)
    {
        try { return System.IO.File.Exists(file) && Read(file)["hooks"] is JsonObject hooks && hooks.Any(h => h.Value is JsonArray a && a.Any(Ours)); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <returns>true — лимиты тоже будут приходить; false — своя строка состояния уже занята, её не трогаем.</returns>
    public static bool Connect(string file)
    {
        var root = System.IO.File.Exists(file) ? Read(file) : new JsonObject();
        Remove(root);
        var hooks = root["hooks"] as JsonObject ?? (root["hooks"] is null ? new JsonObject() : throw new ArgumentException("В настройках Claude непонятный раздел hooks, ничего не менял"));
        root["hooks"] = hooks;
        foreach (var name in Events)
        {
            var list = hooks[name] as JsonArray ?? new JsonArray();
            hooks[name] = list;
            list.Add(new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "http", ["url"] = Hook, ["timeout"] = 2 }) });
        }
        var free = root["statusLine"] is null;
        if (free) root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = Status };
        Write(file, root);
        return free;
    }

    public static void Disconnect(string file)
    {
        if (!System.IO.File.Exists(file)) return;
        var root = Read(file);
        Remove(root);
        Write(file, root);
    }

    private static bool Ours(JsonNode? group) =>
        group is JsonObject g && g["hooks"] is JsonArray list && list.Any(h => h?["url"] is JsonValue v && v.TryGetValue<string>(out var url) && url == Hook);

    private static void Remove(JsonObject root)
    {
        if (root["statusLine"]?["command"] is JsonValue command && command.TryGetValue<string>(out var text) && text == Status) root.Remove("statusLine");
        if (root["hooks"] is not JsonObject hooks) return;
        foreach (var (name, value) in hooks.ToList())
        {
            if (value is not JsonArray list) continue;
            foreach (var group in list.Where(Ours).ToList()) list.Remove(group);
            if (list.Count == 0) hooks.Remove(name);
        }
        if (hooks.Count == 0) root.Remove("hooks");
    }

    private static JsonObject Read(string file)
    {
        var text = System.IO.File.ReadAllText(file);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
               ?? throw new ArgumentException("Настройки Claude выглядят непривычно, ничего не менял");
    }

    private static void Write(string file, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Копия того, что было до нас, делается один раз и потом не перезаписывается.
        if (System.IO.File.Exists(file) && !System.IO.File.Exists(file + ".miniscreen-backup")) System.IO.File.Copy(file, file + ".miniscreen-backup");
        System.IO.File.WriteAllText(file + ".tmp", root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        System.IO.File.Move(file + ".tmp", file, true);
    }
}
