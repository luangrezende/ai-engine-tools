using AIEngineTools.Application.Registry;
using AIEngineTools.Core.Pending;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Sync;

public sealed record SyncOutcome(string ProjectId, string Status, string? Version, IReadOnlyList<string> Changed, string? Reason);

public sealed record SyncStatusRow(string ProjectId, bool Enabled, string Channel, string? Installed, string? Target, bool InSync, int Drift, bool Missing,
    DateTimeOffset? LastSync, string Status)
{
    public string Summary => !Enabled ? "off" : Missing ? "MISSING" : InSync ? "ok" : "outdated";
}

public sealed class SyncEngine(HubPaths paths, ProjectRegistry registry, ReleaseService releases, IHubStore store, PendingService pending, IClock clock)
{
    private static readonly TimeSpan BusyWindow = TimeSpan.FromMinutes(10);

    // Another session writing in the project in the last minutes owns the moment; sync waits for a quieter one.
    public static string? BusyReason(string directory, string? ownSessionId)
    {
        if (File.Exists(Path.Combine(directory, ".git", "index.lock")))
        {
            return "git index.lock present (git operation in progress)";
        }
        var sessions = Path.Combine(directory, ".claude", "session");
        if (!Directory.Exists(sessions))
        {
            return null;
        }
        var own = ownSessionId is null ? null : $"state-{Hashing.Sha256(ownSessionId)[..12]}.json";
        foreach (var file in Directory.EnumerateFiles(sessions, "state-*.json"))
        {
            if (Path.GetFileName(file) != own && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < BusyWindow)
            {
                return "another Claude Code session active in the project in the last 10 min";
            }
        }
        return null;
    }

