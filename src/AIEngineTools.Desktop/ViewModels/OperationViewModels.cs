using System.Collections.ObjectModel;
using System.Globalization;
using AIEngineTools.Application;
using AIEngineTools.Application.Sync;
using AIEngineTools.Contracts;
using AIEngineTools.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AIEngineTools.Desktop.ViewModels;

public sealed partial class UsageViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Usage");
    public override string Subtitle => Loc.T("Tokens read from local Claude Code logs, and what the machine is using now.");

    public ObservableCollection<Kpi> Tokens { get; } = [];
    public ObservableCollection<LineItem> ByProject { get; } = [];
    public ObservableCollection<LineItem> ByModel { get; } = [];
    public ObservableCollection<Kpi> Machine { get; } = [];
    public ObservableCollection<LineItem> Processes { get; } = [];
    public ObservableCollection<LineItem> Durations { get; } = [];
    public ObservableCollection<Kpi> Efficiency { get; } = [];
    public ObservableCollection<LineItem> EfficiencyStart { get; } = [];
    public ObservableCollection<LineItem> EfficiencyFindings { get; } = [];

    [ObservableProperty]
    private string costBasis = "";

    [ObservableProperty]
    private string efficiencyBasis = "";

    [ObservableProperty]
    private int days = 30;

    [ObservableProperty]
    private bool hasUsage;

    [ObservableProperty]
    private bool hasEfficiency;

    [ObservableProperty]
    private bool hasDurations;

    protected override async Task LoadAsync()
    {
        var s = await Hub.Usage.SummaryAsync(DateTimeOffset.Now.AddDays(-Days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Hub.Settings, CancellationToken.None);
        await LoadProjectsAsync();
        Tokens.Clear();
        HasUsage = s.Messages > 0;
        if (HasUsage)
        {
            Tokens.Add(new Kpi(Loc.T("Input"), OverviewViewModel.Compact(s.Input), Loc.T("tokens")));
            Tokens.Add(new Kpi(Loc.T("Output"), OverviewViewModel.Compact(s.Output), Loc.T("tokens")));
            Tokens.Add(new Kpi(Loc.T("Cache read"), OverviewViewModel.Compact(s.CacheRead), Loc.T("tokens")));
            Tokens.Add(new Kpi(Loc.T("Cache write"), OverviewViewModel.Compact(s.CacheWrite), Loc.T("tokens")));
            Tokens.Add(new Kpi(Loc.T("Sessions"), s.Sessions.ToString(CultureInfo.InvariantCulture), Loc.N(s.Messages, "1 response", "{0} responses")));
            if (s.TheoreticalCostUsd is { } c)
            {
                Tokens.Add(new Kpi(Loc.T("Theoretical cost"), c.ToString("0.00", CultureInfo.InvariantCulture) + " USD", Hub.Settings.Billing == "subscription" ? Loc.T("subscription: not an actual charge") : Loc.T("API pricing")));
            }
        }
        CostBasis = HasUsage ? s.CostBasis : "";
        ByProject.Clear();
        foreach (var g in s.ByProject.Take(12))
        {
            ByProject.Add(new LineItem(NameOf(g.Key), Loc.F("input {0} · output {1} · cache {2}", OverviewViewModel.Compact(g.Input), OverviewViewModel.Compact(g.Output), OverviewViewModel.Compact(g.CacheRead)), Sessions(g.Sessions)));
        }
        ByModel.Clear();
        foreach (var g in s.ByModel)
        {
            ByModel.Add(new LineItem(g.Key, Loc.F("input {0} · output {1}", OverviewViewModel.Compact(g.Input), OverviewViewModel.Compact(g.Output)), Loc.N(g.Messages, "1 response", "{0} responses")));
        }
        var snap = await Hub.Monitor.SnapshotAsync(CancellationToken.None);
        Machine.Clear();
        Machine.Add(new Kpi("CPU", snap.CpuPercent is { } cpu ? $"{cpu:0}%" : NotMeasured, Loc.T("250 ms sample"), snap.CpuPercent is not null));
        Machine.Add(new Kpi(Loc.T("Free RAM"), snap.RamFreeMb is { } f && snap.RamTotalMb is { } t ? $"{f / 1024.0:0.0} / {t / 1024.0:0} GB" : NotMeasured, Loc.T("physical memory"), snap.RamFreeMb is not null));
        Machine.Add(new Kpi("GPU", snap.GpuPercent is { } g2 ? $"{g2:0}%" : NotMeasured, snap.GpuPercent is null ? Loc.T("nvidia-smi not available") : "nvidia-smi", snap.GpuPercent is not null));
        Machine.Add(new Kpi("VRAM", snap.VramUsedMb is { } vu && snap.VramTotalMb is { } vt ? $"{vu / 1024.0:0.0} / {vt / 1024.0:0} GB" : NotMeasured, Loc.T("used / total"), snap.VramUsedMb is not null));
        Machine.Add(new Kpi(Loc.T("Free disk"), snap.DiskFreeGb is { } d ? $"{d} GB" : NotMeasured, Loc.T("data drive"), snap.DiskFreeGb is not null));
        Processes.Clear();
        foreach (var p in snap.Processes.Take(12))
        {
            Processes.Add(new LineItem(p.Name, $"pid {p.Pid}", $"{p.WorkingSetMb} MB"));
        }
        var finished = (await Hub.Store.GetAuditRunsAsync(null, 30, CancellationToken.None)).Where(r => r.FinishedAt is not null).Take(10).ToList();
        Durations.Clear();
        foreach (var r in finished)
        {
            Durations.Add(new LineItem($"{NameOf(r.ProjectId)} · {r.Mode}", $"{(r.FinishedAt!.Value - r.StartedAt).TotalSeconds:0.0} s", Loc.When(r.StartedAt)));
        }
        HasDurations = Durations.Count > 0;
        HasProcesses = Processes.Count > 0;
        LoadEfficiency();
    }

    private static string NotMeasured => Loc.T("not measured");

    private static string Sessions(int count) => Loc.N(count, "1 session", "{0} sessions");

    private static string Day(string isoDate) => DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Loc.Day(new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue))) : isoDate;

    [ObservableProperty]
    private bool hasProcesses;

    private void LoadEfficiency()
    {
        var snapshots = Hub.Efficiency.List();
        Efficiency.Clear();
        EfficiencyStart.Clear();
        EfficiencyFindings.Clear();
        HasEfficiency = snapshots.Count > 0;
        if (snapshots.Count == 0)
        {
            EfficiencyBasis = "";
            return;
        }
        var (baseline, current) = (snapshots[0], snapshots[^1]);
        string Tok(long? v) => v is { } x ? OverviewViewModel.Compact(x) : NotMeasured;
        string Versus(long? b, long? c) => snapshots.Count < 2 ? Loc.F("baseline {0}", Loc.Day(baseline.At)) : b is > 0 && c is { } now ? Loc.F("baseline {0} ({1:+0;-0;0}%)", Tok(b), (now - b.Value) * 100.0 / b.Value) : Loc.T("baseline not measured");
        var kpis = new[]
        {
            new Kpi(Loc.T("Initial context p50"), Tok(current.InitialPromptP50), Versus(baseline.InitialPromptP50, current.InitialPromptP50), current.InitialPromptP50 is not null),
            new Kpi(Loc.T("Prompt per request"), Tok(current.PromptPerRequestAvg), Versus(baseline.PromptPerRequestAvg, current.PromptPerRequestAvg), current.PromptPerRequestAvg is not null),
            new Kpi(Loc.T("Sessions measured"), current.Sessions.ToString(CultureInfo.InvariantCulture), Loc.F("+{0} subagents since {1}", current.Subagents, Day(current.Since))),
            new Kpi(Loc.T("Tool errors"), current.ToolErrorRate is { } e ? e.ToString("P1", Loc.Culture) : "", Loc.F("{0}/{1} calls", current.ToolErrors, current.ToolCalls), current.ToolErrorRate is not null),
            new Kpi(Loc.T("Skills used"), $"{current.SkillsUsed.Count}/{current.SkillsListed}", Loc.T("distinct / listed"), current.SkillsListed > 0),
        };
        foreach (var k in kpis.Where(k => k.Measured))
        {
            Efficiency.Add(k);
        }
        foreach (var c in current.StartContext.Take(8))
        {
            EfficiencyStart.Add(new LineItem(c.Name, $"≈ {OverviewViewModel.Compact(c.TokensEstimate)} tok", Sessions(c.Sessions)));
        }
        foreach (var m in current.Mcp.Where(m => m.TokensEstimate >= 100).Take(8))
        {
            EfficiencyStart.Add(new LineItem($"MCP {m.Server}", $"≈ {OverviewViewModel.Compact(m.TokensEstimate)} tok", Loc.N(m.Calls, "1 call", "{0} calls")));
        }
        foreach (var c in current.ToolErrorCauses?.Take(5) ?? [])
        {
            EfficiencyFindings.Add(new LineItem(Loc.F("error · {0}", c.Name), Loc.N(c.Count, "1 occurrence", "{0} occurrences"), ""));
        }
        foreach (var f in current.Findings)
        {
            EfficiencyFindings.Add(new LineItem($"{f.Priority} · {f.Title}", f.Evidence, ""));
        }
        EfficiencyBasis = Loc.F("Measured {0} · {1}", Loc.When(current.At), current.Scope);
    }

    [RelayCommand]
    private Task MeasureEfficiencyAsync() => RunAsync(async () =>
    {
        var snapshot = await Task.Run(() => Hub.Efficiency.Analyze(DateTimeOffset.Now.AddDays(-7), null, CancellationToken.None));
        Hub.Efficiency.Save(snapshot);
        LoadEfficiency();
        return Loc.F("{0} measured, {1}", Sessions(snapshot.Sessions), Loc.N(snapshot.Findings.Count, "1 finding", "{0} findings"));
    });

    [RelayCommand]
    private Task IngestAsync() => RunAsync(async () =>
    {
        var r = await Hub.Usage.IngestAsync(CancellationToken.None);
        await LoadAsync();
        return Loc.F("{0} read, {1} with usage recorded", Loc.N(r.Files, "1 log", "{0} logs"), Loc.N(r.Messages, "1 response", "{0} responses"));
    });
}

