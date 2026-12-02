using AIEngineTools.Application;
using AIEngineTools.Application.Audit;
using AIEngineTools.Application.Operations;
using AIEngineTools.Application.Sync;
using AIEngineTools.Cli;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;
using AIEngineTools.Infrastructure;
using AIEngineTools.Tests.Support;
using Dapper;
using Microsoft.Data.Sqlite;

namespace AIEngineTools.Tests.Integration;

public sealed class OperationsTests
{
    private static Finding F(string rule, string local, string priority = "P2", AuditCategory category = AuditCategory.Quality) =>
        new(rule, category, priority, FindingClass.Backlog, "title " + rule, local, "evidence");

    private static async Task ExecAsync(TestHub hub, string sql, object? args = null)
    {
        await using var c = new SqliteConnection($"Data Source={hub.Paths.Database};Pooling=False");
        await c.OpenAsync();
        await c.ExecuteAsync(sql, args);
    }

    [Fact]
    public async Task Running_audit_of_a_live_process_is_kept_and_dead_or_unknown_owner_becomes_interrupted()
    {
        await using var hub = await TestHub.CreateAsync();
        var store = hub.App.Store;
        var live = await store.StartAuditAsync("p", "incremental", DateTimeOffset.Now, CancellationToken.None);
        var dead = await store.StartAuditAsync("p", "incremental", DateTimeOffset.Now, CancellationToken.None);
        var legacy = await store.StartAuditAsync("p", "incremental", DateTimeOffset.Now, CancellationToken.None);
        await ExecAsync(hub, "UPDATE audit_runs SET owner = '999999:1' WHERE id = @dead", new { dead });
        await ExecAsync(hub, "UPDATE audit_runs SET owner = NULL WHERE id = @legacy", new { legacy });

        Assert.Equal(2, await store.RecoverInterruptedAuditsAsync(DateTimeOffset.Now, CancellationToken.None));
        var runs = (await store.GetAuditRunsAsync("p", 10, CancellationToken.None)).ToDictionary(r => r.Id);
        Assert.Equal("running", runs[live].Status);
        Assert.Equal("interrupted", runs[dead].Status);
        Assert.Equal("interrupted", runs[legacy].Status);
        Assert.NotNull(runs[dead].FinishedAt);
        Assert.Equal(0, await store.RecoverInterruptedAuditsAsync(DateTimeOffset.Now, CancellationToken.None));
    }

    [Fact]
    public async Task Retention_removes_old_rows_but_keeps_latest_succeeded_run_and_health_of_each_project()
    {
        await using var hub = await TestHub.CreateAsync();
        var store = hub.App.Store;
        var old = DateTimeOffset.Now.AddDays(-200);
        await store.AddActivityAsync(new Activity(old, "x", "old"), CancellationToken.None);
        await store.AddActivityAsync(new Activity(DateTimeOffset.Now, "x", "new"), CancellationToken.None);
        var first = await store.StartAuditAsync("p", "incremental", old, CancellationToken.None);
        await store.FinishAuditAsync(first, "succeeded", [(F("a", "x.cs"), "backlog")], "s", CancellationToken.None);
        var second = await store.StartAuditAsync("p", "incremental", old.AddDays(1), CancellationToken.None);
        await store.FinishAuditAsync(second, "succeeded", [(F("b", "y.cs"), "backlog")], "s", CancellationToken.None);
        await store.AddHealthAsync("p", new HealthPoint(old, 80, 1, "{}"), CancellationToken.None);
        await store.AddUsageAsync([new UsageRow(old.ToString("yyyy-MM-dd"), "p", "m", "s", 1, 1, 0, 0, 1)], CancellationToken.None);

        var result = await store.PurgeAsync(DateTimeOffset.Now.AddDays(-90), CancellationToken.None);

        Assert.Equal(1, result.Activities);
        Assert.Equal(1, result.AuditRuns);
        Assert.Equal(1, result.Usage);
        Assert.Equal(0, result.Health);
        var runs = await store.GetAuditRunsAsync("p", 10, CancellationToken.None);
        Assert.Equal(second, Assert.Single(runs).Id);
        Assert.Single(await store.GetFindingsAsync(second, CancellationToken.None));
        Assert.Empty(await store.GetFindingsAsync(first, CancellationToken.None));
        Assert.Single(await store.GetHealthAsync("p", 10, CancellationToken.None));
        Assert.Contains(await store.GetActivitiesAsync(10, null, null, null, CancellationToken.None), a => a.Title == "new");
    }

