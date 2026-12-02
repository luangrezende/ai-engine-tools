using System.Collections.ObjectModel;
using System.Globalization;
using AIEngineTools.Application;
using AIEngineTools.Application.Audit;
using AIEngineTools.Application.Registry;
using AIEngineTools.Application.Sync;
using AIEngineTools.Contracts;
using AIEngineTools.Core.Audit;
using AIEngineTools.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AIEngineTools.Desktop.ViewModels;

public sealed record Kpi(string Label, string Value, string Detail, bool Measured = true);

public sealed record LineItem(string Primary, string Secondary, string Meta, string Tone = "");

public sealed partial class OverviewViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Overview");
    public override string Subtitle => "";

    public ObservableCollection<Kpi> Kpis { get; } = [];
    public ObservableCollection<LineItem> Projects { get; } = [];
    public ObservableCollection<LineItem> Activities { get; } = [];

    [ObservableProperty]
    private bool hasProjects;

    [ObservableProperty]
    private bool hasActivities;

    protected override async Task LoadAsync()
    {
        await LoadProjectsAsync();
        var statusTask = Task.Run(() => Hub.Sync.StatusAsync(CancellationToken.None));
        var pendingTask = Task.Run(() => Hub.Pending.Index());
        var statesTask = Task.Run(() => Hub.Store.GetProjectStatesAsync(CancellationToken.None));
        var authsTask = Task.Run(() => Hub.Authorizations.List().Count(a => a.Status.StartsWith("waiting", StringComparison.Ordinal)));
        var usageTask = Task.Run(() => Hub.Usage.SummaryAsync(DateTimeOffset.Now.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Hub.Settings, CancellationToken.None));
        var activitiesTask = Task.Run(() => Hub.Store.GetActivitiesAsync(5, null, null, null, CancellationToken.None));
        await Task.WhenAll(statusTask, pendingTask, statesTask, authsTask, usageTask, activitiesTask);
        var status = await statusTask;
        var pending = await pendingTask;
        var states = (await statesTask).ToDictionary(s => s.Id);
        var auths = await authsTask;
        var usage = await usageTask;
        var health = states.Values.Where(s => s.Health is not null).Select(s => s.Health!.Value).ToList();
        var outdated = status.Count(s => !s.InSync || s.Missing);

        Kpis.Clear();
        Kpis.Add(new Kpi(Loc.T("Projects"), status.Count.ToString(CultureInfo.InvariantCulture), outdated == 0 ? Loc.T("all in sync") : Loc.N(outdated, "1 out of date", "{0} out of date")));
        Kpis.Add(new Kpi(Loc.T("P1 pending"), pending.Count(p => p.Item.Priority == "P1").ToString(CultureInfo.InvariantCulture), Loc.F("{0} open in total", pending.Count)));
        Kpis.Add(health.Count > 0
            ? new Kpi(Loc.T("Average health"), ((int)health.Average()).ToString(CultureInfo.InvariantCulture), Loc.F("{0} of {1} projects audited", health.Count, status.Count))
            : new Kpi(Loc.T("Average health"), "—", Loc.T("no project audited"), false));
        if (auths > 0)
        {
            Kpis.Add(new Kpi(Loc.T("Approvals"), auths.ToString(CultureInfo.InvariantCulture), Loc.T("waiting for APPROVE")));
        }
        if (usage.Messages > 0)
        {
            Kpis.Add(new Kpi(Loc.T("Tokens (30 days)"), Compact(usage.Input + usage.Output + usage.CacheRead + usage.CacheWrite), Loc.N(usage.Sessions, "1 session", "{0} sessions")));
        }

        Projects.Clear();
        foreach (var row in status.OrderBy(r => NameOf(r.ProjectId), StringComparer.OrdinalIgnoreCase))
        {
            states.TryGetValue(row.ProjectId, out var st);
            var urgent = pending.Count(x => x.ProjectId == row.ProjectId && x.Item.Priority is "P1" or "P2");
            var meta = new List<string>();
            meta.Add(st?.Health is { } h ? Loc.F("health {0}", h) : Loc.T("not audited"));
            if (urgent > 0)
            {
                meta.Add($"{urgent} P1/P2");
            }
            Projects.Add(new LineItem(NameOf(row.ProjectId),
                row.Missing ? Loc.T("folder not found") : row.InSync ? Loc.F("version {0}", row.Installed) : Loc.F("out of date: {0} → {1}", row.Installed ?? Loc.T("not installed"), row.Target ?? Loc.T("no release")),
                string.Join(" · ", meta),
                row.Missing || !row.InSync || urgent > 0 ? "attention" : ""));
        }
        HasProjects = Projects.Count > 0;

        Activities.Clear();
        foreach (var a in await activitiesTask)
        {
            Activities.Add(new LineItem(ActivitiesViewModel.Humanize(a.Title), a.ProjectId is null ? ActivitiesViewModel.KindLabel(a.Kind) : NameOf(a.ProjectId), Loc.When(a.At), a.Level == "error" ? "error" : a.Level == "warning" ? "attention" : ""));
        }
        HasActivities = Activities.Count > 0;
    }

    public static string Compact(long value) => value switch
    {
        >= 1_000_000_000 => (value / 1_000_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (value / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (value / 1_000d).ToString("0.0", CultureInfo.InvariantCulture) + "k",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };
}

public sealed record ProjectRow(string Id, string Name, string Path, string Sync, string Health, string Pending, string Tone, RegisteredProject Project);

public sealed partial class ProjectsViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Projects");
    public override string Subtitle => Loc.T("Each registered project gets the framework skills, rules and hooks on every sync.");

    public ObservableCollection<ProjectRow> Rows { get; } = [];
    public ObservableCollection<LineItem> Discovered { get; } = [];
    public ObservableCollection<LineItem> Detail { get; } = [];
    public string[] Channels { get; } = ReleaseService.Channels;
    public string[] AutoFixOptions { get; } = ["off", "worktree", "worktree-commit"];
    public string[] Confidentialities { get; } = ["personal", "commercial", "professional"];

    [ObservableProperty]
    private ProjectRow? selected;

    [ObservableProperty]
    private string newConfidentiality = "personal";

    [ObservableProperty]
    private string editProfiles = "";

    [ObservableProperty]
    private string editChannel = "stable";

    [ObservableProperty]
    private string editAutoFix = "off";

    [ObservableProperty]
    private string editTest = "";

    [ObservableProperty]
    private bool isEmpty;

    [ObservableProperty]
    private string toggleLabel = Loc.T("Turn off");

    protected override async Task LoadAsync()
    {
        var projects = await LoadProjectsAsync();
        var status = (await Hub.Sync.StatusAsync(CancellationToken.None)).ToDictionary(s => s.ProjectId);
        var pending = await Task.Run(() => Hub.Pending.Index());
        var states = (await Hub.Store.GetProjectStatesAsync(CancellationToken.None)).ToDictionary(s => s.Id);
        var keep = Selected?.Id;
        Rows.Clear();
        foreach (var p in projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            status.TryGetValue(p.Id, out var st);
            states.TryGetValue(p.Id, out var state);
            var open = pending.Where(x => x.ProjectId == p.Id).ToList();
            var p1 = open.Count(x => x.Item.Priority == "P1");
            var sync = !p.Entry.Enabled ? Loc.T("off") : !p.Exists ? Loc.T("folder not found") : st is null ? "—" : st.InSync ? st.Installed ?? "—" : $"{st.Installed ?? Loc.T("not installed")} → {st.Target ?? Loc.T("no release")}";
            Rows.Add(new ProjectRow(p.Id, p.Name, p.Directory ?? p.ResolveError ?? "", sync,
                state?.Health is { } h ? h.ToString(CultureInfo.InvariantCulture) : "—",
                open.Count == 0 ? "—" : p1 > 0 ? $"{open.Count} ({p1} P1)" : open.Count.ToString(CultureInfo.InvariantCulture),
                !p.Exists || st?.InSync == false ? "attention" : "", p));
        }
        IsEmpty = Rows.Count == 0;
        Selected = Rows.FirstOrDefault(r => r.Id == keep) ?? Rows.FirstOrDefault();
    }

    partial void OnSelectedChanged(ProjectRow? value)
    {
        Detail.Clear();
        if (value is null)
        {
            return;
        }
        ToggleLabel = value.Project.Entry.Enabled ? Loc.T("Turn off") : Loc.T("Turn on");
        EditProfiles = string.Join(",", value.Project.Entry.Profiles);
        EditChannel = value.Project.Entry.Sync.Channel;
        EditAutoFix = value.Project.Entry.Audit.AutoFix;
        EditTest = value.Project.Entry.Settings.Commands.Test ?? "";
        _ = LoadDetailAsync(value);
        _ = LoadInsightsAsync(value);
    }

    private async Task LoadDetailAsync(ProjectRow row)
    {
        var p = row.Project;
        var items = new List<LineItem>();
        if (p.Exists)
        {
            var stack = await Task.Run(() => ProjectRegistry.DetectStack(p.Directory!));
            items.Add(new LineItem("Stack", stack.Summary, ""));
            var branch = await Hub.Runner.RunAsync("git", ["-C", p.Directory!, "status", "--porcelain=v1", "--branch"], p.Directory!, TimeSpan.FromSeconds(5), CancellationToken.None);
            if (branch.Ok)
            {
                var lines = branch.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var changed = Math.Max(0, lines.Length - 1);
                items.Add(new LineItem("Git", lines.FirstOrDefault()?.TrimStart('#', ' ') ?? "—", changed == 0 ? Loc.T("no changes") : Loc.N(changed, "1 changed file", "{0} changed files")));
            }
            var manifest = ProjectInstaller.ReadManifest(p.Directory!);
            var installed = (await Hub.Store.GetProjectStateAsync(p.Id, CancellationToken.None))?.Version ?? manifest?.Version ?? "?";
            items.Add(new LineItem("Framework", manifest is null ? Loc.T("not installed") : $"{installed} ({manifest.Channel})", manifest is null ? Loc.T("use Sync") : Loc.F("profiles: {0}", string.Join(", ", p.Entry.Profiles))));
            var drift = ProjectInstaller.Drift(p.Directory!).Where(d => d.State != "ok").ToList();
            if (drift.Count > 0)
            {
                items.Add(new LineItem(Loc.T("Edited files"), Loc.N(drift.Count, "1 framework file changed in the project", "{0} framework files changed in the project"), Loc.T("kept on sync"), "attention"));
            }
        }
        if ((await Hub.Store.GetHealthAsync(p.Id, 1, CancellationToken.None)).FirstOrDefault() is { Score: { } score } health)
        {
            items.Add(new LineItem(Loc.T("Health"), score.ToString(CultureInfo.InvariantCulture), Loc.F("{0} · coverage {1}", Loc.When(health.At), health.Coverage.ToString("P0", Loc.Culture))));
        }
        if ((await Hub.Store.GetAuditRunsAsync(p.Id, 1, CancellationToken.None)).FirstOrDefault() is { } run)
        {
            items.Add(new LineItem(Loc.T("Last audit"), AuditsViewModel.WithoutZeroCounts(run.Summary ?? "") is { Length: > 0 } s ? s : AuditsViewModel.StatusLabel(run.Status), $"{run.Mode} · {Loc.When(run.StartedAt)}"));
        }
        if (Selected == row)
        {
            Detail.Clear();
            foreach (var i in items)
            {
                Detail.Add(i);
            }
        }
    }

    [RelayCommand]
    private Task AddAsync() => RunAsync(async () =>
    {
        var folder = PickFolder is null ? null : await PickFolder();
        if (folder is null)
        {
            return Loc.T("No folder chosen.");
        }
        var project = await Task.Run(() => Hub.Registry.Add(folder, confidentiality: NewConfidentiality));
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "registry", $"project registered ({string.Join(",", project.Entry.Profiles)})", project.Id), CancellationToken.None);
        var sync = await Hub.Sync.SyncAsync(project.Id, null, false, false, false, null, CancellationToken.None);
        await LoadAsync();
        return Loc.F("{0} registered; sync: {1}", project.Name, $"{sync.Single().Status} {sync.Single().Reason}".Trim());
    });

    [RelayCommand]
    private Task DiscoverAsync() => RunAsync(async () =>
    {
        var folder = PickFolder is null ? null : await PickFolder();
        if (folder is null)
        {
            return Loc.T("No folder chosen.");
        }
        var found = await Task.Run(() => Hub.Registry.Discover([folder]));
        Discovered.Clear();
        foreach (var f in found)
        {
            Discovered.Add(new LineItem(Path.GetFileName(f.Path), f.Registered ? Loc.T("already registered") : f.Worktree ? Loc.T("worktree (skipped)") : Loc.T("new"), string.Join(", ", f.SuggestedProfiles), f.Registered ? "" : "success"));
        }
        return Loc.F("{0} in {1}; register them with Add.", Loc.N(found.Count, "1 repository", "{0} repositories"), folder);
    });

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row)
        {
            return Loc.T("Select a project.");
        }
        await Task.Run(() => Hub.Registry.Update(row.Id, e =>
        {
            e.Profiles = [.. EditProfiles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
            e.Sync.Channel = EditChannel;
            e.Audit.AutoFix = EditAutoFix;
            e.Settings.Commands.Test = string.IsNullOrWhiteSpace(EditTest) ? null : EditTest;
        }));
        await LoadAsync();
        return Loc.T("Settings saved.");
    });

    [RelayCommand]
    private Task SyncAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row)
        {
            return Loc.T("Select a project.");
        }
        var r = (await Hub.Sync.SyncAsync(row.Id, null, false, false, false, null, CancellationToken.None)).Single();
        await LoadAsync();
        return $"{NameOf(r.ProjectId)}: {r.Status} {r.Version} {r.Reason}".Trim();
    });

    [RelayCommand]
    private Task AuditAsync() => RunAsync(() => Selected is { } row ? EnqueueAsync(Hub, JobKind.ProjectAuditIncremental, row.Id, "manual (Projects)") : Task.FromResult(Loc.T("Select a project.")));

    [RelayCommand]
    private Task ToggleAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row)
        {
            return Loc.T("Select a project.");
        }
        await Task.Run(() => Hub.Registry.SetEnabled(row.Id, !row.Project.Entry.Enabled));
        await LoadAsync();
        return row.Project.Entry.Enabled ? Loc.T("Project turned off.") : Loc.T("Project turned on.");
    });

    [RelayCommand]
    private void OpenFolder()
    {
        if (Selected?.Project.Directory is { } d)
        {
            Shell.OpenFolder(d);
        }
    }

    [RelayCommand]
    private void OpenEditor()
    {
        if (Selected?.Project.Directory is { } d)
        {
            Shell.OpenInEditor(d);
        }
    }

    [RelayCommand]
    private void OpenClaude()
    {
        if (Selected?.Project.Directory is { } d)
        {
            Shell.OpenClaude(d);
        }
    }
}