public sealed record ActivityRow(string When, string Kind, string Project, string Title, string Level, string Tone)
{
    public string Meta => Project.Length == 0 ? Kind : $"{Kind} · {Project}";
}

public sealed record Choice(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class ActivitiesViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Activity");
    public override string Subtitle => "";

    private static readonly string[] KindCodes = ["sync", "audit", "autofix", "release", "rollback", "job", "worker", "scheduler", "learning", "registry", "config", "authorization"];

    public static string KindLabel(string kind) => kind switch
    {
        "sync" => Loc.T("sync"),
        "audit" => Loc.T("audit"),
        "autofix" => Loc.T("auto-fix"),
        "job" => Loc.T("task"),
        "scheduler" => Loc.T("schedule"),
        "learning" => Loc.T("learning"),
        "registry" => Loc.T("registry"),
        "config" => Loc.T("settings"),
        "authorization" => Loc.T("approval"),
        _ => kind,
    };

    public static string Humanize(string title)
    {
        foreach (var kind in Enum.GetValues<JobKind>())
        {
            var name = kind.ToString();
            if (title.StartsWith(name, StringComparison.Ordinal) && (title.Length == name.Length || !char.IsLetter(title[name.Length])))
            {
                return AuditsViewModel.JobLabel(kind) + title[name.Length..];
            }
        }
        return AuditsViewModel.WithoutZeroCounts(title);
    }

    public ObservableCollection<ActivityRow> Rows { get; } = [];
    public Choice[] Kinds { get; } = [new("", Loc.T("all types")), .. KindCodes.Select(k => new Choice(k, KindLabel(k)))];

    [ObservableProperty]
    private Choice? kind;

    [ObservableProperty]
    private string search = "";

    protected override async Task LoadAsync()
    {
        await LoadProjectsAsync();
        Kind ??= Kinds[0];
        var activities = await Hub.Store.GetActivitiesAsync(300, Kind.Value.Length == 0 ? null : Kind.Value, null, Search.Length == 0 ? null : Search, CancellationToken.None);
        Rows.Clear();
        foreach (var a in activities)
        {
            Rows.Add(new ActivityRow(Loc.When(a.At), KindLabel(a.Kind), a.ProjectId is null ? "" : NameOf(a.ProjectId), Humanize(a.Title), a.Level, a.Level == "error" ? "error" : a.Level == "warning" ? "attention" : ""));
        }
    }

    partial void OnKindChanged(Choice? value) => _ = RefreshAsync();
    partial void OnSearchChanged(string value) => _ = RefreshAsync();
}

