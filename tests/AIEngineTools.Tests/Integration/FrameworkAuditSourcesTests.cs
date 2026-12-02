using AIEngineTools.Application;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class FrameworkAuditSourcesTests
{
    private const string Pinned = "1111111111111111111111111111111111111111";
    private const string Moved = "2222222222222222222222222222222222222222";

    private static void WriteLock(TestHub hub, string reviewAfter = "2099-01-01", string decision = "ideas")
    {
        foreach (var existing in Directory.EnumerateFiles(Path.Combine(hub.Paths.Framework, "plugins"), "sources.lock.json", SearchOption.AllDirectories))
        {
            File.Delete(existing);
        }
        var dir = Path.Combine(hub.Paths.Framework, "plugins", "sample-plugin");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "sources.lock.json"),
            $$"""{"sources":[{"id":"demo","url":"https://github.com/example/demo","commit":"{{Pinned}}","decision":"{{decision}}","reviewAfter":"{{reviewAfter}}"}]}""");
    }

    [Fact]
    public async Task Upstream_head_moved_becomes_review_warning_without_touching_files()
    {
        await using var hub = await TestHub.CreateAsync();
        WriteLock(hub);
        hub.Runner.Scripted["git ls-remote https://github.com/example/demo"] = new ProcessResult(0, $"{Moved}\tHEAD\n", "", false);
        var (findings, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.Contains(findings, f => f.StartsWith("warning: external source sample-plugin/demo changed upstream", StringComparison.Ordinal) && f.Contains("222222222222", StringComparison.Ordinal));
        Assert.Contains("external sources: 1 (1 changed)", summary);
        Assert.DoesNotContain(hub.Runner.Calls, c => c.StartsWith("git clone", StringComparison.Ordinal) || c.StartsWith("git fetch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unchanged_head_adds_no_finding()
    {
        await using var hub = await TestHub.CreateAsync();
        WriteLock(hub);
        hub.Runner.Scripted["git ls-remote https://github.com/example/demo"] = new ProcessResult(0, $"{Pinned}\tHEAD\n", "", false);
        var (findings, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.DoesNotContain(findings, f => f.Contains("fonte externa", StringComparison.Ordinal));
        Assert.Contains("external sources: 1 (0 changed)", summary);
    }

    [Fact]
    public async Task Overdue_review_is_reported_and_rejected_source_is_never_contacted()
    {
        await using var hub = await TestHub.CreateAsync();
        WriteLock(hub, reviewAfter: "2000-01-01", decision: "reject");
        var (findings, _) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.Contains(findings, f => f.StartsWith("info: external source sample-plugin/demo: review overdue", StringComparison.Ordinal));
        Assert.DoesNotContain(hub.Runner.Calls, c => c.StartsWith("git ls-remote", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unreachable_remote_is_not_run_and_keeps_the_audit()
    {
        await using var hub = await TestHub.CreateAsync();
        WriteLock(hub);
        var (_, summary) = await hub.App.FrameworkAudit.RunAsync(CancellationToken.None);
        Assert.Contains("external sources: 1 (0 changed, 1 NOT RUN: unreachable)", summary);
        Assert.Contains("framework:", summary);
    }
}
