using System.Text.Json.Nodes;
using AIEngineTools.Application;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Insights;
using AIEngineTools.Application.Sync;
using AIEngineTools.Core.Audit;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class ResourceAnalysisTests
{
    private static RuleInfo Rule(TempDir temp, string name, string[] paths, string body) =>
        new(name, paths, temp.File($"{name}.md", $"---\npaths:\n{string.Join('\n', paths.Select(p => $"  - \"{p}\""))}\n---\n{body}\n"), 10);

    [Fact]
    public void Rules_with_same_extension_overlap_and_opposite_instructions_are_flagged()
    {
        using var temp = new TempDir();
        var a = Rule(temp, "a", ["**/*.ts"], "- Nunca use `any`.");
        var b = Rule(temp, "b", ["src/**/*.ts"], "- Always use `any` in tests.");
        var c = Rule(temp, "c", ["**/*.go"], "- Use `context`.");
        var found = RuleConflicts.Find([a, b, c]);
        var only = Assert.Single(found);
        Assert.Equal(RuleConflicts.LikelyContradiction, only.Kind);
        Assert.Contains("`any`", only.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlap_without_contradiction_is_only_a_possible_conflict()
    {
        using var temp = new TempDir();
        var found = RuleConflicts.Find([Rule(temp, "a", ["**/*.cs"], "- Prefer `record`."), Rule(temp, "b", ["**/*.cs"], "- Validate at the boundary.")]);
        Assert.Equal("possible conflict", Assert.Single(found).Kind);
        Assert.Empty(RuleConflicts.Find([Rule(temp, "x", ["**/*.cs"], "- a"), Rule(temp, "y", ["**/*.py"], "- b")]));
    }

    [Fact]
    public void Similar_agent_descriptions_are_paired_above_the_threshold()
    {
        AgentInfo Agent(string name, string description) => new("p", name, description, "sonnet", "Read", "x", 1, true);
        var pairs = AgentRedundancy.Find([
            Agent("a", "Reviews slow SQL queries, indexes and execution plans in PostgreSQL"),
            Agent("b", "Reviews slow SQL queries, indexes and the execution plan in local PostgreSQL"),
            Agent("c", "Audits WCAG accessibility with keyboard and screen reader"),
        ], 0.4);
        var pair = Assert.Single(pairs);
        Assert.Equal(("a", "b"), (pair.A, pair.B));
    }

    [Fact]
    public void Real_catalog_agents_are_analyzed_without_error()
    {
        var catalog = new FrameworkCatalog(Path.Combine(TestHub.RealRepository, "framework"));
        Assert.All(AgentRedundancy.Find(catalog.Agents()), p => Assert.InRange(p.Score, 0.3, 1));
        Assert.All(RuleConflicts.Find(catalog.Rules()), c => Assert.NotEqual(c.A, c.B));
    }

    [Fact]
    public void Text_diff_shows_only_changes_with_context()
    {
        var diff = TextDiff.Lines("a\nb\nc\nd\ne\nf\ng\nh", "a\nb\nc\nd\nE\nf\ng\nh", 1);
        Assert.Contains("- e", diff);
        Assert.Contains("+ E", diff);
        Assert.DoesNotContain("  a", diff);
        Assert.Empty(TextDiff.Lines("x", "x"));
    }

    [Fact]
    public void History_lists_releases_where_the_resource_changed_newest_first()
    {
        ReleaseManifest Release(string version, params (string File, string Hash)[] files) =>
            new() { Version = version, CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), Files = files.ToDictionary(f => f.File, f => f.Hash) };
        var releases = new[]
        {
            Release("0.1.0", ("rules/x.md", "1"), ("rules/y.md", "1")),
            Release("0.2.0", ("rules/x.md", "1"), ("rules/y.md", "2")),
            Release("0.3.0", ("rules/x.md", "3")),
        };
        var x = ResourceHistory.For(releases, "rules/x.md", false);
        Assert.Equal(["0.3.0", "0.1.0"], x.Select(c => c.Version));
        Assert.Equal(["removed", "changed", "introduced"], ResourceHistory.For(releases, "rules/y.md", false).Select(c => c.Change));
        Assert.Empty(ResourceHistory.For(releases, "rules/does-not-exist.md", false));
    }
}