public sealed record ScheduleRow(string Name, string LastRun, string Next, string Result);

public sealed partial class SettingsViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Settings");
    public override string Subtitle => Loc.T("Apply to the app, the worker and the CLI.");

    public string[] Modes { get; } = ["auto", "fast", "deep", "audit"];
    public string[] Channels { get; } = ["stable", "preview", "development"];
    public string[] Billings { get; } = ["subscription", "api"];
    public Choice[] Themes { get; } = [new("Dark", Loc.T("Dark")), new("Light", Loc.T("Light"))];
    public Choice[] Languages { get; } = [.. Loc.Languages.Select(l => new Choice(l.Code, l.Name))];

    // Raised after the language is saved; the app rebuilds the window so every view picks up the new text.
    public static event Action? LanguageChanged;
    public ObservableCollection<ScheduleRow> ScheduleRows { get; } = [];
    public ObservableCollection<LineItem> Doctor { get; } = [];

    [ObservableProperty] private string mode = "auto";
    [ObservableProperty] private string channel = "stable";
    [ObservableProperty] private decimal maxJobs = 1;
    [ObservableProperty] private decimal maxCpu = 80;
    [ObservableProperty] private decimal minFreeRam = 12;
    [ObservableProperty] private decimal maxGpu = 70;
    [ObservableProperty] private bool aiAudits;
    [ObservableProperty] private decimal aiBudget;
    [ObservableProperty] private string billing = "subscription";
    [ObservableProperty] private bool notifications = true;
    [ObservableProperty] private bool startWithWindows;
    [ObservableProperty] private bool minimizeToTray = true;
    [ObservableProperty] private decimal retention = 90;
    [ObservableProperty] private decimal backupsToKeep = 7;
    [ObservableProperty] private bool schedulesPaused;
    [ObservableProperty] private string healthWeights = "";
    [ObservableProperty] private string backupInfo = "";
    [ObservableProperty] private Choice? theme;
    [ObservableProperty] private Choice? language;
    [ObservableProperty] private string schedules = "";
    [ObservableProperty] private string discoveryRoots = "";
    [ObservableProperty] private string bootstrapPreview = "";
    [ObservableProperty] private string releaseInfo = "";

    protected override async Task LoadAsync()
    {
        var s = HubSettings.Load(Hub.Paths);
        Mode = s.Mode;
        Channel = s.DefaultChannel;
        MaxJobs = s.MaxConcurrentJobs;
        MaxCpu = (decimal)s.MaxCpuPercent;
        MinFreeRam = (decimal)s.MinFreeRamPercent;
        MaxGpu = (decimal)s.MaxGpuPercent;
        AiAudits = s.AiAuditsEnabled;
        AiBudget = (decimal)s.MonthlyAiBudgetUsd;
        Billing = s.Billing;
        Notifications = s.Notifications;
        StartWithWindows = OperatingSystem.IsWindows() && Infrastructure.StartWithWindows.IsEnabled("AIEngineTools.Worker");
        MinimizeToTray = s.MinimizeToTray;
        Retention = s.RetentionDays;
        BackupsToKeep = s.BackupsToKeep;
        SchedulesPaused = s.SchedulesPaused;
        HealthWeights = string.Join('\n', Core.Audit.HealthScore.WithOverrides(s.HealthWeights).Select(kv => $"{kv.Key} = {kv.Value.ToString(CultureInfo.InvariantCulture)}"));
        var backups = Hub.Maintenance.ListBackups();
        BackupInfo = backups.Count == 0 ? Loc.T("No backups yet") : Loc.F("{0}; latest {1} ({2} KB)", Loc.N(backups.Count, "1 backup", "{0} backups"), Loc.When(backups[0].LastWriteTime), backups[0].Length / 1024);
        Theme = Themes.FirstOrDefault(t => t.Value == s.Theme) ?? Themes[0];
        Language = Languages.FirstOrDefault(l => l.Value == Loc.Language) ?? Languages[0];
        Schedules = string.Join('\n', s.Schedules.Select(kv => $"{kv.Key} = {kv.Value}"));
        DiscoveryRoots = string.Join('\n', s.DiscoveryRoots);
        var schedules = await Hub.Scheduler.ViewAsync(CancellationToken.None);
        var checks = (await Hub.Doctor.RunAsync(CancellationToken.None)).ToList();
        if (s.Notifications)
        {
            var (toastStatus, toastDetail) = Infrastructure.WindowsNotifier.Diagnose();
            checks.Add(new DoctorCheck("notifications", toastStatus, toastDetail));
        }
        ScheduleRows.Clear();
        foreach (var v in schedules)
        {
            ScheduleRows.Add(new ScheduleRow(v.Name, v.LastRun is { } last ? Loc.F("last {0}", Loc.When(last)) : Loc.T("never ran"), Loc.F("next {0}", Loc.When(v.Next)), v.Error ?? v.LastResult ?? ""));
        }
        var channels = Hub.Releases.LoadChannels();
        var releases = Hub.Releases.ListReleases();
        ReleaseInfo = Loc.F("stable {0} · preview {1} · {2}", channels.Stable ?? "—", channels.Preview ?? "—", Loc.N(releases.Count, "1 release published", "{0} releases published"));
        Doctor.Clear();
        foreach (var c in checks.Where(c => c.Status != "OK").OrderBy(c => c.Status == "FAIL" ? 0 : 1))
        {
            Doctor.Add(new LineItem(c.Area, c.Detail, c.Status, c.Status == "FAIL" ? "error" : "attention"));
        }
        if (checks.Count(c => c.Status == "OK") is > 0 and var ok)
        {
            Doctor.Add(new LineItem(Loc.F("{0} other checks", ok), string.Join(", ", checks.Where(c => c.Status == "OK").Select(c => c.Area)), "OK", "success"));
        }
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        var s = HubSettings.Load(Hub.Paths);
        var schedules = new Dictionary<string, string>();
        foreach (var line in Schedules.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                return Loc.F("Invalid schedule: {0}", line);
            }
            Core.Scheduling.Schedule.Parse(parts[1]);
            schedules[parts[0]] = parts[1];
        }
        s.Mode = Mode;
        s.DefaultChannel = Channel;
        s.MaxConcurrentJobs = (int)MaxJobs;
        s.MaxCpuPercent = (double)MaxCpu;
        s.MinFreeRamPercent = (double)MinFreeRam;
        s.MaxGpuPercent = (double)MaxGpu;
        s.AiAuditsEnabled = AiAudits;
        s.MonthlyAiBudgetUsd = (double)AiBudget;
        s.Billing = Billing;
        s.Notifications = Notifications;
        s.MinimizeToTray = MinimizeToTray;
        s.RetentionDays = (int)Retention;
        s.BackupsToKeep = (int)BackupsToKeep;
        s.SchedulesPaused = SchedulesPaused;
        var weights = new Dictionary<string, double>();
        foreach (var line in HealthWeights.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !Enum.TryParse<Core.Audit.AuditCategory>(parts[0], true, out _) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) || w < 0)
            {
                return Loc.F("Invalid weight: {0} (use Category = number ≥ 0)", line);
            }
            weights[parts[0]] = w;
        }
        s.HealthWeights = weights;
        s.Theme = Theme?.Value ?? "Dark";
        s.Schedules = schedules;
        s.DiscoveryRoots = [.. DiscoveryRoots.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        s.Save(Hub.Paths);
        if (OperatingSystem.IsWindows())
        {
            var worker = Services.WorkerControl.WorkerExecutable();
            Infrastructure.StartWithWindows.Set("AIEngineTools.Worker", StartWithWindows && worker is not null ? $"\"{worker}\"" : null);
        }
        if (Avalonia.Application.Current is { } app)
        {
            app.RequestedThemeVariant = s.Theme == "Light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        }
        if (Language is { } language && language.Value != Loc.Language)
        {
            new Localization.UiPreferences(language.Value).Save(Hub.Paths.DataDir);
            Loc.Use(language.Value);
            LanguageChanged?.Invoke();
        }
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "config", "settings saved (the worker applies them on its next start)"), CancellationToken.None);
        await LoadAsync();
        return Loc.T("Saved. Restart the worker to apply the schedule and limits.");
    });

    [RelayCommand]
    private Task PreviewBootstrapAsync() => RunAsync(async () =>
    {
        var r = await Task.Run(() => Hub.Bootstrapper.Apply(new BootstrapOptions(Channel, AutoMode: Mode == "auto", DryRun: true)));
        BootstrapPreview = (r.Changed.Count == 0 ? Loc.T("Already applied.") : Loc.T("Would change:") + "\n" + string.Join('\n', r.Changed)) + string.Join("", r.Notes.Select(n => "\n" + Loc.F("note: {0}", n)));
        return Loc.T("Dry run finished; nothing was changed.");
    });

    [RelayCommand]
    private Task ApplyBootstrapAsync() => RunAsync(async () =>
    {
        var aet = Path.Combine(AppContext.BaseDirectory, "aet.exe");
        var r = await Task.Run(() => Hub.Bootstrapper.Apply(new BootstrapOptions(Channel, AutoMode: Mode == "auto", AetPath: File.Exists(aet) ? aet : null)));
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "config", $"Claude Code integration applied (backup {r.BackupId ?? "-"})"), CancellationToken.None);
        BootstrapPreview = r.Changed.Count == 0 ? Loc.T("Nothing changed.") : Loc.F("Applied; backup {0}. New Claude Code sessions use the framework; open sessions stay as they are.", r.BackupId);
        return Loc.T("Integration applied.");
    });

    [RelayCommand]
    private Task PromoteAsync() => RunAsync(async () =>
    {
        var preview = Hub.Releases.LoadChannels().Preview;
        if (preview is null)
        {
            return Loc.T("No release in preview.");
        }
        var r = await Task.Run(() => Hub.Releases.Promote(preview));
        var plugins = r.Ok ? Application.Sync.PluginCacheUpdater.Describe(await Hub.Plugins.UpdateAsync(CancellationToken.None)) : [];
        await LoadAsync();
        return string.Join("; ", [.. r.Messages, .. plugins]) + (r.Ok ? " — " + Loc.T("projects get it on their next sync") : "");
    });

    [RelayCommand]
    private Task RollbackAsync() => RunAsync(async () =>
    {
        var r = await Task.Run(() => Hub.Releases.Rollback());
        if (r.Ok)
        {
            Hub.Notices.Add("rollback", "Global rollback", r.Messages[0], "warning");
            Hub.Notices.Flush();
        }
        await LoadAsync();
        return string.Join("; ", r.Messages);
    });

    [RelayCommand]
    private Task RunMaintenanceAsync() => RunAsync(async () =>
    {
        var report = await Hub.Maintenance.RunAsync(CancellationToken.None);
        await LoadAsync();
        return report.Describe();
    });

    [RelayCommand]
    private Task BackupNowAsync() => RunAsync(async () =>
    {
        var path = await Hub.Maintenance.BackupAsync(null, CancellationToken.None);
        await LoadAsync();
        return Loc.F("Backup written to {0}", path);
    });

    [RelayCommand]
    private void OpenBackups() => Services.Shell.OpenFolder(Directory.CreateDirectory(Hub.Paths.Backups).FullName);

    [RelayCommand]
    private void OpenDataFolder() => Services.Shell.OpenFolder(Hub.Paths.DataDir);
}
