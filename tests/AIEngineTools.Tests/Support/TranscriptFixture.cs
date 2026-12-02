using System.Text.Json;

namespace AIEngineTools.Tests.Support;

// Synthetic Claude Code session logs in the shape the real ones have: one line per content block, each repeating the
// response usage, plus the start-of-session attachments.
public static class TranscriptFixture
{
    public static string Session(string claudeDir, string cwd, string session, DateTimeOffset at, params string[] lines)
    {
        var dir = Path.Combine(claudeDir, "projects", Folder(cwd));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, session + ".jsonl");
        File.WriteAllLines(file, lines);
        File.SetLastWriteTimeUtc(file, at.UtcDateTime.AddMinutes(5));
        return file;
    }

    public static string Subagent(string claudeDir, string cwd, string session, string agent, DateTimeOffset at, params string[] lines)
    {
        var dir = Path.Combine(claudeDir, "projects", Folder(cwd), session, "subagents");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"agent-{agent}.jsonl");
        File.WriteAllLines(file, lines);
        File.SetLastWriteTimeUtc(file, at.UtcDateTime.AddMinutes(5));
        return file;
    }

    private static string Folder(string cwd) => new([.. cwd.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

    private static string Line(object value) => JsonSerializer.Serialize(value);

    public static string Attachment(string cwd, DateTimeOffset at, object attachment) =>
        Line(new { type = "attachment", timestamp = at.ToString("O"), cwd, version = "2.1.332", attachment });

    public static string SkillListing(string cwd, DateTimeOffset at, int count, int chars) =>
        Attachment(cwd, at, new { type = "skill_listing", content = new string('s', chars), skillCount = count });

    public static string AgentListing(string cwd, DateTimeOffset at, params string[] agents) =>
        Attachment(cwd, at, new { type = "agent_listing_delta", addedTypes = agents, addedLines = agents.Select(a => $"- {a}: description of agent {a}").ToArray() });

    public static string DeferredTools(string cwd, DateTimeOffset at, params string[] names) =>
        Attachment(cwd, at, new { type = "deferred_tools_delta", addedNames = names, addedLines = names });

    public static string McpInstructions(string cwd, DateTimeOffset at, string server, int chars) =>
        Attachment(cwd, at, new { type = "mcp_instructions_delta", addedNames = new[] { server }, addedBlocks = new[] { new string('i', chars) } });

    public static string Hook(string cwd, DateTimeOffset at, string hookEvent, string command, long ms) =>
        Attachment(cwd, at, new { type = "hook_success", hookEvent, command, durationMs = ms });

    public static string Assistant(string cwd, DateTimeOffset at, string messageId, long input, long cacheRead, long cacheWrite, long output, object? block = null) =>
        Line(new
        {
            type = "assistant",
            timestamp = at.ToString("O"),
            cwd,
            version = "2.1.332",
            sessionId = "s",
            message = new
            {
                id = messageId,
                model = "claude-opus-5-5",
                content = new[] { block ?? new { type = "text", text = "ok" } },
                usage = new { input_tokens = input, cache_read_input_tokens = cacheRead, cache_creation_input_tokens = cacheWrite, output_tokens = output },
            },
        });

    public static object ToolUse(string id, string name, object input) => new { type = "tool_use", id, name, input };

    public static string ToolResult(string cwd, DateTimeOffset at, string toolUseId, string content, bool error = false) =>
        Line(new { type = "user", timestamp = at.ToString("O"), cwd, message = new { role = "user", content = new[] { new { type = "tool_result", tool_use_id = toolUseId, content, is_error = error } } } });
}
