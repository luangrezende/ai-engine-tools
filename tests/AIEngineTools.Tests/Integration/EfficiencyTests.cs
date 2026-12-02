using AIEngineTools.Application;
using AIEngineTools.Application.Usage;
using AIEngineTools.Tests.Support;
using static AIEngineTools.Tests.Support.TranscriptFixture;

namespace AIEngineTools.Tests.Integration;

public sealed class EfficiencyTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.Now.AddHours(-2);

    private static string Cwd(TestHub hub) => Path.Combine(hub.Paths.HomeDir, "project");

    [Fact]
    public async Task Usage_ingest_counts_a_response_once_even_with_interleaved_and_late_duplicate_lines()
    {
        await using var hub = await TestHub.CreateAsync();
        var cwd = Cwd(hub);
        var file = Session(hub.Paths.ClaudeConfigDir, cwd, "s1", At,
            Assistant(cwd, At, "m1", 10, 100, 1000, 7, ToolUse("t1", "Read", new { file_path = "a" })),
            ToolResult(cwd, At, "t1", "content"),
            Assistant(cwd, At, "m1", 10, 100, 1000, 7));
        await hub.App.Usage.IngestAsync(CancellationToken.None);
        File.AppendAllLines(file, [Assistant(cwd, At, "m1", 10, 100, 1000, 7), Assistant(cwd, At, "m2", 5, 50, 0, 3)]);
        await hub.App.Usage.IngestAsync(CancellationToken.None);

        var s = await hub.App.Usage.SummaryAsync(null, hub.App.Settings, CancellationToken.None);
        Assert.Equal(2, s.Messages);
        Assert.Equal(15, s.Input);
        Assert.Equal(150, s.CacheRead);
        Assert.Equal(10, s.Output);
    }

    [Fact]
    public async Task Usage_ingest_rebuilds_rows_stored_before_response_dedupe()
    {
        await using var hub = await TestHub.CreateAsync();
        var cwd = Cwd(hub);
        await hub.App.Store.AddUsageAsync([new UsageRow("2026-01-01", "other", "claude-opus-5-5", "old", 999, 999, 999, 999, 9)], CancellationToken.None);
        Session(hub.Paths.ClaudeConfigDir, cwd, "s1", At, Assistant(cwd, At, "m1", 4, 0, 0, 2), Assistant(cwd, At, "m1", 4, 0, 0, 2));

        await hub.App.Usage.IngestAsync(CancellationToken.None);

        var s = await hub.App.Usage.SummaryAsync(null, hub.App.Settings, CancellationToken.None);
        Assert.Equal(1, s.Messages);
        Assert.Equal(4, s.Input);
    }

    private static void SeedSession(TestHub hub, string cwd, string session)
    {
        var mcp = Enumerable.Range(0, 60).Select(i => $"mcp__elevenlabs__ferramenta_de_audio_numero_{i}").Append("mcp__playwright__browser_click").ToArray();
        Session(hub.Paths.ClaudeConfigDir, cwd, session, At,
            SkillListing(cwd, At, 40, 9000),
            AgentListing(cwd, At, "general-purpose", "architect", "code-reviewer"),
            DeferredTools(cwd, At, mcp),
            McpInstructions(cwd, At, "elevenlabs", 3000),
            Hook(cwd, At, "SessionStart", "node \"C:/x/hooks/events.mjs\" session-start", 120),
            Assistant(cwd, At, "m1", 2, 30000, 50000, 100, ToolUse("t1", "mcp__playwright__browser_click", new { element = "x" })),
            ToolResult(cwd, At, "t1", "clicked"),
            Assistant(cwd, At, "m1", 2, 30000, 50000, 100),
            Assistant(cwd, At, "m2", 3, 80100, 0, 50, ToolUse("t2", "Skill", new { skill = "safe-build-run" })),
            ToolResult(cwd, At, "t2", "failed", error: true));
        Subagent(hub.Paths.ClaudeConfigDir, cwd, session, "a1", At, Assistant(cwd, At, "sub1", 1, 20000, 5000, 10));
    }

    [Fact]
    public async Task Efficiency_measures_initial_context_and_flags_unused_mcp_server()
    {
        await using var hub = await TestHub.CreateAsync();
        var cwd = Cwd(hub);
        SeedSession(hub, cwd, "s1");

        var s = hub.App.Efficiency.Analyze(At.AddMinutes(-1), [cwd], CancellationToken.None);

        Assert.Equal(1, s.Sessions);
        Assert.Equal(1, s.Subagents);
        Assert.Equal(3, s.Requests);
        Assert.Equal(80002, s.InitialPromptP50);
        Assert.Equal(1.33, s.UsageLinesPerResponse);
        Assert.Equal(1, s.ToolErrors);
        Assert.Equal(9000, s.StartContext.Single(c => c.Name == "skills listing").CharsP50);
        Assert.Equal(40, s.SkillsListed);
        Assert.Equal(3, s.AgentsListed);
        Assert.Equal(0, s.Mcp.Single(m => m.Server == "elevenlabs").Calls);
        Assert.Equal(1, s.Mcp.Single(m => m.Server == "playwright").Calls);
        Assert.Contains(s.Findings, f => f.Title == "MCP elevenlabs in context, unused");
        Assert.DoesNotContain(s.Findings, f => f.Title.Contains("playwright", StringComparison.Ordinal));
        Assert.Contains(s.Hooks, h => h.Hook == "events.mjs" && h.P50Ms == 120);
        Assert.Equal([new NamedCount("Skill · other", 1)], s.ToolErrorCauses);
    }

    [Theory]
    [InlineData("PreToolUse:Bash hook error: guard (ai-engine-tools): critical operation blocked", "hook block")]
    [InlineData("Permission for this action was denied by the Claude Code auto mode classifier", "permission denied")]
    [InlineData("<tool_use_error>File has not been read yet. Read it first", "invalid edit")]
    [InlineData("File does not exist. Note: your current working directory is x", "missing file or folder")]
    [InlineData("<tool_use_error>Blocked: Start-Sleep 30 followed by", "Claude Code block")]
    [InlineData("Exit code 1 error CS0103", "command failed")]
    [InlineData("something unexpected", "other")]
    public void Tool_error_text_maps_to_a_cause_without_keeping_the_text(string text, string cause) =>
        Assert.Equal(cause, EfficiencyService.ErrorCause(text));

    [Fact]
    public async Task Efficiency_ignores_sessions_outside_the_scope()
    {
        await using var hub = await TestHub.CreateAsync();
        SeedSession(hub, Path.Combine(hub.Paths.HomeDir, "client-project"), "s1");

        var s = hub.App.Efficiency.Analyze(At.AddMinutes(-1), [Cwd(hub)], CancellationToken.None);

        Assert.Equal(0, s.Sessions);
        Assert.Null(s.InitialPromptP50);
    }

    [Fact]
    public async Task Efficiency_snapshots_round_trip_and_compare_against_the_first()
    {
        await using var hub = await TestHub.CreateAsync();
        var cwd = Cwd(hub);
        SeedSession(hub, cwd, "s1");
        var first = hub.App.Efficiency.Analyze(At.AddMinutes(-1), [cwd], CancellationToken.None);
        hub.App.Efficiency.Save(first);
        hub.App.Efficiency.Save(first with { At = first.At.AddMinutes(1), InitialPromptP50 = 60000 });

        var list = hub.App.Efficiency.List();
        var delta = EfficiencyService.Compare(list[0], list[^1]).Single(d => d.Metric == "contexto inicial p50");

        Assert.Equal(2, list.Count);
        Assert.Equal(-25.0, delta.ChangePercent!.Value, 1);
    }

    [Fact]
    public void Initial_context_growth_needs_enough_sessions_on_both_sides()
    {
        var empty = new EfficiencySnapshot(DateTimeOffset.Now, "", "", "", 3, 0, 0, 0, 0, 0, 0, 0, 1, 1000, 1000, null, null, 0, 0, 0, null, 0, [], [], 0, [], 0, [], [], [], "");

        Assert.Null(EfficiencyService.InitialContextGrowth(empty, empty with { InitialPromptP50 = 2000 }));
        Assert.Equal(100, EfficiencyService.InitialContextGrowth(empty with { Sessions = 5 }, empty with { Sessions = 5, InitialPromptP50 = 2000 }));
    }
}
