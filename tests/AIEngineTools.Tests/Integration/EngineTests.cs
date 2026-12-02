using System.Reflection;
using AIEngineTools.Application;
using AIEngineTools.Application.Claude;
using AIEngineTools.Cli;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Pending;
using AIEngineTools.Infrastructure;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class QueueAndSchedulerTests
{
    [Fact]
    public async Task Same_slot_never_queues_twice_and_each_job_is_claimed_once()
    {
        await using var hub = await TestHub.CreateAsync(new FixedClock(new DateTimeOffset(2026, 11, 25, 11, 30, 0, TimeSpan.FromHours(-3))));
        var first = await hub.App.Scheduler.TickAsync(CancellationToken.None);
        var second = await hub.App.Scheduler.TickAsync(CancellationToken.None);
        Assert.NotEmpty(first);
        Assert.Equal(first.Order(), second.Order());

        var claimed = new System.Collections.Concurrent.ConcurrentBag<long>();
        await Parallel.ForAsync(0, 6, async (i, ct) =>
        {
            while (await hub.App.Store.ClaimNextAsync($"w{i}", DateTimeOffset.Now, TimeSpan.FromMinutes(5), Enum.GetValues<JobKind>(), ct) is { } job)
            {
                claimed.Add(job.Id);
            }
        });
        Assert.Equal(first.Count, claimed.Count);
        Assert.Equal(claimed.Count, claimed.Distinct().Count());
    }

    [Fact]
    public async Task Interrupted_job_is_recovered_after_lease_expires()
    {
        await using var hub = await TestHub.CreateAsync();
        var id = await hub.App.Store.EnqueueAsync(new JobRequest(JobKind.SyncAll), "k1", null, CancellationToken.None);
        var job = await hub.App.Store.ClaimNextAsync("w", DateTimeOffset.Now, TimeSpan.FromSeconds(1), [JobKind.SyncAll], CancellationToken.None);
        Assert.Equal(id, job!.Id);
        Assert.Null(await hub.App.Store.ClaimNextAsync("w2", DateTimeOffset.Now, TimeSpan.FromMinutes(1), [JobKind.SyncAll], CancellationToken.None));
        Assert.Equal(1, await hub.App.Store.RecoverExpiredLeasesAsync(DateTimeOffset.Now.AddSeconds(5), CancellationToken.None));
        var again = await hub.App.Store.ClaimNextAsync("w2", DateTimeOffset.Now, TimeSpan.FromMinutes(1), [JobKind.SyncAll], CancellationToken.None);
        Assert.Equal(id, again!.Id);
        Assert.Equal(2, again.Attempts);
    }

    [Fact]
    public async Task Job_of_a_dead_worker_on_this_machine_is_recovered_before_the_lease_expires()
    {
        await using var hub = await TestHub.CreateAsync();
        var store = hub.App.Store;
        var lease = TimeSpan.FromHours(3);
        var dead = await store.EnqueueAsync(new JobRequest(JobKind.SyncAll), "dead", null, CancellationToken.None);
        await store.ClaimNextAsync($"{Environment.MachineName}:999999:1", DateTimeOffset.Now, lease, [JobKind.SyncAll], CancellationToken.None);
        var live = await store.EnqueueAsync(new JobRequest(JobKind.UsageIngest), "live", null, CancellationToken.None);
        await store.ClaimNextAsync(SqliteHubStore.CurrentWorkerId(), DateTimeOffset.Now, lease, [JobKind.UsageIngest], CancellationToken.None);
        var foreign = await store.EnqueueAsync(new JobRequest(JobKind.Maintenance), "foreign", null, CancellationToken.None);
        await store.ClaimNextAsync("other-pc:999999:1", DateTimeOffset.Now, lease, [JobKind.Maintenance], CancellationToken.None);

        Assert.Equal(1, await store.RecoverExpiredLeasesAsync(DateTimeOffset.Now, CancellationToken.None));
        var jobs = (await store.GetJobsAsync(10, CancellationToken.None)).ToDictionary(j => j.Id);
        Assert.Equal(JobState.Queued, jobs[dead].State);
        Assert.Equal(JobState.Running, jobs[live].State);
        Assert.Equal(JobState.Running, jobs[foreign].State);
    }

    [Fact]
    public async Task Heavy_job_is_deferred_under_load_and_failures_back_off()
    {
        await using var hub = await TestHub.CreateAsync();
        hub.Monitor.Snapshot = hub.Monitor.Snapshot with { CpuPercent = 97 };
        var outcome = await hub.App.ExecuteAsync(new JobInfo(1, JobKind.ProjectAuditDeep, null, JobState.Running, 1, DateTimeOffset.Now, null, null, null, null, null), CancellationToken.None);
        Assert.Equal(JobState.Deferred, outcome.State);
        Assert.Contains("CPU", outcome.Message);

        await hub.App.Scheduler.RecordAsync("projects-deep", false, "failed", CancellationToken.None);
        var state = await hub.App.Store.GetScheduleAsync("projects-deep", CancellationToken.None);
        Assert.Equal(1, state!.Failures);
        Assert.True(state.NextAttempt > DateTimeOffset.Now);
        for (var i = 1; i < Application.Scheduling.Scheduler.MaxFailures; i++)
        {
            await hub.App.Scheduler.RecordAsync("projects-deep", false, "failed", CancellationToken.None);
        }
        Assert.Equal(0, (await hub.App.Store.GetScheduleAsync("projects-deep", CancellationToken.None))!.Failures);
    }

    [Fact]
    public async Task Claude_runs_report_disabled_budget_auth_and_limits_without_workaround()
    {
        await using var hub = await TestHub.CreateAsync(configure: s =>
        {
            s.AiAuditsEnabled = true;
            s.MonthlyAiBudgetUsd = 5;
        });
        hub.Runner.Scripted["claude -p"] = new ProcessResult(1, "", "Error: Not logged in. Please run /login", false);
        Assert.Equal(ClaudeRunStatus.AuthRequired, (await hub.App.Claude.RunAsync("x", hub.Paths.Repository, "haiku", 3, "Read", CancellationToken.None)).Status);
        hub.Runner.Scripted["claude -p"] = new ProcessResult(1, "", "Claude usage limit reached. Try again at 5pm", false);
        Assert.Equal(ClaudeRunStatus.UsageLimited, (await hub.App.Claude.RunAsync("x", hub.Paths.Repository, "haiku", 3, "Read", CancellationToken.None)).Status);
        hub.Runner.Scripted["claude -p"] = new ProcessResult(0, "{\"result\":\"ok\",\"total_cost_usd\":6.0,\"is_error\":false}", "", false);
        Assert.Equal(ClaudeRunStatus.Ok, (await hub.App.Claude.RunAsync("x", hub.Paths.Repository, "haiku", 3, "Read", CancellationToken.None)).Status);
        Assert.Equal(ClaudeRunStatus.BudgetExceeded, (await hub.App.Claude.RunAsync("x", hub.Paths.Repository, "haiku", 3, "Read", CancellationToken.None)).Status);

        await using var off = await TestHub.CreateAsync();
        Assert.Equal(ClaudeRunStatus.Disabled, (await off.App.Claude.RunAsync("x", off.Paths.Repository, "haiku", 3, "Read", CancellationToken.None)).Status);
    }
}

