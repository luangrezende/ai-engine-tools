using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIEngineTools.Application.Sync;
using AIEngineTools.Core.Security;

namespace AIEngineTools.Application.Insights;

public sealed record ProjectHook(string Event, string? Matcher, string Command, int? Timeout);

public sealed record HookSaveResult(bool Ok, IReadOnlyList<string> Errors, string? BackupId);

// Edits only the project's own `hooks` in .claude/settings.json; hooks shipped by plugins live in the framework and are not touched here.
public static class ProjectHookEditor
{
    public static readonly string[] KnownEvents =
    [
        "PreToolUse", "PostToolUse", "PostToolUseFailure", "PermissionRequest", "UserPromptSubmit", "Notification", "Stop", "SubagentStart", "SubagentStop",
        "PreCompact", "SessionStart", "SessionEnd",
    ];

    private static readonly string[] MatcherEvents = ["PreToolUse", "PostToolUse", "PostToolUseFailure", "PermissionRequest", "Notification", "SessionStart", "PreCompact", "SubagentStart", "SubagentStop"];

    public static string SettingsPath(string projectDir) => Path.Combine(projectDir, ".claude", "settings.json");

    private static string BackupRoot(string projectDir) => Path.Combine(projectDir, ".claude", ".ai-engine", "backups");

    public static IReadOnlyList<ProjectHook> List(string projectDir)
    {
        var list = new List<ProjectHook>();
        if (Json.ReadNode(SettingsPath(projectDir))?["hooks"] is not JsonObject events)
        {
            return list;
        }
        foreach (var (evt, groups) in events)
        {
            foreach (var group in groups?.AsArray() ?? [])
            {
                foreach (var hook in group?["hooks"]?.AsArray() ?? [])
                {
                    if (hook?["command"]?.GetValue<string>() is { } command)
                    {
                        list.Add(new ProjectHook(evt, group?["matcher"]?.GetValue<string>(), command, hook["timeout"]?.GetValue<int>()));
                    }
                }
            }
        }
        return list;
    }

    public static IReadOnlyList<string> Validate(ProjectHook hook)
    {
        var errors = new List<string>();
        if (!KnownEvents.Contains(hook.Event, StringComparer.Ordinal))
        {
            errors.Add($"unknown event: {hook.Event} (valid: {string.Join(", ", KnownEvents)})");
        }
        if (string.IsNullOrWhiteSpace(hook.Command) || hook.Command.Contains('\n'))
        {
            errors.Add("the command is required and must be a single line");
        }
        else if (SecretScanner.Scan(hook.Command).Count > 0)
        {
            errors.Add("the command looks like it contains a secret; use an environment variable");
        }
        if (hook.Timeout is not { } t || t is < 1 or > 600)
        {
            errors.Add("the timeout must be between 1 and 600 seconds");
        }
        if (!string.IsNullOrWhiteSpace(hook.Matcher))
        {
            if (!MatcherEvents.Contains(hook.Event, StringComparer.Ordinal))
            {
                errors.Add($"event {hook.Event} does not accept a matcher");
            }
            else
            {
                try
                {
                    _ = new Regex(hook.Matcher, RegexOptions.None, TimeSpan.FromMilliseconds(200));
                }
                catch (ArgumentException e)
                {
                    errors.Add("invalid matcher: " + e.Message);
                }
            }
        }
        return errors;
    }

    public static HookSaveResult Save(string projectDir, ProjectHook hook, ProjectHook? replacing = null) => Mutate(projectDir, hook, events =>
    {
        if (replacing is not null)
        {
            RemoveFrom(events, replacing);
        }
        var groups = events[hook.Event] as JsonArray ?? [];
        events[hook.Event] = groups;
        var matcher = string.IsNullOrWhiteSpace(hook.Matcher) ? null : hook.Matcher;
        var group = groups.OfType<JsonObject>().FirstOrDefault(g => (g["matcher"]?.GetValue<string>()) == matcher);
        if (group is null)
        {
            group = new JsonObject();
            if (matcher is not null)
            {
                group["matcher"] = matcher;
            }
            group["hooks"] = new JsonArray();
            groups.Add(group);
        }
        ((JsonArray)group["hooks"]!).Add(new JsonObject { ["type"] = "command", ["command"] = hook.Command, ["timeout"] = hook.Timeout });
    });

    public static HookSaveResult Remove(string projectDir, ProjectHook hook) => Mutate(projectDir, null, events => RemoveFrom(events, hook));

    private static void RemoveFrom(JsonObject events, ProjectHook hook)
    {
        if (events[hook.Event] is not JsonArray groups)
        {
            return;
        }
        var matcher = string.IsNullOrWhiteSpace(hook.Matcher) ? null : hook.Matcher;
        foreach (var group in groups.OfType<JsonObject>().Where(g => g["matcher"]?.GetValue<string>() == matcher).ToList())
        {
            var inner = (JsonArray)group["hooks"]!;
            foreach (var h in inner.OfType<JsonObject>().Where(h => h["command"]?.GetValue<string>() == hook.Command).ToList())
            {
                inner.Remove(h);
            }
            if (inner.Count == 0)
            {
                groups.Remove(group);
            }
        }
        if (groups.Count == 0)
        {
            events.Remove(hook.Event);
        }
    }

    private static HookSaveResult Mutate(string projectDir, ProjectHook? toValidate, Action<JsonObject> change)
    {
        if (toValidate is not null && Validate(toValidate) is { Count: > 0 } errors)
        {
            return new HookSaveResult(false, errors, null);
        }
        var path = SettingsPath(projectDir);
        return Files.WithLock(path, () =>
        {
            JsonObject root;
            try
            {
                root = Json.ReadNode(path) ?? [];
            }
            catch (System.Text.Json.JsonException e)
            {
                return new HookSaveResult(false, [$"invalid settings.json, nothing was written: {e.Message}"], null);
            }
            var events = root["hooks"] as JsonObject ?? [];
            root["hooks"] = events;
            change(events);
            if (events.Count == 0)
            {
                root.Remove("hooks");
            }
            var backup = Backups.Create(projectDir, BackupRoot(projectDir), "hooks", [path]);
            Json.WriteNode(path, root);
            return new HookSaveResult(true, [], backup);
        });
    }
}