public sealed record AuditRow(long Id, string ProjectId, string Project, string Mode, string When, string Status, string Summary)
{
    public string Header => $"{Mode} · {Status}";
}

public sealed record FindingRow(string Priority, string Class, string Category, string Title, string Local, string Evidence, string Status);

public sealed record JobRow(long Id, string Primary, string Secondary, string Meta, string Tone, bool Cancellable);

public sealed partial class AuditsViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Audits");
    public override string Subtitle => Loc.T("Findings from the latest audit of each project.");

    public static string StatusLabel(string status) => status switch
    {
        "succeeded" => Loc.T("finished"),
        "failed" => Loc.T("failed"),
        "running" => Loc.T("in progress"),
        "cancelled" => Loc.T("cancelled"),
        _ => status,
    };

    // Engine summaries list every class, including empty ones ("0 auto-fix, 5 backlog, 0 approval").
    public static string WithoutZeroCounts(string summary) => ZeroCount().Replace(summary, "").Replace(":, ", ": ").TrimEnd(',', ' ', ':');

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[:,] )0 [^,;]+(, )?|, 0 [^,;]+(?=;|$)")]
    private static partial System.Text.RegularExpressions.Regex ZeroCount();

    public static string CategoryLabel(AuditCategory category) => category switch
    {
        AuditCategory.Security => Loc.T("security"),
        AuditCategory.Quality => Loc.T("quality"),
        AuditCategory.Performance => Loc.T("performance"),
        AuditCategory.Tests => Loc.T("tests"),
        AuditCategory.Dependencies => Loc.T("dependencies"),
        AuditCategory.UiUx => "UI/UX",
        AuditCategory.Accessibility => Loc.T("accessibility"),
        AuditCategory.Architecture => Loc.T("architecture"),
        AuditCategory.Infrastructure => Loc.T("infrastructure"),
        AuditCategory.Documentation => Loc.T("documentation"),
        AuditCategory.Ai => "IA",
        _ => category.ToString(),
    };

    public static string JobLabel(JobKind kind) => kind switch
    {
        JobKind.ProjectAuditIncremental => Loc.T("Incremental audit"),
        JobKind.ProjectAuditDeep => Loc.T("Full audit"),
        JobKind.FrameworkAudit => Loc.T("Framework audit"),
        JobKind.SyncAll or JobKind.SyncCheck => Loc.T("Sync run"),
        JobKind.UsageIngest => Loc.T("Usage reading"),
        JobKind.Release => "Release",
        JobKind.Maintenance => Loc.T("Maintenance"),
        JobKind.EfficiencySnapshot => Loc.T("Efficiency snapshot"),
        _ => kind.ToString(),
    };

    private static string JobStateLabel(JobState state) => state switch
    {
        JobState.Queued => Loc.T("queued"),
        JobState.Running => Loc.T("in progress"),
        JobState.Succeeded => Loc.T("finished"),
        JobState.Failed => Loc.T("failed"),
        JobState.Deferred => Loc.T("deferred (machine busy)"),
        JobState.Cancelled => Loc.T("cancelled"),
        _ => state.ToString(),
    };

    public ObservableCollection<AuditRow> Runs { get; } = [];
    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<ProjectOption> ProjectOptions { get; } = [];
    public ObservableCollection<JobRow> Jobs { get; } = [];

    [ObservableProperty]
    private ProjectOption? selectedProject;

    [ObservableProperty]
    private bool hasJobs;

    [ObservableProperty]
    private bool hasFindings;

    [ObservableProperty]
    private bool hasRuns;

    partial void OnSelectedProjectChanged(ProjectOption? value) => Project = value?.Id;
    public ObservableCollection<string> Comparison { get; } = [];
    public string[] Modes { get; } = ["incremental", "deep"];

    [ObservableProperty]
    private JobRow? selectedJob;

    [ObservableProperty]
    private string? comparisonTitle;

    [RelayCommand]
    private Task CancelJobAsync() => RunAsync(async () =>
    {
        if (SelectedJob is not { Cancellable: true } job)
        {
            return Loc.T("Select a queued or running task.");
        }
        var response = await AIEngineTools.Infrastructure.WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Cancel, JobId: job.Id), TimeSpan.FromSeconds(3), CancellationToken.None);
        var ok = response?.Ok ?? await Hub.Store.CancelAsync(job.Id, CancellationToken.None);
        await LoadAsync();
        return Loc.F(ok ? "Task #{0} cancelled." : "Task #{0} already finished.", job.Id);
    });

    [RelayCommand]
    private Task RetryRunAsync() => RunAsync(async () =>
    {
        if (SelectedRun is not { } row || await Hub.Store.GetAuditRunAsync(row.Id, CancellationToken.None) is not { } run)
        {
            return Loc.T("Select a run.");
        }
        var message = await EnqueueAsync(Hub, AuditComparison.RetryKindOf(run), run.ProjectId, $"retry of audit #{run.Id}");
        await LoadAsync();
        return message;
    });

    [RelayCommand]
    private Task CompareRunAsync() => RunAsync(async () =>
    {
        Comparison.Clear();
        ComparisonTitle = null;
        if (SelectedRun is not { } row)
        {
            return Loc.T("Select a run.");
        }
        var previous = (await Hub.Store.GetAuditRunsAsync(row.ProjectId, 50, CancellationToken.None))
            .FirstOrDefault(r => r.Id < row.Id && r.Status == "succeeded");
        if (previous is null)
        {
            return Loc.T("There is no earlier finished run for this project.");
        }
        var cmp = await AuditComparison.CompareAsync(Hub.Store, row.ProjectId, previous.Id, row.Id, CancellationToken.None);
        if (cmp is null)
        {
            return Loc.T("Comparison unavailable.");
        }
        ComparisonTitle = Loc.F("#{0} → #{1}: +{2} new, −{3} resolved, {4} kept", cmp.Older.Id, cmp.Newer.Id, cmp.Added.Count, cmp.Resolved.Count, cmp.Kept.Count);
        foreach (var f in cmp.Added)
        {
            Comparison.Add($"+ {f.Priority} {f.Title}");
        }
        foreach (var f in cmp.Resolved)
        {
            Comparison.Add($"− {f.Priority} {f.Title}");
        }
        return ComparisonTitle;
    });

    [ObservableProperty]
    private string? project;

    [ObservableProperty]
    private string mode = "incremental";

    [ObservableProperty]
    private AuditRow? selectedRun;

    protected override async Task LoadAsync()
    {
        var projects = await LoadProjectsAsync();
        var runs = await Hub.Store.GetAuditRunsAsync(null, 50, CancellationToken.None);
        var jobs = (await Hub.Store.GetJobsAsync(15, CancellationToken.None)).Where(j => j.Kind is JobKind.ProjectAuditDeep or JobKind.ProjectAuditIncremental or JobKind.FrameworkAudit).ToList();
        var keep = Project;
        ProjectOptions.Clear();
        foreach (var p in projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            ProjectOptions.Add(new ProjectOption(p.Id, p.Name));
        }
        keep ??= runs.FirstOrDefault()?.ProjectId;
        SelectedProject = ProjectOptions.FirstOrDefault(o => o.Id == keep) ?? ProjectOptions.FirstOrDefault();
        Runs.Clear();
        foreach (var r in runs)
        {
            Runs.Add(new AuditRow(r.Id, r.ProjectId, NameOf(r.ProjectId), r.Mode, Loc.When(r.StartedAt), StatusLabel(r.Status), WithoutZeroCounts(r.Summary ?? "")));
        }
        Jobs.Clear();
        foreach (var j in jobs)
        {
            Jobs.Add(new JobRow(j.Id, JobLabel(j.Kind) + (j.ProjectId is null ? "" : " · " + NameOf(j.ProjectId)), JobStateLabel(j.State) + (j.Attempts > 1 ? " · " + Loc.F("attempt {0}", j.Attempts) : ""),
                j.Message ?? "", j.State == JobState.Failed ? "error" : "", j.State is JobState.Queued or JobState.Running or JobState.Deferred));
        }
        HasJobs = Jobs.Count > 0;
        HasRuns = Runs.Count > 0;
        await LoadFindingsAsync();
    }

    partial void OnProjectChanged(string? value) => _ = LoadFindingsAsync();

    private async Task LoadFindingsAsync()
    {
        var project = Project;
        IReadOnlyList<StoredFinding> found = project is null ? [] : await Hub.Store.GetLatestFindingsAsync(project, CancellationToken.None);
        if (project != Project)
        {
            return;
        }
        Findings.Clear();
        foreach (var f in found.OrderBy(f => f.Finding.Priority))
        {
            Findings.Add(new FindingRow(f.Finding.Priority, f.Finding.Class switch { FindingClass.AutoFix => Loc.T("auto-fix"), FindingClass.Authorization => Loc.T("needs approval"), _ => "" },
                CategoryLabel(f.Finding.Category), f.Finding.Title, f.Finding.Local, f.Finding.Evidence, f.Status));
        }
        HasFindings = Findings.Count > 0;
    }

    [RelayCommand]
    private Task RunSelectedAsync() => RunAsync(() => EnqueueAsync(Hub, Mode == "deep" ? JobKind.ProjectAuditDeep : JobKind.ProjectAuditIncremental, Project, "manual (Audits)"));

    [RelayCommand]
    private Task RunAllAsync() => RunAsync(() => EnqueueAsync(Hub, Mode == "deep" ? JobKind.ProjectAuditDeep : JobKind.ProjectAuditIncremental, null, "manual (all)"));

    [RelayCommand]
    private Task RunFrameworkAsync() => RunAsync(() => EnqueueAsync(Hub, JobKind.FrameworkAudit, null, "manual (framework)"));

    [RelayCommand]
    private Task RunHereAsync() => RunAsync(async () =>
    {
        if (Project is null)
        {
            return Loc.T("Select a project.");
        }
        var report = await Hub.Audits.AuditAsync(Hub.Registry.Get(Project), new AuditOptions(Mode), CancellationToken.None);
        await LoadAsync();
        return Loc.F("{0}, health {1}, {2}s", Loc.N(report.Findings.Count, "1 finding", "{0} findings"), report.Health.Display, report.Duration.TotalSeconds.ToString("0.0", Loc.Culture));
    });
}