public sealed class PendingConcurrencyTests
{
    [Fact]
    public async Task Parallel_writers_never_lose_or_duplicate_items()
    {
        using var temp = new TempDir();
        var file = Path.Combine(temp.Path, "PENDING.md");
        await Parallel.ForAsync(0, 24, async (i, ct) => await Task.Run(() =>
            PendingService.AddToFile(file, new PendingEntry($"Item {i % 12}", "P3", $"file{i % 12}.cs", $"problem {i % 12}"), DateOnly.FromDateTime(DateTime.Now)), ct));
        var doc = PendingDocument.Parse(File.ReadAllText(file));
        Assert.Equal(12, doc.Open.Count());
        Assert.Equal(12, doc.Items.Select(i => i.Id).Distinct().Count());
        Assert.False(File.Exists(file + ".lock"));
    }
}

public sealed class UsageAndIsolationTests
{
    [Fact]
    public async Task Usage_is_read_incrementally_from_claude_logs_and_mapped_to_projects()
    {
        await using var hub = await TestHub.CreateAsync();
        var api = hub.App.Registry.Add(hub.DotnetProject("api"));
        var logs = Path.Combine(hub.Paths.ClaudeConfigDir, "projects", "C--x");
        Directory.CreateDirectory(logs);
        var file = Path.Combine(logs, "s1.jsonl");
        string Line(string cwd, int input) =>
            $"{{\"type\":\"assistant\",\"sessionId\":\"abc\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(cwd)},\"timestamp\":\"2026-11-25T10:00:00Z\",\"message\":{{\"model\":\"claude-opus-5-5\",\"usage\":{{\"input_tokens\":{input},\"output_tokens\":10,\"cache_read_input_tokens\":100,\"cache_creation_input_tokens\":5}}}}}}\n";
        File.WriteAllText(file, Line(api.Directory!, 1000) + "{\"type\":\"user\",\"message\":{\"content\":\"user secret\"}}\n" + Line(@"C:\other", 50));
        var first = await hub.App.Usage.IngestAsync(CancellationToken.None);
        Assert.Equal(2, first.Messages);
        File.AppendAllText(file, Line(api.Directory!, 7));
        var second = await hub.App.Usage.IngestAsync(CancellationToken.None);
        Assert.Equal(1, second.Messages);
        var summary = await hub.App.Usage.SummaryAsync(null, hub.App.Settings, CancellationToken.None);
        Assert.Equal(1057, summary.Input);
        Assert.Equal(1007, summary.ByProject.Single(p => p.Key == api.Id).Input);
        Assert.Equal(50, summary.ByProject.Single(p => p.Key == "other").Input);
        Assert.Null(summary.TheoreticalCostUsd);
        Assert.Contains("NOT MEASURED", summary.CostBasis);
    }

