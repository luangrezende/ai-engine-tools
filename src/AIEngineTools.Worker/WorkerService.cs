using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using AIEngineTools.Application;
using AIEngineTools.Contracts;
using AIEngineTools.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Worker;

// Runs independently of the window: closing the UI never stops a job. Jobs are claimed from the SQLite queue with a
// lease, so a crash or reboot puts unfinished work back in the queue instead of losing or duplicating it.
public sealed class WorkerService(HubApp hub, ILogger<WorkerService> log) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);
    private static readonly JobKind[] AllKinds = Enum.GetValues<JobKind>();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> running = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly DateTimeOffset started = DateTimeOffset.Now;
    private DateTimeOffset? lastTick;
    private readonly string workerId = SqliteHubStore.CurrentWorkerId();

    public static string Version => typeof(WorkerService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recovered = await hub.Store.RecoverExpiredLeasesAsync(DateTimeOffset.Now, stoppingToken).ConfigureAwait(false);
        var interrupted = await hub.Store.RecoverInterruptedAuditsAsync(DateTimeOffset.Now, stoppingToken).ConfigureAwait(false);
        await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "worker",
            $"worker started (pid {Environment.ProcessId}); {Plural.Count(recovered, "job")} resumed; {Plural.Count(interrupted, "interrupted audit")} marked"), stoppingToken).ConfigureAwait(false);
        log.LogInformation("worker started pid={Pid} recovered={Recovered}", Environment.ProcessId, recovered);
        var pipe = WorkerPipe.ServeAsync(HandleAsync, stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    lastTick = DateTimeOffset.Now;
                    await hub.Store.SetValueAsync("worker-heartbeat", $"{Environment.ProcessId}|{lastTick:O}", stoppingToken).ConfigureAwait(false);
                    await hub.Store.RecoverExpiredLeasesAsync(DateTimeOffset.Now, stoppingToken).ConfigureAwait(false);
                    await hub.Store.RecoverInterruptedAuditsAsync(DateTimeOffset.Now, stoppingToken).ConfigureAwait(false);
                    await hub.Scheduler.TickAsync(stoppingToken).ConfigureAwait(false);
                    await DrainAsync(stoppingToken).ConfigureAwait(false);
                    hub.NoticePendingAuthorizations();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogError(e, "tick failed");
                    await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "worker", "worker cycle failed: " + e.Message, Level: "error"), CancellationToken.None).ConfigureAwait(false);
                    hub.Notices.Add("worker", "Worker failure", e.Message, "error", "worker-tick:" + e.GetType().Name);
                }
                hub.Notices.Flush();
                await wake.WaitAsync(Tick, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        foreach (var cts in running.Values)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        await pipe.ConfigureAwait(false);
    }

    private async Task DrainAsync(CancellationToken ct)
    {
        var limit = Math.Max(1, hub.Settings.MaxConcurrentJobs);
        var tasks = new List<Task>();
        while (running.Count + tasks.Count(t => !t.IsCompleted) < limit)
        {
            var heavyLease = TimeSpan.FromHours(3);
            var job = await hub.Store.ClaimNextAsync(workerId, DateTimeOffset.Now, heavyLease, AllKinds, ct).ConfigureAwait(false);
            if (job is null)
            {
                break;
            }
            tasks.Add(RunJobAsync(job, ct));
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task RunJobAsync(JobInfo job, CancellationToken stopping)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        running[job.Id] = cts;
        var schedule = Application.Scheduling.Scheduler.ScheduleNameOf(job);
        log.LogInformation("job {Id} {Kind} start", job.Id, job.Kind);
        try
        {
            var outcome = await hub.ExecuteAsync(job, cts.Token).ConfigureAwait(false);
            if (outcome.State == JobState.Deferred)
            {
                await hub.Store.CompleteAsync(job.Id, JobState.Deferred, outcome.Message, DateTimeOffset.Now + (outcome.RetryAfter ?? TimeSpan.FromMinutes(15)), CancellationToken.None).ConfigureAwait(false);
                await hub.Scheduler.DeferAsync(schedule, outcome.Message, outcome.RetryAfter ?? TimeSpan.FromMinutes(15), CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await hub.Store.CompleteAsync(job.Id, outcome.State, outcome.Message, null, CancellationToken.None).ConfigureAwait(false);
                await hub.Scheduler.RecordAsync(schedule, outcome.State == JobState.Succeeded, outcome.Message, CancellationToken.None).ConfigureAwait(false);
            }
            await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "job", $"{job.Kind}: {outcome.Message}", job.ProjectId, outcome.State == JobState.Failed ? "error" : "info"), CancellationToken.None).ConfigureAwait(false);
            if (outcome.State == JobState.Failed)
            {
                hub.Notices.Add("worker", "Job failed", $"{job.Kind}: {outcome.Message}", "error", $"job-failed:{job.Kind}:{job.ProjectId}");
            }
            log.LogInformation("job {Id} {State}: {Message}", job.Id, outcome.State, outcome.Message);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            await hub.Store.CompleteAsync(job.Id, JobState.Cancelled, "cancelled by the user", null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await hub.Store.CompleteAsync(job.Id, JobState.Deferred, "interrupted at shutdown; will resume", DateTimeOffset.Now, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.LogError(e, "job {Id} failed", job.Id);
            await hub.Store.CompleteAsync(job.Id, JobState.Failed, e.Message, null, CancellationToken.None).ConfigureAwait(false);
            await hub.Scheduler.RecordAsync(schedule, false, e.Message, CancellationToken.None).ConfigureAwait(false);
            await hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "job", $"{job.Kind} failed: {e.Message}", job.ProjectId, "error"), CancellationToken.None).ConfigureAwait(false);
            hub.Notices.Add("worker", "Job failed", $"{job.Kind}: {e.Message}", "error", $"job-failed:{job.Kind}:{job.ProjectId}");
        }
        finally
        {
            running.TryRemove(job.Id, out _);
        }
    }

    private async Task<IpcResponse> HandleAsync(IpcRequest request, CancellationToken ct)
    {
        switch (request.Command)
        {
            case IpcCommand.Ping:
                return new IpcResponse(true);
            case IpcCommand.Status:
            {
                var jobs = await hub.Store.GetJobsAsync(200, ct).ConfigureAwait(false);
                return new IpcResponse(true, Status: new WorkerStatus(Environment.ProcessId, started, running.Count, jobs.Count(j => j.State == JobState.Queued), Version, lastTick));
            }
            case IpcCommand.Enqueue when request.Job is not null:
            {
                var key = $"manual:{request.Job.Kind}:{request.Job.ProjectId}:{DateTimeOffset.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)}";
                var id = await hub.Store.EnqueueAsync(request.Job, key, null, ct).ConfigureAwait(false);
                wake.Release();
                return new IpcResponse(true, JobId: id);
            }
            case IpcCommand.Cancel when request.JobId is { } id:
            {
                if (running.TryGetValue(id, out var cts))
                {
                    await cts.CancelAsync().ConfigureAwait(false);
                    return new IpcResponse(true);
                }
                return new IpcResponse(await hub.Store.CancelAsync(id, ct).ConfigureAwait(false), "job is not in the queue");
            }
            case IpcCommand.Wake:
                wake.Release();
                return new IpcResponse(true);
            default:
                return new IpcResponse(false, "invalid command");
        }
    }
}

public sealed class FileLoggerProvider(string directory) : ILoggerProvider
{
    private readonly Lock gate = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal void Write(string line)
    {
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, $"worker-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || category.StartsWith("Microsoft.", StringComparison.Ordinal) && logLevel < LogLevel.Warning)
            {
                return;
            }
            owner.Write($"{DateTime.Now:O} {logLevel,-11} {category}: {formatter(state, exception)}{(exception is null ? "" : " | " + exception.GetType().Name + ": " + exception.Message)}");
        }
    }
}