public sealed record PendingRow(string Project, string Id, string Priority, string Category, string Title, string Local, string Problem, string Evidence, string Status, bool IsOpen, string File);

public sealed partial class PendingViewModel(HubApp hub) : PageViewModel(hub)
{
    private List<PendingRow> all = [];

    public override string Title => Loc.T("Pending");
    public override string Subtitle => Loc.T("Read from the PENDING.md of each project.");

    public ObservableCollection<PendingRow> Rows { get; } = [];
    public ObservableCollection<string> ProjectFilter { get; } = [];
    public string[] Priorities { get; } = [Loc.T("all priorities"), "P1", "P2", "P3", "P4"];

    [ObservableProperty]
    private string? projectSelected;

    [ObservableProperty]
    private string prioritySelected = Loc.T("all priorities");

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    private bool includeResolved;

    [ObservableProperty]
    private PendingRow? selected;

    [ObservableProperty]
    private string evidence = "";

    [ObservableProperty]
    private bool hasRows;

    [ObservableProperty]
    private bool canResolve;

    partial void OnSelectedChanged(PendingRow? value) => CanResolve = value is { IsOpen: true };

    protected override async Task LoadAsync()
    {
        await LoadProjectsAsync();
        var index = await Task.Run(() => Hub.Pending.Index(includeResolved: true));
        all = index.Select(i => new PendingRow(NameOf(i.ProjectId), i.Item.Id, i.Item.Priority, i.Item.Category is { } c ? Enum.TryParse<AuditCategory>(c, true, out var cat) ? AuditsViewModel.CategoryLabel(cat) : c : Loc.T("no category"), i.Item.Title, i.Item.Local ?? "", i.Item.Problem,
            i.Item.Evidence, i.Item.IsOpen ? Loc.T("open") : Loc.T("resolved"), i.Item.IsOpen, i.File)).ToList();
        var keep = ProjectSelected;
        string[] options = [AllProjects, .. all.Select(r => r.Project).Distinct().Order(StringComparer.OrdinalIgnoreCase)];
        if (!options.SequenceEqual(ProjectFilter))
        {
            ProjectFilter.Clear();
            foreach (var o in options)
            {
                ProjectFilter.Add(o);
            }
        }
        ProjectSelected = keep is not null && ProjectFilter.Contains(keep) ? keep : AllProjects;
        PrioritySelected ??= Priorities[0];
        Apply();
    }