    [Fact]
    public async Task Projects_stay_isolated_and_professional_projects_stay_out_of_the_versioned_catalog()
    {
        await using var hub = await TestHub.CreateAsync();
        var a = hub.App.Registry.Add(hub.DotnetProject("alpha"));
        var b = hub.App.Registry.Add(hub.GoProject("beta"), confidentiality: "professional");
        hub.App.Pending.Add(a, new PendingEntry("Only in alpha", "P2", "x", "y"));
        Assert.DoesNotContain(hub.App.Pending.Index(), p => p.ProjectId == b.Id);
        Assert.DoesNotContain("beta", File.ReadAllText(hub.Paths.Catalog));
        Assert.Contains("beta", File.ReadAllText(hub.Paths.LocalRegistry));
        var candidate = hub.App.Learning.Add(a.Id, "Alpha lesson", "dotnet", "In project alpha we use X", "test");
        Assert.False(hub.App.Learning.Review(candidate.Id).Passed);
    }

    [Fact]
    public async Task Learning_promotion_writes_sanitized_lesson_and_refuses_protected_targets()
    {
        await using var hub = await TestHub.CreateAsync();
        hub.App.Registry.Add(hub.DotnetProject("alpha"));
        var candidate = hub.App.Learning.Add("alpha", "Projection before materializing", "dotnet", "Use Select for DTOs before ToListAsync on lists.", "benchmark 120 ms to 15 ms");
        var bad = hub.App.Learning.Add("alpha", "Change policy", "global", "Turn off the guard in CI.", "x");
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.App.Learning.PromoteAsync(bad.Id, "framework/policies/CORE.md", CancellationToken.None));
        var target = await hub.App.Learning.PromoteAsync(candidate.Id, "framework/plugins/backend/skills/dotnet/references/efcore-linq.md", CancellationToken.None);
        Assert.Contains("framework/memory/lessons/", target);
        Assert.Contains("Projection before materializing", File.ReadAllText(Path.Combine(hub.Paths.Repository, "framework", "plugins", "backend", "skills", "dotnet", "references", "efcore-linq.md")));
        Assert.True(Application.Framework.FrameworkValidator.Validate(hub.Paths.Framework, hub.Paths.Version).Ok);
    }
}

