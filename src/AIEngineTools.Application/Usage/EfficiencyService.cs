using System.Globalization;
using System.Text.Json;
using AIEngineTools.Application.Registry;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Usage;

public sealed record ComponentSize(string Name, long CharsP50, long TokensEstimate, int Sessions = 0);

public sealed record McpServerCost(string Server, int Names, long CharsP50, long TokensEstimate, int Calls, int Sessions);

public sealed record NamedCount(string Name, int Count);

public sealed record HookTiming(string Event, string Hook, int Samples, long P50Ms, long P95Ms);

public sealed record EfficiencyFinding(string Priority, string Title, string Evidence, string Recommendation);

public sealed record EfficiencySnapshot(
    DateTimeOffset At,
    string Since,
    string Scope,
    string ClaudeVersions,
    int Sessions,
    int Subagents,
    int Requests,
    long Input,
    long CacheRead,
    long CacheWrite,
    long Output,
    long Thinking,
    double UsageLinesPerResponse,
    long? InitialPromptP50,
    long? InitialPromptP95,
    long? PromptPerRequestAvg,
    long? TokensPerSessionP50,
    int ToolCalls,
    int ToolErrors,
    long ToolResultBytes,
    long? ReadResultP95Bytes,
    int Compactions,
    IReadOnlyList<ComponentSize> StartContext,
    IReadOnlyList<McpServerCost> Mcp,
    int SkillsListed,
    IReadOnlyList<NamedCount> SkillsUsed,
    int AgentsListed,
    IReadOnlyList<NamedCount> AgentsUsed,
    IReadOnlyList<HookTiming> Hooks,
    IReadOnlyList<EfficiencyFinding> Findings,
    string Basis,
    IReadOnlyList<NamedCount>? ToolErrorCauses = null)
{
    public double? ToolErrorRate => ToolCalls == 0 ? null : (double)ToolErrors / ToolCalls;
}

public sealed record EfficiencyDelta(string Metric, double? Baseline, double? Current, string Unit, bool LowerIsBetter)
{
    public double? ChangePercent => Baseline is > 0 && Current is { } c ? (c - Baseline.Value) / Baseline.Value * 100 : null;
}

// Reads Claude Code session logs without writing to them. Only counts, sizes and tool/skill/agent/MCP names leave the
// files: no prompt, output or file content. Token figures come from the logged usage; component sizes are rendered
// characters, converted to tokens only as a labelled estimate.
public sealed class EfficiencyService(HubPaths paths, ProjectRegistry registry, IClock clock)
{
    private const double CharsPerToken = 3.6;

    public string Folder => Path.Combine(paths.Reports, "efficiency");

    public IReadOnlyList<string> DefaultScope() =>
        [.. registry.List().Where(p => p.Directory is not null).Select(p => p.Directory!).Append(paths.Repository).Distinct(StringComparer.OrdinalIgnoreCase)];