    partial void OnProjectSelectedChanged(string? value) => Apply();

    private static readonly string AllProjects = Loc.T("all projects");
    partial void OnPrioritySelectedChanged(string value) => Apply();
    partial void OnSearchChanged(string value) => Apply();
    partial void OnIncludeResolvedChanged(bool value) => Apply();

    private void Apply()
    {
        Rows.Clear();
        foreach (var r in all.Where(r => (IncludeResolved || r.IsOpen)
                     && (ProjectSelected is null || ProjectSelected == AllProjects || r.Project == ProjectSelected)
                     && (PrioritySelected is null || PrioritySelected == Priorities[0] || r.Priority == PrioritySelected)
                     && (Search.Length == 0 || r.Title.Contains(Search, StringComparison.OrdinalIgnoreCase) || r.Problem.Contains(Search, StringComparison.OrdinalIgnoreCase)))
                 .OrderBy(r => r.Priority).ThenBy(r => r.Project, StringComparer.Ordinal))
        {
            Rows.Add(r);
        }
        HasRows = Rows.Count > 0;
        if (Selected is null || !Rows.Contains(Selected))
        {
            Selected = Rows.FirstOrDefault();
        }
    }

    [RelayCommand]
    private Task ResolveAsync() => RunAsync(async () =>
    {
        if (Selected is not { IsOpen: true } row)
        {
            return Loc.T("Select an open item.");
        }
        if (string.IsNullOrWhiteSpace(Evidence))
        {
            return Loc.T("Enter the validation evidence (test, command or commit).");
        }
        await Task.Run(() => PendingService.ResolveInFile(row.File, row.Id, Evidence, DateOnly.FromDateTime(DateTime.Now)));
        Evidence = "";
        await LoadAsync();
        return Loc.F("{0} resolved.", row.Id);
    });

