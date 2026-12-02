using System.Globalization;
using AIEngineTools.Application.Registry;

namespace AIEngineTools.Application.Audit;

public sealed record FixOutcome(bool Applied, string Summary, string? Worktree, string? Branch, IReadOnlyList<string> Log);

// Fixes run in a separate worktree from HEAD, so uncommitted work in the owner's tree is never touched.
// Nothing is merged: the branch waits for review; with "worktree-commit" it is committed only after tests pass.
public sealed class AutoFixer(HubPaths paths, IProcessRunner runner, IHubStore store, IClock clock)
{
    public async Task<FixOutcome> RunAsync(RegisteredProject project, string title, IReadOnlyList<string> commands, CancellationToken ct)
    {
        var dir = project.Directory!;
        var policy = project.Entry.Audit.AutoFix;
        var log = new List<string>();
        if (policy == "off")
        {
            return new FixOutcome(false, "auto-fix policy is off", null, null, log);
        }
        var test = project.Entry.Settings.Commands.Test;
        if (string.IsNullOrWhiteSpace(test))
        {
            return new FixOutcome(false, "no test command in the registry: fix not applied", null, null, log);
        }
        var inside = await Git(dir, ct, "rev-parse", "--is-inside-work-tree").ConfigureAwait(false);
        if (!inside.Ok)
        {
            return new FixOutcome(false, "project is not a git repository", null, null, log);
        }
        var stamp = clock.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var branch = $"aet/maintenance-{stamp}";
        var worktree = Path.Combine(paths.Worktrees, $"{project.Id}-{stamp}");
        Directory.CreateDirectory(paths.Worktrees);
        var add = await Git(dir, ct, "worktree", "add", "-b", branch, worktree, "HEAD").ConfigureAwait(false);
        log.Add($"git worktree add: {add.ExitCode}");
        if (!add.Ok)
        {
            return new FixOutcome(false, "failed to create worktree: " + add.StdErr.Trim(), null, null, log);
        }
        var success = false;
        try
        {
            foreach (var command in commands)
            {
                var run = await Shell(command, worktree, ct).ConfigureAwait(false);
                log.Add($"{command}: exit {run.ExitCode}");
                if (!run.Ok)
                {
                    return new FixOutcome(false, $"fix command failed ({run.ExitCode})", worktree, branch, log);
                }
            }
            var tests = await Shell(test, worktree, ct).ConfigureAwait(false);
            log.Add($"{test}: exit {tests.ExitCode}");
            if (!tests.Ok)
            {
                return new FixOutcome(false, "tests failed after the fix; discarded", worktree, branch, log);
            }
            var status = await Git(worktree, ct, "status", "--porcelain").ConfigureAwait(false);
            if (status.StdOut.Trim().Length == 0)
            {
                return new FixOutcome(false, "fix changed no files", worktree, branch, log);
            }
            if (policy == "worktree-commit")
            {
                await Git(worktree, ct, "add", "-A").ConfigureAwait(false);
                var commit = await Git(worktree, ct, "-c", "user.name=AI Engine Tools", "-c", "user.email=aet@localhost", "commit", "-m", $"chore(maintenance): {title}").ConfigureAwait(false);
                log.Add($"git commit: {commit.ExitCode}");
                if (!commit.Ok)
                {
                    return new FixOutcome(false, "commit failed: " + commit.StdErr.Trim(), worktree, branch, log);
                }
            }
            success = true;
            await store.AddActivityAsync(new Activity(clock.Now, "autofix", $"fix applied on {branch} (tests pass, not merged): {title}", project.Id), ct).ConfigureAwait(false);
            return new FixOutcome(true, $"applied on {branch}; tests pass; awaiting review (not merged)", worktree, branch, log);
        }
        finally
        {
            if (!success)
            {
                await Git(dir, CancellationToken.None, "worktree", "remove", "--force", worktree).ConfigureAwait(false);
                await Git(dir, CancellationToken.None, "branch", "-D", branch).ConfigureAwait(false);
            }
        }
    }

    private Task<ProcessResult> Git(string dir, CancellationToken ct, params string[] args) =>
        runner.RunAsync("git", ["-C", dir, .. args], dir, TimeSpan.FromMinutes(2), ct);

    private Task<ProcessResult> Shell(string command, string dir, CancellationToken ct) =>
        OperatingSystem.IsWindows()
            ? runner.RunAsync("cmd.exe", ["/d", "/s", "/c", command], dir, TimeSpan.FromMinutes(20), ct)
            : runner.RunAsync("/bin/sh", ["-c", command], dir, TimeSpan.FromMinutes(20), ct);
}
