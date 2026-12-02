using System.Globalization;
using System.Net;
using System.Text;
using AIEngineTools.Application.Audit;
using AIEngineTools.Application.Claude;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Learning;
using AIEngineTools.Application.Operations;
using AIEngineTools.Application.Registry;
using AIEngineTools.Application.Scheduling;
using AIEngineTools.Application.Sync;
using AIEngineTools.Application.Usage;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Text;

namespace AIEngineTools.Application;

public sealed record JobOutcome(JobState State, string Message, TimeSpan? RetryAfter = null);

// Composition of the engine; CLI, Worker and Desktop build one of these over the same data folder.
public sealed class HubApp
{
    public HubApp(HubPaths paths, IHubStore store, IProcessRunner runner, ISystemMonitor monitor, ISecretStore secrets, INotifier notifier, IClock? clock = null)
    {
        Paths = paths;
        Store = store;
        Runner = runner;
        Monitor = monitor;
        Secrets = secrets;
        Notifier = notifier;
        Clock = clock ?? new SystemClock();
        Settings = HubSettings.Load(paths);
        Registry = new ProjectRegistry(paths);
        Releases = new ReleaseService(paths);
        Pending = new PendingService(Registry, Clock);
        Sync = new SyncEngine(paths, Registry, Releases, store, Pending, Clock);
        Plugins = new PluginCacheUpdater(paths, runner);
        Fixer = new AutoFixer(paths, runner, store, Clock);
        Audits = new AuditEngine(store, runner, Pending, Sync, Fixer, Clock);
        Learning = new LearningService(paths, Registry, store, Clock);
        Usage = new UsageService(paths, store, Registry);
        Efficiency = new EfficiencyService(paths, Registry, Clock);
        Scheduler = new Scheduler(store, Settings, Clock);
        Gate = new ResourceGate(monitor, Settings);
        Bootstrapper = new Bootstrapper(paths, Releases);
        Doctor = new Doctor(paths, runner, Releases, Bootstrapper, Registry, Settings);
        Claude = new ClaudeCli(runner, store, Settings, Clock);
        FrameworkAudit = new FrameworkAudit(paths, Releases, store, Clock, Claude, runner);
        Authorizations = new AuthorizationReader(paths);
        Memory = new MemoryService(paths);
        Audits.Weights = Core.Audit.HealthScore.WithOverrides(Settings.HealthWeights);
        Maintenance = new MaintenanceService(paths, store, Settings, Clock);
        Notices = new NoticeQueue(notifier, Settings, Clock);
    }

    public MaintenanceService Maintenance { get; }
    public NoticeQueue Notices { get; }

    public HubPaths Paths { get; }
    public IHubStore Store { get; }
    public IProcessRunner Runner { get; }
    public ISystemMonitor Monitor { get; }
    public ISecretStore Secrets { get; }
    public INotifier Notifier { get; }
    public IClock Clock { get; }
    public HubSettings Settings { get; }
    public ProjectRegistry Registry { get; }
    public ReleaseService Releases { get; }
    public PendingService Pending { get; }
    public SyncEngine Sync { get; }
    public PluginCacheUpdater Plugins { get; }
    public AutoFixer Fixer { get; }
    public AuditEngine Audits { get; }
    public LearningService Learning { get; }
    public UsageService Usage { get; }
    public EfficiencyService Efficiency { get; }
    public Scheduler Scheduler { get; }
    public ResourceGate Gate { get; }
    public Bootstrapper Bootstrapper { get; }
    public Doctor Doctor { get; }
    public FrameworkAudit FrameworkAudit { get; }
    public ClaudeCli Claude { get; }
    public AuthorizationReader Authorizations { get; }
    public MemoryService Memory { get; }
    public FrameworkCatalog Catalog => new(Paths.Framework);

    public const int RegressionThreshold = 10;
    public const double ContextRegressionPercent = 10;

    // Pending guard requests are announced once each; the request id is the dedup key.
    public void NoticePendingAuthorizations()
    {
        foreach (var a in Authorizations.List().Where(a => a.Status.StartsWith("waiting", StringComparison.Ordinal)))
        {
            Notices.Add("authorization", "Approval pending", $"{a.Id}: {a.Summary}", "warning", "auth:" + a.Id);
        }
    }

