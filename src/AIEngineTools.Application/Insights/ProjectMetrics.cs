using System.Text.Json;

namespace AIEngineTools.Application.Insights;

public sealed record ProjectMetrics(
    bool Measured,
    int Events,
    int ToolCalls,
    int ToolFailures,
    int GuardBlocks,
    int GuardAuthorized,
    int Validations,
    int StopBlocks,
    int Compactions,
    int Sessions,
    IReadOnlyDictionary<string, int> Skills,
    IReadOnlyDictionary<string, int> Agents)
{
    public static readonly ProjectMetrics None = new(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>(), new Dictionary<string, int>());

    public int SkillUses(string name) => Lookup(Skills, name);

    public int AgentUses(string name) => Lookup(Agents, name);

    // The hook records the name as typed by Claude, with or without the "plugin:" prefix.
    private static int Lookup(IReadOnlyDictionary<string, int> counts, string name) =>
        counts.Where(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase) || kv.Key.EndsWith(":" + name, StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
}

public static class ProjectMetricsReader
{
    public static string FileFor(string projectDir) => Path.Combine(projectDir, ".claude", "session", "metrics.jsonl");

    public static ProjectMetrics Read(string projectDir)
    {
        var file = FileFor(projectDir);
        if (!File.Exists(file))
        {
            return ProjectMetrics.None;
        }
        var skills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var agents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int events = 0, tools = 0, failures = 0, blocks = 0, authorized = 0, validations = 0, stops = 0, compactions = 0, sessions = 0;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            JsonElement e;
            try
            {
                using var doc = JsonDocument.Parse(line);
                e = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            if (e.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            events++;
            switch (Str(e, "event"))
            {
                case "tool":
                    tools++;
                    if (Str(e, "ok") == "False")
                    {
                        failures++;
                    }
                    if (Str(e, "skill") is { Length: > 0 } skill)
                    {
                        skills[skill] = skills.GetValueOrDefault(skill) + 1;
                    }
                    if (Str(e, "agent") is { Length: > 0 } agent)
                    {
                        agents[agent] = agents.GetValueOrDefault(agent) + 1;
                    }
                    break;
                case "guard":
                    if (Str(e, "decision") == "blocked")
                    {
                        blocks++;
                    }
                    else if (Str(e, "decision") == "authorized")
                    {
                        authorized++;
                    }
                    break;
                case "validation":
                    validations++;
                    break;
                case "stop-check":
                    stops++;
                    break;
                case "compact":
                    compactions++;
                    break;
                case "session":
                    sessions++;
                    break;
            }
        }
        return new ProjectMetrics(true, events, tools, failures, blocks, authorized, validations, stops, compactions, sessions, skills, agents);
    }

    private static string Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.ToString() : "";
}