public sealed class ProjectMetricsTests
{
    [Fact]
    public void Counts_skill_and_agent_use_and_ignores_broken_lines()
    {
        using var temp = new TempDir();
        temp.File(".claude/session/metrics.jsonl", string.Join('\n',
            """{"event":"session"}""",
            """{"event":"tool","tool":"Skill","ok":true,"skill":"engineering-core:learn"}""",
            """{"event":"tool","tool":"Skill","ok":true,"skill":"learn"}""",
            """{"event":"tool","tool":"Agent","ok":false,"agent":"architect"}""",
            "{broken",
            """{"event":"guard","decision":"blocked"}"""));
        var m = ProjectMetricsReader.Read(temp.Path);
        Assert.True(m.Measured);
        Assert.Equal(2, m.SkillUses("learn"));
        Assert.Equal(1, m.AgentUses("architect"));
        Assert.Equal(0, m.AgentUses("another"));
        Assert.Equal((3, 1, 1, 1), (m.ToolCalls, m.ToolFailures, m.GuardBlocks, m.Sessions));
        Assert.False(ProjectMetricsReader.Read(Path.Combine(temp.Path, "vazio")).Measured);
    }
}

public sealed class ProjectHookEditorTests
{
    [Fact]
    public void Validation_rejects_unknown_event_bad_matcher_secret_and_missing_timeout()
    {
        Assert.NotEmpty(ProjectHookEditor.Validate(new ProjectHook("Invented", null, "node x.mjs", 10)));
        Assert.Contains(ProjectHookEditor.Validate(new ProjectHook("PreToolUse", "Bash(", "node x.mjs", 10)), e => e.Contains("matcher", StringComparison.Ordinal));
        Assert.Contains(ProjectHookEditor.Validate(new ProjectHook("Stop", "Bash", "node x.mjs", 10)), e => e.Contains("does not accept a matcher", StringComparison.Ordinal));
        Assert.Contains(ProjectHookEditor.Validate(new ProjectHook("Stop", null, "node x.mjs", null)), e => e.Contains("timeout", StringComparison.Ordinal));
        Assert.Contains(ProjectHookEditor.Validate(new ProjectHook("Stop", null, "curl -H 'x: ghp_" + new string('a', 36) + "'", 10)), e => e.Contains("secret", StringComparison.Ordinal));
        Assert.Empty(ProjectHookEditor.Validate(new ProjectHook("PostToolUse", "Edit|Write", "node x.mjs", 10)));
    }

    [Fact]
    public void Save_backs_up_preserves_other_settings_and_remove_restores_the_file_shape()
    {
        using var temp = new TempDir();
        var settings = temp.File(".claude/settings.json", """{"enabledPlugins":{"a@b":true},"hooks":{"Stop":[{"hooks":[{"type":"command","command":"echo existing","timeout":5}]}]}}""");
        var hook = new ProjectHook("PostToolUse", "Edit|Write", "node .claude/hooks/x.mjs", 10);

        var saved = ProjectHookEditor.Save(temp.Path, hook);
        Assert.True(saved.Ok, string.Join(";", saved.Errors));
        Assert.NotNull(saved.BackupId);
        Assert.True(Directory.Exists(Path.Combine(temp.Path, ".claude", ".ai-engine", "backups", saved.BackupId!)));
        var node = JsonNode.Parse(File.ReadAllText(settings))!;
        Assert.True(node["enabledPlugins"]!["a@b"]!.GetValue<bool>());
        Assert.Equal(2, ProjectHookEditor.List(temp.Path).Count);

        var edited = hook with { Command = "node .claude/hooks/y.mjs", Timeout = 20 };
        Assert.True(ProjectHookEditor.Save(temp.Path, edited, hook).Ok);
        var listed = ProjectHookEditor.List(temp.Path);
        Assert.Contains(listed, h => h.Command.EndsWith("y.mjs", StringComparison.Ordinal) && h.Timeout == 20);
        Assert.DoesNotContain(listed, h => h.Command.EndsWith("x.mjs", StringComparison.Ordinal));

        Assert.True(ProjectHookEditor.Remove(temp.Path, edited).Ok);
        Assert.Equal(["echo existing"], ProjectHookEditor.List(temp.Path).Select(h => h.Command));
    }