    public async Task<JobOutcome> ExecuteAsync(JobInfo job, CancellationToken ct)
    {
        var gate = await Gate.CheckAsync(Scheduling.Scheduler.IsHeavy(job.Kind), ct).ConfigureAwait(false);
        if (!gate.Allowed)
        {
            return new JobOutcome(JobState.Deferred, "recursos: " + gate.Reason, TimeSpan.FromMinutes(15));
        }
        switch (job.Kind)
        {
            case JobKind.SyncCheck:
            case JobKind.SyncAll:
            {
                var results = await Sync.SyncAsync(job.ProjectId, null, false, false, job.Kind == JobKind.SyncCheck, null, ct).ConfigureAwait(false);
                var problems = results.Where(r => r.Status is "incompatible" or "blocked" or "missing").ToList();
                var updated = results.Count(r => r.Status == "updated");
                if (problems.Count > 0)
                {
                    Notices.Add("sync", "Sync", $"{Plural.Count(problems.Count, "project")} with problems: {string.Join(", ", problems.Select(p => p.ProjectId))}", "warning",
                        "sync:" + string.Join(",", problems.Select(p => p.ProjectId + "=" + p.Status)));
                }
                return new JobOutcome(JobState.Succeeded, $"{Plural.Count(results.Count, "project")}: {updated} updated, {results.Count(r => r.Status == "deferred")} deferred, {problems.Count} with problems");
            }
            case JobKind.UsageIngest:
            {
                var r = await Usage.IngestAsync(ct).ConfigureAwait(false);
                return new JobOutcome(JobState.Succeeded, $"{Plural.Count(r.Files, "log")}, {Plural.Count(r.Messages, "message")} with usage");
            }
            case JobKind.FrameworkAudit:
            {
                var (findings, summary) = await FrameworkAudit.RunAsync(ct).ConfigureAwait(false);
                return new JobOutcome(JobState.Succeeded, summary + $" ({findings.Count} items)");
            }
            case JobKind.ProjectAuditIncremental:
            case JobKind.ProjectAuditDeep:
            {
                var mode = job.Kind == JobKind.ProjectAuditDeep ? "deep" : "incremental";
                var targets = Registry.List().Where(p => p.Exists && p.Entry.Enabled && p.Entry.Audit.Enabled && (job.ProjectId is null || p.Id == job.ProjectId)).ToList();
                int audited = 0, fixes = 0, registered = 0, critical = 0;
                var skipped = new List<string>();
                foreach (var project in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var busy = SyncEngine.BusyReason(project.Directory!, null);
                    if (busy is not null)
                    {
                        skipped.Add($"{project.Id} ({busy})");
                        continue;
                    }
                    await Sync.SyncAsync(project.Id, null, false, false, false, null, ct).ConfigureAwait(false);
                    var previous = (await Store.GetHealthAsync(project.Id, 1, ct).ConfigureAwait(false)).FirstOrDefault();
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    budget.CancelAfter(TimeSpan.FromMinutes(Math.Max(1, project.Entry.Audit.TimeoutMinutes)));
                    AuditReport report;
                    try
                    {
                        report = await Audits.AuditAsync(project, new AuditOptions(mode), budget.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        await Store.CloseOwnRunningAuditsAsync(project.Id, "cancelled", "cancelled by the user or at shutdown", Clock.Now, CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        await Store.CloseOwnRunningAuditsAsync(project.Id, "interrupted", $"exceeded the {project.Entry.Audit.TimeoutMinutes} min time limit", Clock.Now, CancellationToken.None).ConfigureAwait(false);
                        skipped.Add($"{project.Id} (over {project.Entry.Audit.TimeoutMinutes} min)");
                        Notices.Add("audit-timeout", "Audit interrupted", $"{project.Id}: exceeded the {project.Entry.Audit.TimeoutMinutes} min time limit", "warning");
                        continue;
                    }
                    if (previous?.Score is { } before && report.Health.Score is { } after && before - after >= RegressionThreshold)
                    {
                        Notices.Add("regression", "Health regression", $"{project.Id}: {before} → {after}", "warning", $"regression:{project.Id}:{after}");
                    }
                    foreach (var vuln in report.Findings.Where(f => f.Priority == "P1" && f.Category == Core.Audit.AuditCategory.Security))
                    {
                        Notices.Add("security", "Critical vulnerability", $"{project.Id}: {vuln.Title}", "error", $"security:{project.Id}:{vuln.Rule}:{vuln.Local}");
                    }
                    audited++;
                    fixes += report.AutoFixed.Count;
                    registered += report.Registered.Count;
                    critical += report.Findings.Count(f => f.Priority == "P1");
                }
                var message = $"{Plural.Count(audited, "project")} audited; {Plural.Count(fixes, "fix")}; {Plural.Count(registered, "pending item")}; {(critical == 0 ? "no critical blocker" : Plural.Count(critical, "P1 finding"))}"
                    + (skipped.Count > 0 ? $"; deferred: {string.Join(", ", skipped)}" : "");
                Notices.Add("audit", mode == "deep" ? "Auditoria profunda" : "Auditoria semanal", message, critical > 0 ? "error" : "info");
                return new JobOutcome(JobState.Succeeded, message);
            }
            case JobKind.Release:
            {
                var r = await Releases.CreateAsync(null, ct).ConfigureAwait(false);
                return new JobOutcome(r.Ok ? JobState.Succeeded : JobState.Failed, string.Join("; ", r.Messages));
            }
            case JobKind.EfficiencySnapshot:
            {
                var previous = Efficiency.List().LastOrDefault();
                var snapshot = await Task.Run(() => Efficiency.Analyze(Clock.Now.AddDays(-7), null, ct), ct).ConfigureAwait(false);
                Efficiency.Save(snapshot);
                var growth = EfficiencyService.InitialContextGrowth(previous, snapshot);
                if (growth is >= ContextRegressionPercent)
                {
                    Notices.Add("efficiency", "Contexto inicial cresceu",
                        $"p50 {previous!.InitialPromptP50} → {snapshot.InitialPromptP50} tok (+{growth:0}%); versions: {snapshot.ClaudeVersions}", "warning", $"efficiency:{snapshot.InitialPromptP50}");
                }
                return new JobOutcome(JobState.Succeeded, $"{Plural.Count(snapshot.Sessions, "session")}, initial context p50 {snapshot.InitialPromptP50?.ToString(CultureInfo.InvariantCulture) ?? "not measured"} tok, {Plural.Count(snapshot.Findings.Count, "finding")}");
            }
            case JobKind.Maintenance:
            {
                var report = await Maintenance.RunAsync(ct).ConfigureAwait(false);
                return new JobOutcome(JobState.Succeeded, report.Describe());
            }
            default:
                return new JobOutcome(JobState.Failed, "unknown job kind");
        }
    }

    public async Task<string> WriteDashboardAsync(CancellationToken ct)
    {
        var status = await Sync.StatusAsync(ct).ConfigureAwait(false);
        var pending = Pending.Index();
        var schedules = await Scheduler.ViewAsync(ct).ConfigureAwait(false);
        var usage = await Usage.SummaryAsync(Clock.Now.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Settings, ct).ConfigureAwait(false);
        var auths = Authorizations.List().Where(a => a.Status.StartsWith("waiting", StringComparison.Ordinal)).ToList();
        var activities = await Store.GetActivitiesAsync(15, null, null, null, ct).ConfigureAwait(false);
        var md = new StringBuilder();
        md.AppendLine(CultureInfo.InvariantCulture, $"# AI Engine Tools — {Clock.Now:yyyy-MM-dd HH:mm}");
        md.AppendLine();
        md.AppendLine("| Project | Channel | Installed | Target | Sync | Last audit | Health | P1 | P2 | P3 | P4 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        var states = (await Store.GetProjectStatesAsync(ct).ConfigureAwait(false)).ToDictionary(s => s.Id);
        foreach (var row in status)
        {
            var p = pending.Where(x => x.ProjectId == row.ProjectId).ToList();
            int C(string pr) => p.Count(x => x.Item.Priority == pr);
            states.TryGetValue(row.ProjectId, out var st);
            md.AppendLine(CultureInfo.InvariantCulture, $"| {row.ProjectId} | {row.Channel} | {row.Installed ?? "-"} | {row.Target ?? "-"} | {row.Summary} | {st?.LastAudit?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "never"} | {(st?.Health is { } h ? h.ToString(CultureInfo.InvariantCulture) : "NOT MEASURED")} | {C("P1")} | {C("P2")} | {C("P3")} | {C("P4")} |");
        }
        md.AppendLine();
        md.AppendLine("## Agenda");
        foreach (var s in schedules)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {s.Name} ({s.Expression}): last {s.LastRun?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "never"} — {s.LastResult ?? "-"}; next {s.Next:yyyy-MM-dd HH:mm}");
        }
        md.AppendLine();
        md.AppendLine("## Usage (30 days)");
        md.AppendLine(CultureInfo.InvariantCulture, $"- Tokens: input {usage.Input:N0}, output {usage.Output:N0}, cache read {usage.CacheRead:N0}, cache write {usage.CacheWrite:N0}; {Plural.Count(usage.Sessions, "session")}.");
        md.AppendLine(CultureInfo.InvariantCulture, $"- Custo: {(usage.TheoreticalCostUsd is { } c ? c.ToString("0.00", CultureInfo.InvariantCulture) + " USD" : "NOT MEASURED")} — {usage.CostBasis}.");
        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"## Pending approvals: {auths.Count}");
        foreach (var a in auths)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {a.Id} {a.Summary} ({a.Status})");
        }
        md.AppendLine();
        md.AppendLine("## Atividades recentes");
        foreach (var a in activities)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {a.At:yyyy-MM-dd HH:mm} [{a.Kind}] {(a.ProjectId is null ? "" : a.ProjectId + ": ")}{a.Title}");
        }
        Directory.CreateDirectory(Paths.Reports);
        var mdPath = Path.Combine(Paths.Reports, "dashboard.md");
        await File.WriteAllTextAsync(mdPath, md.ToString(), ct).ConfigureAwait(false);
        var html = "<!doctype html><html lang=\"pt-BR\"><meta charset=\"utf-8\"><title>AI Engine Tools</title><style>body{font:14px Segoe UI,sans-serif;background:#202020;color:#f3f3f3;margin:32px;max-width:1100px}table{border-collapse:collapse;width:100%}td,th{border-bottom:1px solid #353535;padding:6px 8px;text-align:left}th{color:#b5b5b5;font-weight:600}h1,h2{font-weight:600}h2{margin-top:28px;font-size:16px}</style><body><pre style=\"white-space:pre-wrap;font:inherit\">"
            + WebUtility.HtmlEncode(md.ToString()) + "</pre></body></html>";
        await File.WriteAllTextAsync(Path.Combine(Paths.Reports, "dashboard.html"), html, ct).ConfigureAwait(false);
        return mdPath;
    }
}
