using System.Globalization;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Scheduling;

namespace AIEngineTools.Application.Scheduling;

public sealed record ScheduleView(string Name, string Expression, JobKind Kind, DateTimeOffset? LastRun, string? LastResult, DateTimeOffset Next, int Failures, string? Error);

public sealed record ResourceVerdict(bool Allowed, string? Reason);

public sealed class ResourceGate(ISystemMonitor monitor, HubSettings settings)
{
    public async Task<ResourceVerdict> CheckAsync(bool heavy, CancellationToken ct)
    {
        if (!heavy)
        {
            return new ResourceVerdict(true, null);
        }
        var s = await monitor.SnapshotAsync(ct).ConfigureAwait(false);
        if (s.CpuPercent is { } cpu && cpu > settings.MaxCpuPercent)
        {
            return new ResourceVerdict(false, $"CPU at {cpu:0}% (limit {settings.MaxCpuPercent:0}%)");
        }
        if (s.RamTotalMb is { } total && s.RamFreeMb is { } free && total > 0 && 100.0 * free / total < settings.MinFreeRamPercent)
        {
            return new ResourceVerdict(false, $"free RAM {100.0 * free / total:0}% (minimum {settings.MinFreeRamPercent:0}%)");
        }
        if (s.GpuPercent is { } gpu && gpu > settings.MaxGpuPercent)
        {
            return new ResourceVerdict(false, $"GPU at {gpu:0}% (limit {settings.MaxGpuPercent:0}%)");
        }
        return new ResourceVerdict(true, null);
    }
}

public sealed class Scheduler(IHubStore store, HubSettings settings, IClock clock)
{
    public const int MaxFailures = 3;
    private static readonly TimeSpan RetryBase = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryMax = TimeSpan.FromHours(2);

    public static readonly IReadOnlyDictionary<string, JobKind> Jobs = new Dictionary<string, JobKind>
    {
        ["sync-check"] = JobKind.SyncCheck,
        ["framework-update"] = JobKind.SyncAll,
        ["usage-ingest"] = JobKind.UsageIngest,
        ["framework-audit"] = JobKind.FrameworkAudit,
        ["projects-incremental"] = JobKind.ProjectAuditIncremental,
        ["projects-deep"] = JobKind.ProjectAuditDeep,
        ["maintenance"] = JobKind.Maintenance,
        ["efficiency-weekly"] = JobKind.EfficiencySnapshot,
    };

    public static bool IsHeavy(JobKind kind) => kind is JobKind.ProjectAuditIncremental or JobKind.ProjectAuditDeep or JobKind.FrameworkAudit or JobKind.Release;

    // The idempotency key is the schedule slot: two workers, a restart or a tick every 30 s still queue one job per slot.
    public async Task<IReadOnlyList<long>> TickAsync(CancellationToken ct)
    {
        var now = clock.Now;
        var queued = new List<long>();
        if (settings.SchedulesPaused)
        {
            return queued;
        }
        foreach (var (name, expression) in settings.Schedules)
        {
            if (!Jobs.TryGetValue(name, out var kind))
            {
                continue;
            }
            Schedule schedule;
            try
            {
                schedule = Schedule.Parse(expression);
            }
            catch (FormatException)
            {
                continue;
            }
            var state = await store.GetScheduleAsync(name, ct).ConfigureAwait(false);
            if (!schedule.IsDue(state?.LastRun?.LocalDateTime, now.LocalDateTime))
            {
                continue;
            }
            if (state?.NextAttempt is { } retry && retry > now)
            {
                continue;
            }
            var slot = schedule.LastOccurrenceAtOrBefore(now.LocalDateTime).ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            var attempt = state?.Failures ?? 0;
            queued.Add(await store.EnqueueAsync(new JobRequest(kind, Reason: $"agenda {name}"), $"{name}:{slot}:{attempt}", null, ct).ConfigureAwait(false));
        }
        return queued;
    }

    public async Task RecordAsync(string? scheduleName, bool succeeded, string message, CancellationToken ct)
    {
        if (scheduleName is null)
        {
            return;
        }
        var now = clock.Now;
        var state = await store.GetScheduleAsync(scheduleName, ct).ConfigureAwait(false) ?? new ScheduleState(scheduleName, null, null, null, 0);
        if (succeeded)
        {
            await store.SetScheduleAsync(new ScheduleState(scheduleName, now, "ok: " + message, null, 0), ct).ConfigureAwait(false);
            return;
        }
        var failures = state.Failures + 1;
        if (failures >= MaxFailures)
        {
            await store.SetScheduleAsync(new ScheduleState(scheduleName, now, $"failed {failures}x, next attempt at the next scheduled time: {message}", null, 0), ct).ConfigureAwait(false);
            await store.AddActivityAsync(new Activity(now, "scheduler", $"{scheduleName} gave up after {failures} failures: {message}", Level: "error"), ct).ConfigureAwait(false);
            return;
        }
        var next = now + Backoff.Delay(failures, RetryBase, RetryMax);
        await store.SetScheduleAsync(new ScheduleState(scheduleName, state.LastRun, $"failure {failures}: {message}", next, failures), ct).ConfigureAwait(false);
    }

    public async Task DeferAsync(string? scheduleName, string reason, TimeSpan delay, CancellationToken ct)
    {
        if (scheduleName is null)
        {
            return;
        }
        var state = await store.GetScheduleAsync(scheduleName, ct).ConfigureAwait(false) ?? new ScheduleState(scheduleName, null, null, null, 0);
        await store.SetScheduleAsync(state with { NextAttempt = clock.Now + delay, LastResult = "deferred: " + reason }, ct).ConfigureAwait(false);
        await store.AddActivityAsync(new Activity(clock.Now, "scheduler", $"{scheduleName} deferred: {reason}", Level: "warning"), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ScheduleView>> ViewAsync(CancellationToken ct)
    {
        var now = clock.Now;
        var list = new List<ScheduleView>();
        foreach (var (name, expression) in settings.Schedules)
        {
            if (!Jobs.TryGetValue(name, out var kind))
            {
                continue;
            }
            var state = await store.GetScheduleAsync(name, ct).ConfigureAwait(false);
            try
            {
                var schedule = Schedule.Parse(expression);
                var next = state?.NextAttempt ?? (schedule.IsDue(state?.LastRun?.LocalDateTime, now.LocalDateTime) ? now : new DateTimeOffset(schedule.NextAfter(now.LocalDateTime)));
                list.Add(new ScheduleView(name, expression, kind, state?.LastRun, state?.LastResult, next, state?.Failures ?? 0, null));
            }
            catch (FormatException e)
            {
                list.Add(new ScheduleView(name, expression, kind, state?.LastRun, state?.LastResult, now, 0, e.Message));
            }
        }
        return list;
    }

    // A project audits on the global incremental slot when its policy is weekly, and on the deep slot when monthly.
    public static DateTimeOffset? NextAuditFor(Registry.ProjectEntry entry, IReadOnlyList<ScheduleView> schedules, bool paused)
    {
        if (paused || !entry.Enabled || !entry.Audit.Enabled)
        {
            return null;
        }
        var slot = entry.Audit.Frequency == "monthly" ? "projects-deep" : "projects-incremental";
        return schedules.FirstOrDefault(s => s.Name == slot && s.Error is null)?.Next;
    }

    public static string? ScheduleNameOf(JobInfo job) => job.Reason is { } m && m.StartsWith("agenda ", StringComparison.Ordinal) ? m["agenda ".Length..] : null;
}