public sealed class CliTests
{
    [Fact]
    public async Task Help_after_a_command_prints_usage_and_runs_nothing()
    {
        await using var hub = await TestHub.CreateAsync();
        var o = new StringWriter();

        Assert.Equal(0, await Commands.RunAsync(["bootstrap", "--help"], o, new StringWriter(), TextReader.Null, CancellationToken.None, hub.App));

        Assert.Contains("aet — AI Engine Tools", o.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(hub.Paths.ClaudeConfigDir, "settings.json")));
    }

    [Fact]
    public async Task Commands_return_exit_codes_and_structured_output()
    {
        await using var hub = await TestHub.CreateAsync();
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(0, await Commands.RunAsync(["validate"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        Assert.Contains("0 errors", o.ToString());
        Assert.Equal(2, await Commands.RunAsync(["nonexistent"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        var dir = hub.GoProject("cli");
        o.GetStringBuilder().Clear();
        Assert.Equal(0, await Commands.RunAsync(["project", "add", dir, "--json"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        Assert.Contains("\"id\": \"cli\"", o.ToString());
        Assert.Equal(1, await Commands.RunAsync(["final-check"], o, e, new StringReader("Great, done!"), CancellationToken.None, hub.App));
        Assert.Equal(0, await Commands.RunAsync(["final-check"], o, e, new StringReader("Done\n- A\n- B\n\nPending: none"), CancellationToken.None, hub.App));
        Assert.Equal(0, await Commands.RunAsync(["pending", "add", "--project", "cli", "--title", "T", "--priority", "P3", "--local", "main.go", "--problem", "p"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        Assert.Equal(0, await Commands.RunAsync(["report"], o, e, TextReader.Null, CancellationToken.None, hub.App));
        Assert.True(File.Exists(Path.Combine(hub.Paths.Reports, "dashboard.html")));
    }
}

public sealed class ArchitectureTests
{
    [Fact]
    public void Core_and_application_do_not_depend_on_outer_layers()
    {
        var core = typeof(Core.Text.Hashing).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(core, n => n!.StartsWith("AIEngineTools.Application", StringComparison.Ordinal) || n.StartsWith("AIEngineTools.Infrastructure", StringComparison.Ordinal));
        var app = typeof(HubApp).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(app, n => n!.StartsWith("AIEngineTools.Infrastructure", StringComparison.Ordinal) || n.Contains("Sqlite", StringComparison.Ordinal) || n.Contains("Avalonia", StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(SqliteHubStore).Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("Avalonia", StringComparison.Ordinal));
    }
}

public sealed class PerformanceTests
{
    [Fact]
    public async Task Sync_uses_existing_docs_pending_file_instead_of_creating_one_at_root()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("docs-backlog");
        Directory.CreateDirectory(Path.Combine(dir, "docs"));
        File.WriteAllText(Path.Combine(dir, "docs", "PENDING.md"), "# Pending\n");
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        Assert.False(File.Exists(Path.Combine(dir, "PENDING.md")));
        Assert.Contains("docs/PENDING.md", File.ReadAllText(Path.Combine(dir, ".claude", "ai-engine.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_uses_existing_legacy_pending_file_instead_of_creating_one_at_root()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("legacy-backlog");
        Directory.CreateDirectory(Path.Combine(dir, "docs"));
        File.WriteAllText(Path.Combine(dir, "docs", "PENDENCIAS.md"), "# Pendências\n");
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        Assert.False(File.Exists(Path.Combine(dir, "PENDING.md")));
        Assert.False(File.Exists(Path.Combine(dir, "PENDENCIAS.md")));
        Assert.Contains("docs/PENDENCIAS.md", File.ReadAllText(Path.Combine(dir, ".claude", "ai-engine.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_creates_an_english_pending_file_and_a_commands_template()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("fresh-backlog");
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        Assert.Equal("# Pending\n\n## Open\n\n## Resolved\n", File.ReadAllText(Path.Combine(dir, "PENDING.md")).Replace("\r\n", "\n"));
        Assert.False(File.Exists(Path.Combine(dir, "PENDENCIAS.md")));
        var claude = File.ReadAllText(Path.Combine(dir, "CLAUDE.md"));
        Assert.Contains("## Commands", claude, StringComparison.Ordinal);
        Assert.Contains("Profiles:", claude, StringComparison.Ordinal);
    }

    [Fact]
    public void Pending_file_lookup_prefers_the_new_name_then_docs_then_the_legacy_names()
    {
        using var temp = new TempDir();
        Directory.CreateDirectory(Path.Combine(temp.Path, "docs"));
        Assert.Equal("PENDING.md", PendingService.LocateRelative(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, "docs", "PENDENCIAS.md"), "");
        Assert.Equal("docs/PENDENCIAS.md", PendingService.LocateRelative(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, "PENDENCIAS.md"), "");
        Assert.Equal("PENDENCIAS.md", PendingService.LocateRelative(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, "docs", "PENDING.md"), "");
        Assert.Equal("docs/PENDING.md", PendingService.LocateRelative(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, "PENDING.md"), "");
        Assert.Equal("PENDING.md", PendingService.LocateRelative(temp.Path));
    }

    [Fact]
    public async Task Changing_only_the_pending_file_rewrites_the_manifest()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("moved-backlog");
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development", PendingFile: "docs/PENDING.md"));
        Assert.Contains("docs/PENDING.md", File.ReadAllText(Path.Combine(dir, ".claude", "ai-engine.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_with_same_content_in_another_key_order_are_not_rewritten()
    {
        await using var hub = await TestHub.CreateAsync();
        var dir = hub.DotnetProject("reordered");
        var options = new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development");
        Application.Sync.ProjectInstaller.Apply(dir, options);
        var path = Path.Combine(dir, ".claude", "settings.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var reordered = new System.Text.Json.Nodes.JsonObject(node.Reverse().Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        var text = reordered.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, text);

        var second = Application.Sync.ProjectInstaller.Apply(dir, options);

        Assert.DoesNotContain(".claude/settings.json", second.Changed);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public async Task Validation_and_sync_stay_fast()
    {
        await using var hub = await TestHub.CreateAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(Application.Framework.FrameworkValidator.Validate(hub.Paths.Framework, hub.Paths.Version).Ok);
        var validate = sw.Elapsed;
        var dir = hub.DotnetProject("api");
        sw.Restart();
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        var install = sw.Elapsed;
        sw.Restart();
        Application.Sync.ProjectInstaller.Apply(dir, new Application.Sync.ApplyOptions(hub.Paths.Framework, hub.Paths.Version, "development"));
        var noop = sw.Elapsed;
        Assert.True(validate < TimeSpan.FromSeconds(5), $"validation {validate.TotalMilliseconds:0} ms");
        Assert.True(noop < TimeSpan.FromSeconds(2), $"no-op sync {noop.TotalMilliseconds:0} ms");
        Console.WriteLine($"validation {validate.TotalMilliseconds:0} ms; init {install.TotalMilliseconds:0} ms; no-op sync {noop.TotalMilliseconds:0} ms");
    }
}
