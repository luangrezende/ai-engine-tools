using AIEngineTools.Contracts;
using AIEngineTools.Infrastructure;
using AIEngineTools.Tests.Support;
using AIEngineTools.Worker;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIEngineTools.Tests.Integration;

public sealed class WorkerCancelTests
{
    private static async Task WaitForAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }
            await Task.Delay(100);
        }
        Assert.Fail("timed out waiting for: " + what);
    }

    [Fact]
    public async Task Worker_cancels_a_running_audit_over_ipc_and_closes_its_run()
    {
        await using var hub = await TestHub.CreateAsync(configure: s => s.SchedulesPaused = true);
        var project = hub.App.Registry.Add(hub.GoProject("lento"));
        var previousHome = Environment.GetEnvironmentVariable("AIET_HOME");
        Environment.SetEnvironmentVariable("AIET_HOME", hub.Paths.DataDir);
        var worker = new WorkerService(hub.App, NullLogger<WorkerService>.Instance);
        try
        {
            Assert.EndsWith(HubInstance.Suffix, WorkerPipe.Name, StringComparison.Ordinal);
            Assert.NotEqual("", HubInstance.Suffix);
            hub.Runner.Delay = TimeSpan.FromSeconds(30);
            await worker.StartAsync(CancellationToken.None);
            await WaitForAsync(async () => await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Ping), TimeSpan.FromSeconds(1), CancellationToken.None) is { Ok: true }, "pipe do worker");

            var sent = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, new JobRequest(JobKind.ProjectAuditDeep, project.Id, "teste de cancelamento")), TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.True(sent?.Ok);
            var id = sent!.JobId!.Value;
            await WaitForAsync(async () => (await hub.App.Store.GetAuditRunsAsync(project.Id, 5, CancellationToken.None)).Any(r => r.Status == "running"), "audit running");

            var cancel = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Cancel, JobId: id), TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.True(cancel?.Ok);
            await WaitForAsync(async () => (await hub.App.Store.GetJobsAsync(20, CancellationToken.None)).Any(j => j.Id == id && j.State == JobState.Cancelled), "job cancelled");

            var runs = await hub.App.Store.GetAuditRunsAsync(project.Id, 5, CancellationToken.None);
            Assert.DoesNotContain(runs, r => r.Status == "running");
            Assert.Contains(runs, r => r.Status == "cancelled" && r.FinishedAt is not null);
        }
        finally
        {
            hub.Runner.Delay = TimeSpan.Zero;
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
            Environment.SetEnvironmentVariable("AIET_HOME", previousHome);
        }
    }
}
