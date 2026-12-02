using System.Globalization;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application.Operations;

public sealed record MaintenanceReport(RetentionResult? Retention, string? Backup, int BackupsRemoved, int InterruptedAudits)
{
    public string Describe() =>
        $"retention: {(Retention is null ? "off" : $"{Plural.Count(Retention.Total, "old record")} removed")}; backup: {Backup ?? "not made"}"
        + (BackupsRemoved > 0 ? $" ({Plural.Count(BackupsRemoved, "old backup")} removed)" : "")
        + (InterruptedAudits > 0 ? $"; {Plural.Count(InterruptedAudits, "interrupted audit")} marked" : "");
}

public sealed class MaintenanceService(HubPaths paths, IHubStore store, HubSettings settings, IClock clock)
{
    public const string BackupPrefix = "hub-";

    public async Task<MaintenanceReport> RunAsync(CancellationToken ct)
    {
        var interrupted = await store.RecoverInterruptedAuditsAsync(clock.Now, ct).ConfigureAwait(false);
        RetentionResult? retention = null;
        if (settings.RetentionDays > 0)
        {
            retention = await store.PurgeAsync(clock.Now.AddDays(-settings.RetentionDays), ct).ConfigureAwait(false);
        }
        string? backup = null;
        var removed = 0;
        if (settings.BackupsToKeep > 0)
        {
            backup = await BackupAsync(null, ct).ConfigureAwait(false);
            removed = PruneBackups(settings.BackupsToKeep);
        }
        var report = new MaintenanceReport(retention, backup, removed, interrupted);
        await store.AddActivityAsync(new Activity(clock.Now, "maintenance", "maintenance: " + report.Describe()), ct).ConfigureAwait(false);
        return report;
    }

    public async Task<string> BackupAsync(string? destination, CancellationToken ct)
    {
        var path = destination ?? Path.Combine(paths.Backups, $"{BackupPrefix}{clock.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.db");
        await store.BackupAsync(path, ct).ConfigureAwait(false);
        return path;
    }

    public IReadOnlyList<FileInfo> ListBackups() =>
        Directory.Exists(paths.Backups)
            ? new DirectoryInfo(paths.Backups).GetFiles(BackupPrefix + "*.db").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList()
            : [];

    private int PruneBackups(int keep)
    {
        var removed = 0;
        foreach (var old in ListBackups().Skip(keep))
        {
            old.Delete();
            removed++;
        }
        return removed;
    }
}