    public EfficiencySnapshot Analyze(DateTimeOffset since, IReadOnlyList<string>? scope, CancellationToken ct)
    {
        var dirs = (scope is { Count: > 0 } ? scope : DefaultScope()).Select(d => Path.GetFullPath(d).TrimEnd('\\', '/')).ToList();
        var root = Path.Combine(paths.ClaudeConfigDir, "projects");
        var logs = new List<SessionLog>();
        if (Directory.Exists(root))
        {
            var prefixes = dirs.Select(EncodedFolder).ToList();
            var folders = Directory.EnumerateDirectories(root).Where(f => prefixes.Any(p => Path.GetFileName(f).StartsWith(p, StringComparison.OrdinalIgnoreCase)));
            foreach (var file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*.jsonl", SearchOption.AllDirectories)))
            {
                ct.ThrowIfCancellationRequested();
                if (File.GetLastWriteTimeUtc(file) < since.UtcDateTime)
                {
                    continue;
                }
                var log = SessionLog.Read(file);
                if (log.Responses.Count == 0 || log.First is null || log.First < since || !InScope(log.Cwd, dirs))
                {
                    continue;
                }
                logs.Add(log);
            }
        }
        return Summarize(logs, since, dirs);
    }

    // Claude Code names each log folder after the working directory with every non-alphanumeric character as '-', so
    // folders of projects outside the scope are skipped without opening their logs.
    internal static string EncodedFolder(string dir) => new([.. dir.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

    private static bool InScope(string? cwd, List<string> dirs)
    {
        if (string.IsNullOrEmpty(cwd))
        {
            return false;
        }
        var c = cwd.TrimEnd('\\', '/');
        return dirs.Any(d => c.Equals(d, StringComparison.OrdinalIgnoreCase) || c.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || c.StartsWith(d + '/', StringComparison.OrdinalIgnoreCase));
    }

    private EfficiencySnapshot Summarize(List<SessionLog> logs, DateTimeOffset since, List<string> dirs)
    {
        var main = logs.Where(l => !l.IsSubagent).ToList();
        var all = logs.SelectMany(l => l.Responses.Values).ToList();
        long Sum(Func<Usage, long> f) => all.Sum(f);
        var requests = all.Count;
        var promptTotal = all.Sum(u => u.Prompt);
        var perSession = logs.GroupBy(l => l.SessionKey).Select(g => g.Sum(l => l.Responses.Values.Sum(u => u.Prompt + u.Output))).ToList();
        var toolCalls = logs.SelectMany(l => l.Tools).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.Sum(t => t.Value));
        var start = main.Where(l => l.Start.Count > 0).ToList();
        var components = start.SelectMany(l => l.Start.Keys).Distinct().Select(k =>
        {
            var present = start.Where(l => l.Start.ContainsKey(k)).ToList();
            var p50 = Quantile(present.Select(l => l.Start[k]).ToList(), 0.5) ?? 0;
            return new ComponentSize(k, p50, Estimate(p50), present.Count);
        }).Where(c => c.CharsP50 > 0).OrderByDescending(c => c.CharsP50).ToList();

        var servers = start.SelectMany(l => l.McpChars.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Select(server =>
        {
            var present = start.Where(l => l.McpChars.ContainsKey(server)).ToList();
            var p50 = Quantile(present.Select(l => l.McpChars[server]).ToList(), 0.5) ?? 0;
            var names = (int)(Quantile(present.Select(l => (long)l.McpNames.GetValueOrDefault(server)).ToList(), 0.5) ?? 0);
            var calls = toolCalls.Where(t => McpServerOf(t.Key) is { } s && Normalize(s) == Normalize(server)).Sum(t => t.Value);
            return new McpServerCost(server, names, p50, Estimate(p50), calls, present.Count);
        }).OrderByDescending(s => s.CharsP50).ToList();

        var skillsUsed = Count(logs.SelectMany(l => l.Skills));
        var agentsUsed = Count(logs.SelectMany(l => l.Agents));
        var hooks = logs.SelectMany(l => l.HookDurations).GroupBy(h => (h.Event, h.Hook)).Select(g =>
        {
            var values = g.Select(h => h.Ms).ToList();
            return new HookTiming(g.Key.Event, g.Key.Hook, values.Count, Quantile(values, 0.5) ?? 0, Quantile(values, 0.95) ?? 0);
        }).OrderByDescending(h => h.Samples).ToList();
        var usageLines = logs.Sum(l => l.UsageLines);
        var snapshot = new EfficiencySnapshot(
            clock.Now,
            since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            $"{Plural.Count(dirs.Count, "folder")}: {string.Join(", ", dirs.Select(Path.GetFileName))}",
            string.Join(", ", logs.Select(l => l.Version).Where(v => v is not null).Distinct().Order(StringComparer.Ordinal)),
            main.Count,
            logs.Count - main.Count,
            requests,
            Sum(u => u.Input), Sum(u => u.CacheRead), Sum(u => u.CacheWrite), Sum(u => u.Output), Sum(u => u.Thinking),
            requests == 0 ? 0 : Math.Round((double)usageLines / requests, 2),
            Quantile(main.Select(l => l.InitialPrompt).ToList(), 0.5),
            Quantile(main.Select(l => l.InitialPrompt).ToList(), 0.95),
            requests == 0 ? null : promptTotal / requests,
            Quantile(perSession, 0.5),
            logs.Sum(l => l.Tools.Values.Sum()),
            logs.Sum(l => l.ToolErrors),
            logs.Sum(l => l.ToolResultBytes),
            Quantile(logs.SelectMany(l => l.ReadBytes).ToList(), 0.95),
            logs.Sum(l => l.Compactions),
            components,
            servers,
            (int)(Quantile(start.Where(l => l.SkillsListed > 0).Select(l => (long)l.SkillsListed).ToList(), 0.5) ?? 0),
            skillsUsed,
            (int)(Quantile(start.Where(l => l.AgentsListed > 0).Select(l => (long)l.AgentsListed).ToList(), 0.5) ?? 0),
            agentsUsed,
            hooks,
            [],
            "tokens: usage recorded in the logs, once per response (message.id); initial context = prompt of the 1st request, includes the 1st user message; "
            + $"components: rendered characters, tokens ≈ characters/{CharsPerToken.ToString(CultureInfo.InvariantCulture)} (estimate); "
            + "the system prompt and tool schemas are not in the log; tokens per accepted task: NOT MEASURED (the log does not mark acceptance)",
            Count(logs.SelectMany(l => l.ErrorCauses)));
        return snapshot with { Findings = Diagnose(snapshot) };
    }

    public static IReadOnlyList<EfficiencyFinding> Diagnose(EfficiencySnapshot s)
    {
        var list = new List<EfficiencyFinding>();
        foreach (var m in s.Mcp.Where(m => m.TokensEstimate >= 300))
        {
            if (m.Calls == 0)
            {
                list.Add(new EfficiencyFinding("P2", $"MCP {m.Server} in context, unused",
                    $"{m.Names} tools + instructions ≈ {m.TokensEstimate} tok (estimated) in each of {m.Sessions} sessions; 0 calls in the period",
                    "Turn it off in the project (/mcp or deniedMcpServers; claude.ai connectors: disableClaudeAiConnectors) and enable it per profile when needed."));
            }
            else if (m.Calls * 20 < m.Sessions)
            {
                list.Add(new EfficiencyFinding("P3", $"MCP {m.Server} barely used",
                    $"≈ {m.TokensEstimate} tok per session (estimated) in {m.Sessions} sessions; {Plural.Count(m.Calls, "call")}", "Consider enabling it only in the projects that use it."));
            }
        }
        var skills = s.StartContext.FirstOrDefault(c => c.Name == "skills listing");
        if (skills is { TokensEstimate: >= 2000 } && s.SkillsListed > 0 && s.SkillsUsed.Count * 4 < s.SkillsListed)
        {
            list.Add(new EfficiencyFinding("P2", "Large, rarely used skills listing",
                $"{s.SkillsListed} skills listed ≈ {skills.TokensEstimate} tok per session (estimated); {s.SkillsUsed.Count} distinct used in the period",
                "skillOverrides \"user-invocable-only\" or disable-model-invocation for the rare ones; skills per profile instead of global."));
        }
        var agents = s.StartContext.FirstOrDefault(c => c.Name == "agents listing");
        var specialists = s.AgentsUsed.Count(a => a.Name is not ("general-purpose" or "fork" or "Explore" or "Plan" or "web-fetch" or "claude-code-guide"));
        if (agents is { TokensEstimate: >= 2000 } && s.AgentsListed > 0 && specialists * 4 < s.AgentsListed)
        {
            list.Add(new EfficiencyFinding("P3", "Large, rarely used agents listing",
                $"{s.AgentsListed} agents ≈ {agents.TokensEstimate} tok per session (estimated); {specialists} distinct specialists called",
                "Shorter descriptions and agents per profile; the documentation offers no way to hide an agent from the listing."));
        }
        if (s.StartContext.FirstOrDefault(c => c.Name == "hooks SessionStart") is { TokensEstimate: >= 1000 } hooks)
        {
            list.Add(new EfficiencyFinding("P3", "Start hooks inject large text", $"≈ {hooks.TokensEstimate} tok per session (estimated)", "Shorten the injected text or move it to an on-demand skill."));
        }
        if (s.ToolErrorRate is > 0.05 and var rate)
        {
            var causes = s.ToolErrorCauses is { Count: > 0 } top ? "; " + string.Join(", ", top.Take(3).Select(c => $"{c.Name} {c.Count}")) : "";
            list.Add(new EfficiencyFinding("P3", "High tool error rate", $"{s.ToolErrors}/{s.ToolCalls} ({rate:P1}){causes}", "Fix the most frequent cause: repeated hook blocks, edits without reading, or a failing command."));
        }
        foreach (var h in s.Hooks.Where(h => h.Samples >= 10 && h.P95Ms > 500))
        {
            list.Add(new EfficiencyFinding("P3", $"Slow hook: {h.Event} {h.Hook}", $"p50 {h.P50Ms} ms, p95 {h.P95Ms} ms (n={h.Samples})", "Measure the hook on its own; move work that does not need to run on every call."));
        }
        return list;
    }

    public static IReadOnlyList<EfficiencyDelta> Compare(EfficiencySnapshot baseline, EfficiencySnapshot current)
    {
        var list = new List<EfficiencyDelta>
        {
            new("contexto inicial p50", baseline.InitialPromptP50, current.InitialPromptP50, "tok", true),
            new("contexto inicial p95", baseline.InitialPromptP95, current.InitialPromptP95, "tok", true),
            new("average prompt per request", baseline.PromptPerRequestAvg, current.PromptPerRequestAvg, "tok", true),
            new("tokens per session p50", baseline.TokensPerSessionP50, current.TokensPerSessionP50, "tok", true),
            new("tool error", baseline.ToolErrorRate * 100, current.ToolErrorRate * 100, "%", true),
        };
        foreach (var name in baseline.StartContext.Select(c => c.Name).Union(current.StartContext.Select(c => c.Name)))
        {
            list.Add(new EfficiencyDelta($"start: {name} (estimated)", baseline.StartContext.FirstOrDefault(c => c.Name == name)?.TokensEstimate ?? 0,
                current.StartContext.FirstOrDefault(c => c.Name == name)?.TokensEstimate ?? 0, "tok", true));
        }
        return list;
    }

    // Needs enough sessions on both sides; a week with two sessions says nothing about the configuration.
    public static double? InitialContextGrowth(EfficiencySnapshot? previous, EfficiencySnapshot current) =>
        previous is { Sessions: >= 5, InitialPromptP50: > 0 } && current is { Sessions: >= 5, InitialPromptP50: { } now }
            ? (now - previous.InitialPromptP50.Value) * 100.0 / previous.InitialPromptP50.Value
            : null;

    public string Save(EfficiencySnapshot snapshot)
    {
        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, snapshot.At.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(snapshot, Json.Options));
        return file;
    }

    public IReadOnlyList<EfficiencySnapshot> List() =>
        !Directory.Exists(Folder) ? [] : [.. Directory.EnumerateFiles(Folder, "*.json").Order(StringComparer.Ordinal).Select(f => Json.Read<EfficiencySnapshot>(f)).OfType<EfficiencySnapshot>()];

    private static long Estimate(long chars) => (long)Math.Round(chars / CharsPerToken);

    private static string Normalize(string name) => new([.. name.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    private static string? McpServerOf(string tool) => tool.StartsWith("mcp__", StringComparison.Ordinal) && tool.Split("__") is { Length: >= 3 } parts ? parts[1] : null;

    private static List<NamedCount> Count(IEnumerable<string> names) =>
        [.. names.GroupBy(n => n, StringComparer.Ordinal).Select(g => new NamedCount(g.Key, g.Count())).OrderByDescending(n => n.Count).ThenBy(n => n.Name, StringComparer.Ordinal)];

    // Only the category leaves the log; the error text itself is never stored.
    internal static string ErrorCause(string text)
    {
        var head = text.Length > 400 ? text[..400] : text;
        bool Has(string value) => head.Contains(value, StringComparison.OrdinalIgnoreCase);
        return true switch
        {
            _ when Has("hook error") || Has("Trava de") || Has("critical operation blocked") || Has("guard (ai-engine-tools)") => "hook block",
            _ when Has("Permission for this action was denied") || Has("doesn't want to proceed") => "permission denied",
            _ when Has("has not been read yet") || Has("String to replace not found") || Has("No changes to make") => "invalid edit",
            _ when Has("does not exist") => "missing file or folder",
            _ when head.StartsWith("<tool_use_error>Blocked:", StringComparison.Ordinal) => "Claude Code block",
            _ when head.StartsWith("Exit code", StringComparison.Ordinal) => "command failed",
            _ when Has("timed out") || Has("timeout") => "timed out",
            _ => "other",
        };
    }

    internal static long? Quantile(IReadOnlyList<long> values, double p)
    {
        if (values.Count == 0)
        {
            return null;
        }
        var sorted = values.Order().ToList();
        return sorted[(int)Math.Floor(p * (sorted.Count - 1) + 0.5)];
    }

    internal sealed record Usage(long Input, long CacheRead, long CacheWrite, long Output, long Thinking)
    {
        public long Prompt => Input + CacheRead + CacheWrite;
    }

    internal sealed record HookSample(string Event, string Hook, long Ms);

    internal sealed class SessionLog
    {
        public string SessionKey { get; private set; } = "";
        public bool IsSubagent { get; private set; }
        public DateTimeOffset? First { get; private set; }
        public string? Cwd { get; private set; }
        public string? Version { get; private set; }
        public Dictionary<string, Usage> Responses { get; } = new(StringComparer.Ordinal);
        public int UsageLines { get; private set; }
        public long InitialPrompt { get; private set; }
        public Dictionary<string, int> Tools { get; } = new(StringComparer.Ordinal);
        public List<string> Skills { get; } = [];
        public List<string> Agents { get; } = [];
        public int ToolErrors { get; private set; }
        public List<string> ErrorCauses { get; } = [];
        public long ToolResultBytes { get; private set; }
        public List<long> ReadBytes { get; } = [];
        public int Compactions { get; private set; }
        public Dictionary<string, long> Start { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> McpChars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> McpNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int SkillsListed { get; private set; }
        public int AgentsListed { get; private set; }
        public List<HookSample> HookDurations { get; } = [];

        public static SessionLog Read(string file)
        {
            var subagent = file.Contains($"{Path.DirectorySeparatorChar}subagents{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
            var log = new SessionLog
            {
                IsSubagent = subagent,
                SessionKey = subagent ? Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))!) : Path.GetFileNameWithoutExtension(file),
            };
            var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var started = false;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0)
                {
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    log.Consume(doc.RootElement, toolNames, ref started);
                }
                catch (JsonException)
                {
                }
            }
            return log;
        }

        private void Consume(JsonElement r, Dictionary<string, string> toolNames, ref bool started)
        {
            var type = Str(r, "type");
            if (First is null && Str(r, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            {
                First = at;
            }
            Cwd ??= Str(r, "cwd");
            Version ??= Str(r, "version");
            switch (type)
            {
                case "assistant" when r.TryGetProperty("message", out var m) && m.TryGetProperty("usage", out var u):
                {
                    if (Str(m, "model") == "<synthetic>")
                    {
                        return;
                    }
                    UsageLines++;
                    var id = Str(m, "id") ?? Str(r, "uuid") ?? UsageLines.ToString(CultureInfo.InvariantCulture);
                    var thinking = u.TryGetProperty("output_tokens_details", out var d) ? Num(d, "thinking_tokens") : 0;
                    var usage = new Usage(Num(u, "input_tokens"), Num(u, "cache_read_input_tokens"), Num(u, "cache_creation_input_tokens"), Num(u, "output_tokens"), thinking);
                    if (!started)
                    {
                        started = true;
                        InitialPrompt = usage.Prompt;
                    }
                    Responses[id] = usage;
                    if (m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in content.EnumerateArray().Where(c => Str(c, "type") == "tool_use"))
                        {
                            var toolId = Str(c, "id") ?? "";
                            var name = Str(c, "name") ?? "?";
                            if (!toolNames.TryAdd(toolId, name))
                            {
                                continue;
                            }
                            Tools[name] = Tools.GetValueOrDefault(name) + 1;
                            var input = c.TryGetProperty("input", out var i) ? i : default;
                            if (name == "Skill" && input.ValueKind == JsonValueKind.Object)
                            {
                                Skills.Add(Str(input, "skill") ?? "?");
                            }
                            else if (name is "Agent" or "Task" && input.ValueKind == JsonValueKind.Object)
                            {
                                Agents.Add(Str(input, "subagent_type") ?? "general-purpose");
                            }
                        }
                    }
                    return;
                }
                case "user" when r.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array:
                {
                    foreach (var c in content.EnumerateArray().Where(c => Str(c, "type") == "tool_result"))
                    {
                        var body = c.TryGetProperty("content", out var b) ? b : default;
                        var bytes = body.ValueKind == JsonValueKind.String ? System.Text.Encoding.UTF8.GetByteCount(body.GetString()!) : body.ValueKind == JsonValueKind.Undefined ? 0 : body.GetRawText().Length;
                        ToolResultBytes += bytes;
                        if (c.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                        {
                            ToolErrors++;
                            var tool = toolNames.GetValueOrDefault(Str(c, "tool_use_id") ?? "") ?? "?";
                            var text = body.ValueKind == JsonValueKind.String ? body.GetString()! : body.ValueKind == JsonValueKind.Undefined ? "" : body.GetRawText();
                            ErrorCauses.Add($"{(tool.StartsWith("mcp__", StringComparison.Ordinal) ? "MCP" : tool)} · {ErrorCause(text)}");
                        }
                        var image = body.ValueKind == JsonValueKind.Array && body.EnumerateArray().Any(x => Str(x, "type") == "image");
                        if (!image && toolNames.GetValueOrDefault(Str(c, "tool_use_id") ?? "") == "Read")
                        {
                            ReadBytes.Add(bytes);
                        }
                    }
                    return;
                }
                case "system" when Str(r, "subtype") == "compact_boundary":
                    Compactions++;
                    return;
                case "attachment" when r.TryGetProperty("attachment", out var a):
                    Attachment(a, started);
                    return;
            }
        }

        private void Attachment(JsonElement a, bool started)
        {
            var type = Str(a, "type");
            if (type == "hook_success" && a.TryGetProperty("durationMs", out var ms) && ms.ValueKind == JsonValueKind.Number)
            {
                HookDurations.Add(new HookSample(Str(a, "hookEvent") ?? "?", HookLabel(Str(a, "command") ?? Str(a, "hookName") ?? "?"), ms.GetInt64()));
            }
            if (started)
            {
                return;
            }
            switch (type)
            {
                case "skill_listing":
                    Add("skills listing", Len(a, "content"));
                    SkillsListed = Math.Max(SkillsListed, a.TryGetProperty("skillCount", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0);
                    break;
                case "agent_listing_delta":
                    Add("agents listing", Len(a, "addedLines"));
                    AgentsListed += a.TryGetProperty("addedTypes", out var t) && t.ValueKind == JsonValueKind.Array ? t.GetArrayLength() : 0;
                    break;
                case "deferred_tools_delta":
                {
                    var lines = a.TryGetProperty("addedLines", out var l) && l.ValueKind == JsonValueKind.Array ? l : a.TryGetProperty("addedNames", out var n2) ? n2 : default;
                    if (lines.ValueKind != JsonValueKind.Array)
                    {
                        break;
                    }
                    foreach (var item in lines.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText()))
                    {
                        if (McpServerOf(item) is { } server)
                        {
                            McpChars[server] = McpChars.GetValueOrDefault(server) + item.Length + 1;
                            McpNames[server] = McpNames.GetValueOrDefault(server) + 1;
                            Add("MCP tool names", item.Length + 1);
                        }
                        else
                        {
                            Add("deferred built-in tool names", item.Length + 1);
                        }
                    }
                    break;
                }
                case "mcp_instructions_delta" when a.TryGetProperty("addedNames", out var names) && names.ValueKind == JsonValueKind.Array:
                {
                    var blocks = a.TryGetProperty("addedBlocks", out var b) && b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().ToList() : [];
                    var i = 0;
                    foreach (var name in names.EnumerateArray())
                    {
                        var chars = i < blocks.Count ? Length(blocks[i]) : 0;
                        i++;
                        var server = McpChars.Keys.FirstOrDefault(k => Normalize(k) == Normalize(name.GetString() ?? "")) ?? name.GetString() ?? "?";
                        McpChars[server] = McpChars.GetValueOrDefault(server) + chars;
                        Add("MCP instructions", chars);
                    }
                    break;
                }
                case "hook_additional_context":
                    Add($"hooks {Str(a, "hookEvent") ?? "?"}", Len(a, "content"));
                    break;
                case "nested_memory":
                    Add("nested memory", Len(a, "content"));
                    break;
            }
        }

        private void Add(string name, long chars) => Start[name] = Start.GetValueOrDefault(name) + chars;

        private static string HookLabel(string command)
        {
            var match = System.Text.RegularExpressions.Regex.Matches(command, @"[\w.-]+\.(?:mjs|cjs|js|ps1|cmd|sh|py|exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Count > 0 ? string.Join("+", match.Select(x => x.Value).Where(v => !v.Equals("node.exe", StringComparison.OrdinalIgnoreCase))) is { Length: > 0 } label ? label : "node" : command.Length > 30 ? command[..30] : command;
        }

        private static long Len(JsonElement e, string property) => e.TryGetProperty(property, out var v) ? Length(v) : 0;

        private static long Length(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!.Length,
            JsonValueKind.Array => v.EnumerateArray().Sum(x => Length(x) + 1),
            JsonValueKind.Object => v.EnumerateObject().Sum(p => Length(p.Value)),
            JsonValueKind.Undefined or JsonValueKind.Null => 0,
            _ => v.GetRawText().Length,
        };

        private static string? Str(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static long Num(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
    }
}
