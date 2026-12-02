using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;

namespace AIEngineTools.Application;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Ok => ExitCode == 0 && !TimedOut;
}

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> args, string workingDirectory, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null);
}

public sealed record Activity(DateTimeOffset At, string Kind, string Title, string? ProjectId = null, string Level = "info", string? Detail = null);

public sealed record ProjectState(string Id, string? Version, string? Channel, string Status, DateTimeOffset? LastSync, DateTimeOffset? LastAudit,
    int? Health, double? HealthCoverage, string? LastError, string? Remote, string? StackJson);

public sealed record AuditRun(long Id, string ProjectId, string Mode, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status,
    int Findings, int AutoFixed, int Backlog, int Authorizations, string? Summary);

public sealed record StoredFinding(long RunId, string ProjectId, Finding Finding, string Status);

public sealed record RetentionResult(int Activities, int Jobs, int AuditRuns, int Health, int Perf, int Usage)
{
    public int Total => Activities + Jobs + AuditRuns + Health + Perf + Usage;
}

public sealed record HealthPoint(DateTimeOffset At, int? Score, double Coverage, string CategoriesJson);

public sealed record UsageRow(string Day, string Project, string Model, string Session, long Input, long Output, long CacheRead, long CacheWrite, int Messages);

public sealed record PerfSample(string ProjectId, string Metric, double Value, string Unit, DateTimeOffset At, string? Source);

public sealed record ScheduleState(string Name, DateTimeOffset? LastRun, string? LastResult, DateTimeOffset? NextAttempt, int Failures);

public interface IHubStore
{
    Task InitializeAsync(CancellationToken ct);

    Task AddActivityAsync(Activity activity, CancellationToken ct);
    Task<IReadOnlyList<Activity>> GetActivitiesAsync(int limit, string? kind, string? projectId, string? search, CancellationToken ct);

    Task UpsertProjectStateAsync(ProjectState state, CancellationToken ct);
    Task<IReadOnlyList<ProjectState>> GetProjectStatesAsync(CancellationToken ct);
    Task<ProjectState?> GetProjectStateAsync(string id, CancellationToken ct);

    Task<long> EnqueueAsync(JobRequest request, string idempotencyKey, DateTimeOffset? notBefore, CancellationToken ct);
    Task<JobInfo?> ClaimNextAsync(string worker, DateTimeOffset now, TimeSpan lease, IReadOnlyCollection<JobKind> allowed, CancellationToken ct);
    Task CompleteAsync(long id, JobState state, string? message, DateTimeOffset? notBefore, CancellationToken ct);
    Task<bool> CancelAsync(long id, CancellationToken ct);
    Task<IReadOnlyList<JobInfo>> GetJobsAsync(int limit, CancellationToken ct);
    Task<int> RecoverExpiredLeasesAsync(DateTimeOffset now, CancellationToken ct);
    Task<int> RecoverInterruptedAuditsAsync(DateTimeOffset now, CancellationToken ct);
    Task<int> CloseOwnRunningAuditsAsync(string projectId, string status, string summary, DateTimeOffset now, CancellationToken ct);
    Task<RetentionResult> PurgeAsync(DateTimeOffset before, CancellationToken ct);
    Task BackupAsync(string destination, CancellationToken ct);

    Task<ScheduleState?> GetScheduleAsync(string name, CancellationToken ct);
    Task SetScheduleAsync(ScheduleState state, CancellationToken ct);

    Task<long> StartAuditAsync(string projectId, string mode, DateTimeOffset at, CancellationToken ct);
    Task FinishAuditAsync(long runId, string status, IReadOnlyList<(Finding Finding, string Status)> findings, string summary, CancellationToken ct);
    Task<IReadOnlyList<AuditRun>> GetAuditRunsAsync(string? projectId, int limit, CancellationToken ct);
    Task<AuditRun?> GetAuditRunAsync(long runId, CancellationToken ct);
    Task<IReadOnlyList<StoredFinding>> GetFindingsAsync(long runId, CancellationToken ct);
    Task<IReadOnlyList<StoredFinding>> GetLatestFindingsAsync(string projectId, CancellationToken ct);

    Task AddHealthAsync(string projectId, HealthPoint point, CancellationToken ct);
    Task<IReadOnlyList<HealthPoint>> GetHealthAsync(string projectId, int limit, CancellationToken ct);

    Task AddPerfAsync(PerfSample sample, CancellationToken ct);
    Task<IReadOnlyList<PerfSample>> GetPerfAsync(string projectId, string metric, int limit, CancellationToken ct);

    Task AddUsageAsync(IReadOnlyList<UsageRow> rows, CancellationToken ct);
    Task<IReadOnlyList<UsageRow>> GetUsageAsync(string? fromDay, CancellationToken ct);
    Task ResetUsageAsync(CancellationToken ct);

    Task<string?> GetValueAsync(string key, CancellationToken ct);
    Task SetValueAsync(string key, string value, CancellationToken ct);
}

public sealed record SystemSnapshot(double? CpuPercent, long? RamTotalMb, long? RamFreeMb, double? GpuPercent, long? VramUsedMb, long? VramTotalMb,
    long? DiskFreeGb, IReadOnlyList<ProcessUsage> Processes);

public sealed record ProcessUsage(string Name, int Pid, long WorkingSetMb);

public interface ISystemMonitor
{
    Task<SystemSnapshot> SnapshotAsync(CancellationToken ct);
}

public interface ISecretStore
{
    void Save(string name, string secret);
    string? Load(string name);
    bool Exists(string name);
    void Delete(string name);
}

public interface INotifier
{
    void Notify(string title, string message, string level = "info");
}

public sealed class NullNotifier : INotifier
{
    public void Notify(string title, string message, string level = "info")
    {
    }
}

public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}