    public async Task<IReadOnlyList<SyncOutcome>> SyncAsync(string? projectId, string? path, bool dryRun, bool force, bool onlyAuto, string? session, CancellationToken ct)
    {
        var targets = registry.List().AsEnumerable();
        if (projectId is not null)
        {
            targets = targets.Where(p => p.Id == projectId);
        }
        if (path is not null)
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/');
            targets = targets.Where(p => p.Directory is not null && string.Equals(p.Directory.TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase));
        }
        if (onlyAuto)
        {
            targets = targets.Where(p => p.Entry.Sync.Auto);
        }
        var list = targets.ToList();
        if (projectId is not null && list.Count == 0)
        {
            throw new InvalidOperationException($"project not registered: {projectId}");
        }
        var results = new List<SyncOutcome>();
        foreach (var project in list)
        {
            ct.ThrowIfCancellationRequested();
            var main = await SyncOneAsync(project, dryRun, force, session, ct).ConfigureAwait(false);
            results.Add(main);
            if (main.Status is "updated" or "unchanged" or "dry-run")
            {
                results.AddRange(await SyncWorktreesAsync(project, dryRun, force, session, ct).ConfigureAwait(false));
            }
        }
        return results;
    }

    // Linked worktrees are recorded in <repo>/.git/worktrees/<name>/gitdir; reading them needs no git process.
    public static IReadOnlyList<string> Worktrees(string repository)
    {
        var admin = Path.Combine(repository, ".git", "worktrees");
        if (!Directory.Exists(admin))
        {
            return [];
        }
        var list = new List<string>();
        foreach (var dir in Directory.EnumerateDirectories(admin))
        {
            var pointer = Path.Combine(dir, "gitdir");
            if (!File.Exists(pointer))
            {
                continue;
            }
            var gitFile = File.ReadAllText(pointer).Trim();
            var root = Path.GetDirectoryName(Path.GetFullPath(gitFile, repository));
            if (root is not null && Directory.Exists(root))
            {
                list.Add(root);
            }
        }
        return list;
    }

    private async Task<IReadOnlyList<SyncOutcome>> SyncWorktreesAsync(RegisteredProject project, bool dryRun, bool force, string? session, CancellationToken ct)
    {
        var entry = project.Entry;
        var outcomes = new List<SyncOutcome>();
        foreach (var worktree in Worktrees(project.Directory!))
        {
            ct.ThrowIfCancellationRequested();
            var id = $"{entry.Id}@{Path.GetFileName(worktree)}";
            var busy = force ? null : BusyReason(worktree, session);
            if (busy is not null)
            {
                outcomes.Add(new SyncOutcome(id, "deferred", null, [], busy));
                continue;
            }
            try
            {
                var (root, version) = releases.SourceFor(entry.Sync.Channel);
                var result = ProjectInstaller.Apply(worktree, new ApplyOptions(root, version, entry.Sync.Channel,
                    entry.Profiles.Count > 0 ? entry.Profiles : null,
                    entry.Exclusions.Select(x => x.Resource).ToList(),
                    entry.Settings.PendingFile,
                    entry.Settings.Scope == "local",
                    dryRun,
                    IncludeMcp: entry.Settings.Mcp,
                ExtraDeny: entry.Settings.Permissions.Deny,
                ExtraAsk: entry.Settings.Permissions.Ask));
                if (!dryRun && result.Changed.Count > 0)
                {
                    await store.AddActivityAsync(new Activity(clock.Now, "sync", $"worktree {Path.GetFileName(worktree)} synced to {version}", entry.Id,
                        Detail: string.Join(", ", result.Changed)), ct).ConfigureAwait(false);
                }
                outcomes.Add(new SyncOutcome(id, dryRun ? "dry-run" : result.Changed.Count > 0 ? "updated" : "unchanged", version, result.Changed, string.Join("; ", result.Notes)));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                outcomes.Add(new SyncOutcome(id, "incompatible", null, [], e.Message));
            }
        }
        return outcomes;
    }

    private async Task<SyncOutcome> SyncOneAsync(RegisteredProject project, bool dryRun, bool force, string? session, CancellationToken ct)
    {
        var entry = project.Entry;
        if (!entry.Enabled || !entry.Sync.Enabled)
        {
            return new SyncOutcome(entry.Id, "skipped", null, [], "sync disabled in the registry");
        }
        if (!project.Exists)
        {
            await SaveStateAsync(entry.Id, s => s with { Status = "missing", LastError = project.ResolveError ?? "folder not found" }, ct).ConfigureAwait(false);
            return new SyncOutcome(entry.Id, "missing", null, [], project.ResolveError ?? "folder not found");
        }
        var busy = force ? null : BusyReason(project.Directory!, session);
        if (busy is not null)
        {
            await store.AddActivityAsync(new Activity(clock.Now, "sync", $"sync deferred: {busy}", entry.Id, "warning"), ct).ConfigureAwait(false);
            return new SyncOutcome(entry.Id, "deferred", null, [], busy);
        }
        string root, version;
        try
        {
            (root, version) = releases.SourceFor(entry.Sync.Channel);
        }
        catch (InvalidOperationException e)
        {
            return new SyncOutcome(entry.Id, "blocked", null, [], e.Message);
        }
        try
        {
            var result = ProjectInstaller.Apply(project.Directory!, new ApplyOptions(root, version, entry.Sync.Channel,
                entry.Profiles.Count > 0 ? entry.Profiles : null,
                entry.Exclusions.Select(x => x.Resource).ToList(),
                entry.Settings.PendingFile,
                entry.Settings.Scope == "local",
                dryRun,
                IncludeMcp: entry.Settings.Mcp,
                ExtraDeny: entry.Settings.Permissions.Deny,
                ExtraAsk: entry.Settings.Permissions.Ask));
            if (!dryRun)
            {
                await SaveStateAsync(entry.Id, s => s with
                {
                    Version = version,
                    Channel = entry.Sync.Channel,
                    Status = "synced",
                    LastSync = clock.Now,
                    LastError = null,
                    StackJson = ProjectRegistry.StackJson(result.Manifest.Stack ?? Core.Stack.StackInfo.Empty),
                }, ct).ConfigureAwait(false);
                if (result.Changed.Count > 0)
                {
                    await store.AddActivityAsync(new Activity(clock.Now, "sync", $"synced to {version} ({Plural.Count(result.Changed.Count, "file")})", entry.Id,
                        Detail: string.Join(", ", result.Changed)), ct).ConfigureAwait(false);
                }
            }
            return new SyncOutcome(entry.Id, dryRun ? "dry-run" : result.Changed.Count > 0 ? "updated" : "unchanged", version, result.Changed, string.Join("; ", result.Notes));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            if (!dryRun)
            {
                await SaveStateAsync(entry.Id, s => s with { Status = "incompatible", LastError = e.Message }, ct).ConfigureAwait(false);
                await store.AddActivityAsync(new Activity(clock.Now, "sync", $"sync failed; project stays on the previous version: {e.Message}", entry.Id, "error"), ct).ConfigureAwait(false);
                pending.Add(project, new PendingEntry($"AI Engine Tools sync failed ({entry.Sync.Channel} {version})", "P3", ProjectInstaller.ManifestPath,
                    e.Message, "framework", "project stays on the last applied version", null, "fix the incompatibility and run `aet sync --project " + entry.Id + "`", "aet sync"));
            }
            return new SyncOutcome(entry.Id, "incompatible", version, [], e.Message);
        }
    }

    private async Task SaveStateAsync(string id, Func<ProjectState, ProjectState> change, CancellationToken ct)
    {
        var current = await store.GetProjectStateAsync(id, ct).ConfigureAwait(false) ?? new ProjectState(id, null, null, "registered", null, null, null, null, null, null, null);
        await store.UpsertProjectStateAsync(change(current), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SyncStatusRow>> StatusAsync(CancellationToken ct)
    {
        var channels = releases.LoadChannels();
        var rows = new List<SyncStatusRow>();
        foreach (var project in registry.List())
        {
            var channel = project.Entry.Sync.Channel;
            var target = channel switch
            {
                "development" => paths.Version,
                "preview" => channels.Preview ?? channels.Stable,
                _ => channels.Stable,
            };
            var manifest = project.Exists ? ProjectInstaller.ReadManifest(project.Directory!) : null;
            var drift = project.Exists ? ProjectInstaller.Drift(project.Directory!).Count(d => d.State != "ok") : 0;
            var state = await store.GetProjectStateAsync(project.Id, ct).ConfigureAwait(false);
            var installed = manifest is null ? null : state?.Version ?? manifest.Version;
            rows.Add(new SyncStatusRow(project.Id, project.Entry.Enabled, channel, installed, target,
                manifest is not null && target is not null && installed == target && manifest.Channel == channel, drift, !project.Exists, state?.LastSync,
                state?.Status ?? (manifest is null ? "registered" : "synced")));
        }
        return rows;
    }
}