    [Fact]
    public void Invalid_settings_json_is_never_overwritten_and_invalid_hook_writes_nothing()
    {
        using var temp = new TempDir();
        var settings = temp.File(".claude/settings.json", "{ broken");
        var result = ProjectHookEditor.Save(temp.Path, new ProjectHook("Stop", null, "echo ok", 5));
        Assert.False(result.Ok);
        Assert.Equal("{ broken", File.ReadAllText(settings));
        var invalid = ProjectHookEditor.Save(temp.Path, new ProjectHook("Nothing", null, "echo ok", 5));
        Assert.False(invalid.Ok);
        Assert.Equal("{ broken", File.ReadAllText(settings));
    }
}

public sealed class ResourceToggleTests
{
    [Fact]
    public async Task Disabling_a_skill_and_an_agent_per_project_writes_deny_rules_and_reenabling_removes_them()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        var skill = hub.App.Catalog.Skills().First(s => ProjectInstaller.ReadManifest(project.Directory!)!.Plugins.Contains(s.Plugin));
        var agent = hub.App.Catalog.Agents().First(a => ProjectInstaller.ReadManifest(project.Directory!)!.Plugins.Contains(a.Plugin));
        var settings = Path.Combine(project.Directory!, ".claude", "settings.json");
        JsonObject? Deny() => (Json.ReadNode(settings)?["permissions"]?["deny"] is { } d) ? new JsonObject { ["deny"] = d.DeepClone() } : null;
        var baselineDeny = Deny()?["deny"]!.AsArray().Count ?? 0;