    [RelayCommand]
    private void AskClaude()
    {
        if (Selected is { } row)
        {
            Shell.OpenClaude(Path.GetDirectoryName(row.File)!, $"/engineering-core:resolve-pending {row.Id}");
        }
    }

    [RelayCommand]
    private void OpenFile()
    {
        if (Selected is { } row)
        {
            Shell.OpenFile(row.File);
        }
    }
}

public sealed record AuthorizationRow(string Id, string Summary, string Category, string Project, string Created, string Expires, string Status, string Tone);

public sealed partial class AuthorizationsViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Approvals");
    public override string Subtitle => Loc.T("Critical actions the guard blocked. To release one, reply APPROVE in the Claude Code session that asked; it works once, for 15 minutes.");

    public ObservableCollection<AuthorizationRow> Rows { get; } = [];
    public ObservableCollection<FindingRow> AuditAuthorizations { get; } = [];

    [ObservableProperty]
    private bool isEmpty;

    [ObservableProperty]
    private bool hasRequests;

    [ObservableProperty]
    private bool hasAuditAuthorizations;

    private static string StatusLabel(string status) => status switch
    {
        "waiting for APPROVE in the session" => Loc.T("waiting for APPROVE in the session"),
        "expired" => Loc.T("expired"),
        "approved and used" => Loc.T("approved and used"),
        "approved, waiting to run" => Loc.T("approved, waiting to run"),
        "approval expired unused" => Loc.T("approval expired unused"),
        _ => status,
    };

    protected override async Task LoadAsync()
    {
        await LoadProjectsAsync();
        Rows.Clear();
        foreach (var a in await Task.Run(() => Hub.Authorizations.List()))
        {
            Rows.Add(new AuthorizationRow(a.Id, a.Summary, a.Category, a.Project is null ? "—" : NameOf(a.Project), Loc.When(a.CreatedAt),
                Loc.When(a.ExpiresAt), StatusLabel(a.Status), a.Status.StartsWith("waiting", StringComparison.Ordinal) ? "attention" : ""));
        }
        AuditAuthorizations.Clear();
        foreach (var p in await Task.Run(() => Hub.Registry.List()))
        {
            foreach (var f in (await Hub.Store.GetLatestFindingsAsync(p.Id, CancellationToken.None)).Where(f => f.Finding.Class == FindingClass.Authorization))
            {
                AuditAuthorizations.Add(new FindingRow(f.Finding.Priority, Loc.T("needs approval"), p.Name, f.Finding.Title, f.Finding.Local, f.Finding.Fix ?? f.Finding.Evidence, f.Status));
            }
        }
        HasRequests = Rows.Count > 0;
        HasAuditAuthorizations = AuditAuthorizations.Count > 0;
        IsEmpty = !HasRequests && !HasAuditAuthorizations;
    }
}
