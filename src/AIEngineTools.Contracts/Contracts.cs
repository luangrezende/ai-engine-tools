using System.Text.Json.Serialization;

namespace AIEngineTools.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<JobKind>))]
public enum JobKind
{
    SyncCheck,
    SyncAll,
    FrameworkAudit,
    ProjectAuditIncremental,
    ProjectAuditDeep,
    UsageIngest,
    Release,
    Maintenance,
    EfficiencySnapshot,
}

[JsonConverter(typeof(JsonStringEnumConverter<JobState>))]
public enum JobState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Deferred,
    Cancelled,
}

public sealed record JobRequest(JobKind Kind, string? ProjectId = null, string? Reason = null, int Priority = 5);

public sealed record JobInfo(long Id, JobKind Kind, string? ProjectId, JobState State, int Attempts, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? NotBefore, string? Reason, string? Message);

public sealed record WorkerStatus(int ProcessId, DateTimeOffset StartedAt, int Running, int Queued, string Version, DateTimeOffset? LastTick);

[JsonConverter(typeof(JsonStringEnumConverter<IpcCommand>))]
public enum IpcCommand
{
    Ping,
    Status,
    Enqueue,
    Cancel,
    Wake,
}

public sealed record IpcRequest(IpcCommand Command, JobRequest? Job = null, long? JobId = null);

public sealed record IpcResponse(bool Ok, string? Error = null, WorkerStatus? Status = null, long? JobId = null);