        Assert.True(ResourceStatusService.ToggleExclusion(hub.App.Registry, project.Id, ResourceKind.Skill, skill.Name));
        Assert.True(ResourceStatusService.ToggleExclusion(hub.App.Registry, project.Id, ResourceKind.Agent, agent.Name));
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);

        var deny = Json.ReadNode(settings)!["permissions"]!["deny"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains($"Skill(skill:{skill.Plugin}:{skill.Name})", deny);
        Assert.Contains($"Agent({agent.Plugin}:{agent.Name})", deny);
        Assert.Equal(2, ProjectInstaller.ReadManifest(project.Directory!)!.Denied!.Count);
        var entry = hub.App.Registry.Get(project.Id).Entry;
        var status = ResourceStatusService.Evaluate(ResourceKind.Skill, skill.Name, skill.Plugin, project.Directory, entry, ProjectMetrics.None);
        Assert.True(status.Installed);
        Assert.True(status.Excluded);
        Assert.False(status.Enabled);
        Assert.Equal("not measured", status.Loaded);

        Assert.False(ResourceStatusService.ToggleExclusion(hub.App.Registry, project.Id, ResourceKind.Skill, skill.Name));
        Assert.False(ResourceStatusService.ToggleExclusion(hub.App.Registry, project.Id, ResourceKind.Agent, agent.Name));
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);

        Assert.Equal(baselineDeny, Json.ReadNode(settings)!["permissions"]?["deny"]?.AsArray().Count ?? 0);
        Assert.Null(ProjectInstaller.ReadManifest(project.Directory!)!.Denied);
        var again = ResourceStatusService.Evaluate(ResourceKind.Skill, skill.Name, skill.Plugin, project.Directory, hub.App.Registry.Get(project.Id).Entry, ProjectMetrics.None);
        Assert.True(again.Enabled);
    }

    [Fact]
    public async Task Disabling_a_rule_removes_the_synced_file_and_status_tracks_installed_and_loaded()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        var file = Path.Combine(project.Directory!, ".claude", "rules", "ai-engine", "dotnet.md");
        Assert.True(File.Exists(file));
        var before = ResourceStatusService.Evaluate(ResourceKind.Rule, "dotnet", "rules", project.Directory, hub.App.Registry.Get(project.Id).Entry, ProjectMetrics.None);
        Assert.True(before.Enabled);
        Assert.Equal("not measured", before.Loaded);

        ResourceStatusService.ToggleExclusion(hub.App.Registry, project.Id, ResourceKind.Rule, "dotnet");
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);

        Assert.False(File.Exists(file));
        var after = ResourceStatusService.Evaluate(ResourceKind.Rule, "dotnet", "rules", project.Directory, hub.App.Registry.Get(project.Id).Entry, ProjectMetrics.None);
        Assert.False(after.Installed);
        Assert.True(after.Excluded);
    }

    [Fact]
    public async Task Loaded_uses_measured_counts_and_distinguishes_zero_from_not_measured()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        var skill = hub.App.Catalog.Skills().First();
        var metrics = new ProjectMetrics(true, 1, 1, 0, 0, 0, 0, 0, 0, 1, new Dictionary<string, int> { [skill.Plugin + ":" + skill.Name] = 3 }, new Dictionary<string, int>());
        var used = ResourceStatusService.Evaluate(ResourceKind.Skill, skill.Name, skill.Plugin, project.Directory, project.Entry, metrics);
        Assert.Contains("3 measured trigger", used.Loaded, StringComparison.Ordinal);
        var other = hub.App.Catalog.Skills().Skip(1).First();
        Assert.Equal("no triggers in the metrics", ResourceStatusService.Evaluate(ResourceKind.Skill, other.Name, other.Plugin, project.Directory, project.Entry, metrics).Loaded);
    }

    [Fact]
    public async Task Rule_version_compare_reads_the_installed_release_and_project_insights_collect_memory_and_dependencies()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var project = hub.App.Registry.Add(hub.DotnetProject("api"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        var installed = (await hub.App.Store.GetProjectStateAsync(project.Id, CancellationToken.None))!.Version;
        var (old, source) = RuleVersions.InstalledText(hub.App.Releases, project.Directory!, "dotnet", installed);
        Assert.NotNull(old);
        Assert.StartsWith("release ", source, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(project.Directory!, "CLAUDE.local.md"), "# local\n");
        var encoded = System.Text.RegularExpressions.Regex.Replace(Path.GetFullPath(project.Directory!), "[^A-Za-z0-9]", "-");
        var memoryDir = Path.Combine(hub.Paths.ClaudeConfigDir, "projects", encoded, "memory");
        Directory.CreateDirectory(memoryDir);
        File.WriteAllText(Path.Combine(memoryDir, "nota.md"), "# nota\n");
        var memory = ProjectInsights.Memory(hub.Paths, project.Directory!);
        Assert.Contains(memory, m => m.Scope == "auto memory" && m.Name == "nota.md");
        Assert.Contains(memory, m => m.Scope == "local instructions");
        Assert.Contains(memory, m => m.Scope == "project instructions");

        Assert.Empty(await ProjectInsights.DependenciesAsync(hub.App.Store, project.Id, CancellationToken.None));
        var run = await hub.App.Store.StartAuditAsync(project.Id, "incremental", DateTimeOffset.Now, CancellationToken.None);
        await hub.App.Store.FinishAuditAsync(run, "succeeded", [(new Finding("dep-vuln", AuditCategory.Dependencies, "P2", FindingClass.Backlog, "Vulnerable package", "api.csproj", "CVE-0000"), "open")], "1 finding", CancellationToken.None);
        var deps = await ProjectInsights.DependenciesAsync(hub.App.Store, project.Id, CancellationToken.None);
        Assert.Equal("Vulnerable package", Assert.Single(deps).Title);
        Assert.NotEmpty(ProjectInsights.InstalledSkills(hub.App.Catalog, project.Directory!));
    }
}