    [Fact]
    public async Task Backup_is_a_valid_database_never_overwrites_and_maintenance_keeps_only_the_newest()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 26, 3, 30, 0, TimeSpan.FromHours(-3)));
        await using var hub = await TestHub.CreateAsync(clock, s => s.BackupsToKeep = 2);
        await hub.App.Store.AddActivityAsync(new Activity(clock.Now, "x", "marca"), CancellationToken.None);
        for (var i = 0; i < 3; i++)
        {
            clock.Now = clock.Now.AddDays(1);
            await hub.App.Maintenance.RunAsync(CancellationToken.None);
        }
        var backups = hub.App.Maintenance.ListBackups();
        Assert.Equal(2, backups.Count);
        Assert.Equal("ok", await SqliteHubStore.CheckIntegrityAsync(backups[0].FullName, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() => hub.App.Store.BackupAsync(backups[0].FullName, CancellationToken.None));
        var notDb = hub.Temp.File("x.db", "not sqlite");
        Assert.NotEqual("ok", await SqliteHubStore.CheckIntegrityAsync(notDb, CancellationToken.None).ContinueWith(t => t.IsFaulted ? "failed" : t.Result));
    }

    [Fact]
    public void Notices_are_grouped_per_category_deduplicated_by_key_and_silent_when_disabled()
    {
        var clock = new FixedClock(DateTimeOffset.Now);
        var sink = new RecordingNotifier();
        var queue = new NoticeQueue(sink, new HubSettings(), clock);
        queue.Add("worker", "Job failed", "a", "error", "k1");
        queue.Add("worker", "Job failed", "b", "error", "k2");
        queue.Add("security", "Critical vulnerability", "c", "error", "k3");
        var sent = queue.Flush();
        Assert.Equal(2, sent.Count);
        Assert.Contains(sink.Sent, n => n.Title == "Job failed (+1)" && n.Message.Contains('a') && n.Message.Contains('b'));

        queue.Add("worker", "Job failed", "a again", "error", "k1");
        Assert.Empty(queue.Flush());
        clock.Now += NoticeQueue.QuietWindow;
        queue.Add("worker", "Job failed", "a again", "error", "k1");
        Assert.Single(queue.Flush());

        var quiet = new RecordingNotifier();
        var off = new NoticeQueue(quiet, new HubSettings { Notifications = false }, clock);
        off.Add("x", "t", "m");
        Assert.Single(off.Flush());
        Assert.Empty(quiet.Sent);
    }

    [Fact]
    public async Task Comparison_lists_new_resolved_and_kept_findings_between_two_runs()
    {
        await using var hub = await TestHub.CreateAsync();
        var store = hub.App.Store;
        var a = await store.StartAuditAsync("p", "deep", DateTimeOffset.Now, CancellationToken.None);
        await store.FinishAuditAsync(a, "succeeded", [(F("r1", "a.cs"), "backlog"), (F("r2", "b.cs"), "backlog")], "s", CancellationToken.None);
        var b = await store.StartAuditAsync("p", "deep", DateTimeOffset.Now, CancellationToken.None);
        await store.FinishAuditAsync(b, "succeeded", [(F("r2", "b.cs") with { Evidence = "another line" }, "backlog"), (F("r3", "c.cs"), "backlog")], "s", CancellationToken.None);

        var cmp = await AuditComparison.CompareAsync(store, "p", null, null, CancellationToken.None);

        Assert.NotNull(cmp);
        Assert.Equal(a, cmp.Older.Id);
        Assert.Equal("r3", Assert.Single(cmp.Added).Rule);
        Assert.Equal("r1", Assert.Single(cmp.Resolved).Rule);
        Assert.Equal("r2", Assert.Single(cmp.Kept).Rule);
        Assert.Equal(JobKind.ProjectAuditDeep, AuditComparison.RetryKindOf(cmp.Newer));
        Assert.Null(await AuditComparison.CompareAsync(store, "another", null, null, CancellationToken.None));
    }

    [Fact]
    public async Task Old_settings_gain_new_schedules_and_paused_agenda_queues_nothing()
    {
        await using var hub = await TestHub.CreateAsync();
        File.WriteAllText(hub.Paths.Settings, "{\"schedules\":{\"sync-check\":\"hourly :05\"}}");
        var loaded = HubSettings.Load(hub.Paths);
        Assert.Equal("daily 03:30", loaded.Schedules["maintenance"]);
        Assert.Equal("hourly :05", loaded.Schedules["sync-check"]);

        var clock = new FixedClock(new DateTimeOffset(2026, 11, 25, 11, 30, 0, TimeSpan.FromHours(-3)));
        await using var paused = await TestHub.CreateAsync(clock, s => s.SchedulesPaused = true);
        Assert.Empty(await paused.App.Scheduler.TickAsync(CancellationToken.None));
    }

    [Fact]
    public void Health_weight_overrides_ignore_unknown_and_invalid_values()
    {
        var weights = HealthScore.WithOverrides(new Dictionary<string, double> { ["security"] = 40, ["Ai"] = 5, ["nonexistent"] = 99, ["Tests"] = -1, ["Quality"] = double.NaN });
        Assert.Equal(40, weights[AuditCategory.Security]);
        Assert.Equal(5, weights[AuditCategory.Ai]);
        Assert.Equal(HealthScore.DefaultWeights[AuditCategory.Tests], weights[AuditCategory.Tests]);
        Assert.Equal(HealthScore.DefaultWeights[AuditCategory.Quality], weights[AuditCategory.Quality]);
    }

    [Fact]
    public async Task Mcp_headers_print_the_stored_credential_and_a_missing_one_fails_without_leaking()
    {
        await using var hub = await TestHub.CreateAsync();
        hub.App.Secrets.Save("mcp:github", "test-value");
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(0, await Commands.RunAsync(["mcp", "headers", "github"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        Assert.Equal("{\"Authorization\":\"Bearer test-value\"}", o.ToString().Trim());

        var o2 = new StringWriter();
        var e2 = new StringWriter();
        Assert.Equal(1, await Commands.RunAsync(["mcp", "headers", "sentry"], o2, e2, TextReader.Null, CancellationToken.None, hub.App));
        Assert.Equal("", o2.ToString());
        Assert.Contains("missing", e2.ToString(), StringComparison.Ordinal);
        Assert.Equal("SENTRY_TOKEN", Commands.McpEnvName("sentry"));
        Assert.Equal("AWS_DOCS_TOKEN", Commands.McpEnvName("aws-docs"));
    }

    [Fact]
    public async Task Usage_lines_are_streamed_with_exact_byte_offsets_and_a_partial_tail_is_left_for_later()
    {
        var first = new string('a', 65535) + "éü";
        var text = first + "\r\n" + "{\"x\":1}\n" + "incomplete";
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        using var stream = new MemoryStream(bytes);
        var got = new List<(string Line, long End)>();
        await foreach (var item in Application.Usage.UsageService.CompleteLinesAsync(stream, 0, CancellationToken.None))
        {
            got.Add(item);
        }
        Assert.Equal(2, got.Count);
        Assert.Equal(first, got[0].Line);
        Assert.Equal("{\"x\":1}", got[1].Line);
        Assert.Equal(bytes.Length - System.Text.Encoding.UTF8.GetByteCount("incomplete"), got[1].End);

        stream.Seek(got[0].End, SeekOrigin.Begin);
        var resumed = new List<(string Line, long End)>();
        await foreach (var item in Application.Usage.UsageService.CompleteLinesAsync(stream, got[0].End, CancellationToken.None))
        {
            resumed.Add(item);
        }
        Assert.Equal(got[1], Assert.Single(resumed));
    }

    [Fact]
    public async Task Credentialed_mcp_is_written_only_on_opt_in_and_carries_no_secret()
    {
        await using var hub = await TestHub.CreateAsync();
        var plain = hub.DotnetProject("no-mcp");
        Application.Sync.ProjectInstaller.Apply(plain, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "stable"));
        Assert.False(File.Exists(Path.Combine(plain, ".mcp.json")) && File.ReadAllText(Path.Combine(plain, ".mcp.json")).Contains("github", StringComparison.Ordinal));

        var opted = hub.DotnetProject("com-mcp");
        Application.Sync.ProjectInstaller.Apply(opted, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "stable", IncludeMcp: ["github"]));
        var config = File.ReadAllText(Path.Combine(opted, ".mcp.json"));
        Assert.Contains("\"headersHelper\": \"aet mcp headers github\"", config, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer", config, StringComparison.Ordinal);
        Assert.DoesNotContain("sentry", config, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_reaches_linked_worktrees_and_defers_a_busy_one()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var repo = hub.DotnetProject("api");
        var linked = hub.Temp.Sub("worktrees", "api-feature");
        var busy = hub.Temp.Sub("worktrees", "api-busy");
        foreach (var (name, dir) in new[] { ("feature", linked), ("busy", busy) })
        {
            var admin = Directory.CreateDirectory(Path.Combine(repo, ".git", "worktrees", name)).FullName;
            File.WriteAllText(Path.Combine(admin, "gitdir"), Path.Combine(dir, ".git") + "\n");
            File.WriteAllText(Path.Combine(dir, ".git"), "gitdir: " + admin + "\n");
            File.Copy(Path.Combine(repo, "api.csproj"), Path.Combine(dir, "api.csproj"));
        }
        Directory.CreateDirectory(Path.Combine(busy, ".claude", "session"));
        File.WriteAllText(Path.Combine(busy, ".claude", "session", "state-other.json"), "{}");
        File.WriteAllText(Path.Combine(busy, ".claude", "ai-engine.json"), "{}");
        Directory.CreateDirectory(Path.Combine(repo, ".git", "worktrees", "removed"));
        File.WriteAllText(Path.Combine(repo, ".git", "worktrees", "removed", "gitdir"), Path.Combine(hub.Temp.Path, "does-not-exist", ".git"));
        var project = hub.App.Registry.Add(repo);

        var results = await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);

        Assert.Equal(2, SyncEngine.Worktrees(repo).Count);
        Assert.Contains(results, r => r.ProjectId == project.Id && r.Status == "updated");
        Assert.Contains(results, r => r.ProjectId == $"{project.Id}@api-feature" && r.Status == "updated");
        Assert.Contains(results, r => r.ProjectId == $"{project.Id}@api-busy" && r.Status == "deferred");
        Assert.True(File.Exists(Path.Combine(linked, ".claude", "rules", "ai-engine", "dotnet.md")));
        Assert.False(File.Exists(Path.Combine(busy, ".claude", "rules", "ai-engine", "dotnet.md")));
    }

    [Fact]
    public async Task Release_without_content_change_leaves_linked_worktree_files_untouched_and_version_comes_from_parent_state()
    {
        await using var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var repo = hub.DotnetProject("api");
        var linked = hub.Temp.Sub("worktrees", "api-feature");
        var admin = Directory.CreateDirectory(Path.Combine(repo, ".git", "worktrees", "feature")).FullName;
        File.WriteAllText(Path.Combine(admin, "gitdir"), Path.Combine(linked, ".git") + "\n");
        File.WriteAllText(Path.Combine(linked, ".git"), "gitdir: " + admin + "\n");
        File.Copy(Path.Combine(repo, "api.csproj"), Path.Combine(linked, "api.csproj"));
        var project = hub.App.Registry.Add(repo);
        await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        string Read(string rel) => File.ReadAllText(Path.Combine(linked, rel));
        var before = (Read("CLAUDE.md"), Read(".claude/ai-engine.json"));

        hub.SetVersion(TestHub.NextVersion);
        await hub.ReleaseAndPromoteAsync();
        var results = await hub.App.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);

        Assert.Contains(results, r => r.ProjectId == $"{project.Id}@api-feature" && r.Status == "unchanged");
        Assert.Equal(before, (Read("CLAUDE.md"), Read(".claude/ai-engine.json")));
        Assert.Equal(TestHub.NextVersion, (await hub.App.Sync.StatusAsync(CancellationToken.None)).Single().Installed);
    }

    [Fact]
    public async Task Project_permissions_are_merged_and_removed_without_touching_the_owners_rules()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("perm");
        Directory.CreateDirectory(Path.Combine(dir, ".claude"));
        File.WriteAllText(Path.Combine(dir, ".claude", "settings.json"), "{\"permissions\":{\"deny\":[\"Bash(rm -rf /:*)\"]}}");
        var options = new ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "stable", ExtraDeny: ["Bash(git push:*)"], ExtraAsk: ["Bash(npm publish:*)"]);
        ProjectInstaller.Apply(dir, options);
        var settings = File.ReadAllText(Path.Combine(dir, ".claude", "settings.json"));
        Assert.Contains("Bash(git push:*)", settings, StringComparison.Ordinal);
        Assert.Contains("Bash(npm publish:*)", settings, StringComparison.Ordinal);
        Assert.Contains("Bash(rm -rf /:*)", settings, StringComparison.Ordinal);

        ProjectInstaller.Apply(dir, options with { ExtraDeny = [], ExtraAsk = [] });
        settings = File.ReadAllText(Path.Combine(dir, ".claude", "settings.json"));
        Assert.DoesNotContain("Bash(git push:*)", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("Bash(npm publish:*)", settings, StringComparison.Ordinal);
        Assert.Contains("Bash(rm -rf /:*)", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Next_audit_follows_the_projects_policy_and_disappears_when_paused_or_disabled()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.FromHours(-3)));
        await using var hub = await TestHub.CreateAsync(clock);
        var views = await hub.App.Scheduler.ViewAsync(CancellationToken.None);
        var weekly = new Application.Registry.ProjectEntry { Id = "a" };
        var monthly = new Application.Registry.ProjectEntry { Id = "b", Audit = new() { Frequency = "monthly" } };
        Assert.Equal(views.Single(v => v.Name == "projects-incremental").Next, Application.Scheduling.Scheduler.NextAuditFor(weekly, views, false));
        Assert.Equal(views.Single(v => v.Name == "projects-deep").Next, Application.Scheduling.Scheduler.NextAuditFor(monthly, views, false));
        Assert.Null(Application.Scheduling.Scheduler.NextAuditFor(weekly, views, true));
        Assert.Null(Application.Scheduling.Scheduler.NextAuditFor(new Application.Registry.ProjectEntry { Id = "c", Audit = new() { Enabled = false } }, views, false));
    }

    private sealed class RecordingNotifier : INotifier
    {
        public List<(string Title, string Message, string Level)> Sent { get; } = [];

        public void Notify(string title, string message, string level = "info") => Sent.Add((title, message, level));
    }
}
