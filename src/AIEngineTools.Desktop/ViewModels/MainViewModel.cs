using System.Collections.ObjectModel;
using AIEngineTools.Application;
using AIEngineTools.Contracts;
using AIEngineTools.Desktop.Services;
using AIEngineTools.Infrastructure;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AIEngineTools.Desktop.ViewModels;

public abstract partial class PageViewModel(HubApp hub) : ObservableObject
{
    protected HubApp Hub { get; } = hub;

    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string? error;

    [ObservableProperty]
    private string? notice;

    public bool Loaded { get; private set; }

    public void MarkStale() => Loaded = false;

    public Func<Task<string?>>? PickFolder { get; set; }

    public bool HasSubtitle => Subtitle.Length > 0;

    // The page whose state (busy, error, notice, refresh) the shell shows; a page with tabs returns the open tab.
    public virtual PageViewModel Active => this;

    private Dictionary<string, string> names = new(StringComparer.Ordinal);

    protected async Task<IReadOnlyList<Application.Registry.RegisteredProject>> LoadProjectsAsync()
    {
        var list = await Task.Run(() => Hub.Registry.List());
        names = list.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        return list;
    }

    protected string NameOf(string? id) => id is null ? "" : names.TryGetValue(id, out var name) ? name : id;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            await LoadAsync();
            Loaded = true;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or FormatException or TimeoutException or ArgumentException)
        {
            Error = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task LoadAsync();

    protected async Task RunAsync(Func<Task<string>> action)
    {
        IsBusy = true;
        Error = null;
        Notice = null;
        try
        {
            Notice = await action();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or FormatException or TimeoutException or ArgumentException)
        {
            Error = e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected static async Task<string> EnqueueAsync(HubApp hub, JobKind kind, string? project, string reason)
    {
        await WorkerControl.EnsureRunningAsync(CancellationToken.None);
        var response = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, new JobRequest(kind, project, reason)), TimeSpan.FromSeconds(3), CancellationToken.None);
        if (response?.Ok == true)
        {
            return Loc.F("Task #{0} sent to the worker; follow it in Activity", response.JobId);
        }
        var id = await hub.Store.EnqueueAsync(new JobRequest(kind, project, reason), $"ui:{kind}:{project}:{DateTimeOffset.Now.Ticks}", null, CancellationToken.None);
        return Loc.F("Worker unavailable: task #{0} is waiting in the persistent queue", id);
    }
}

public sealed record ProjectOption(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record NavItem(string Key, string Title, Geometry Icon, PageViewModel Page)
{
    public override string ToString() => Title;
}

public sealed record TabItem(string Key, string Title, PageViewModel Page)
{
    public override string ToString() => Title;
}

// Skills, agents, rules, hooks, MCP servers and memory are one area of the app: one menu entry with tabs.
public sealed partial class FrameworkViewModel : PageViewModel
{
    public FrameworkViewModel(HubApp hub) : base(hub)
    {
        Tabs =
        [
            new("skills", Loc.T("Skills"), new ResourcesViewModel(hub, ResourceKindView.Skill)),
            new("agents", Loc.T("Agents"), new ResourcesViewModel(hub, ResourceKindView.Agent)),
            new("rules", Loc.T("Rules"), new ResourcesViewModel(hub, ResourceKindView.Rule)),
            new("hooks", Loc.T("Hooks"), new HooksViewModel(hub)),
            new("mcp", Loc.T("MCP servers"), new McpViewModel(hub)),
            new("memory", Loc.T("Memory"), new MemoryViewModel(hub)),
        ];
        selectedTab = Tabs[0];
    }

    public IReadOnlyList<TabItem> Tabs { get; }

    public override string Title => Loc.T("Framework");
    public override string Subtitle => SelectedTab.Page.Subtitle;
    public override PageViewModel Active => SelectedTab.Page;

    [ObservableProperty]
    private TabItem selectedTab;

    partial void OnSelectedTabChanged(TabItem value)
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HasSubtitle));
        OnPropertyChanged(nameof(Active));
        if (!value.Page.Loaded && !value.Page.IsBusy)
        {
            _ = value.Page.RefreshAsync();
        }
    }

    protected override Task LoadAsync() => SelectedTab.Page.RefreshAsync();

    public void SetFolderPicker(Func<Task<string?>> picker)
    {
        foreach (var tab in Tabs)
        {
            tab.Page.PickFolder = picker;
        }
    }
}

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(HubApp hub)
    {
        Hub = hub;
        Geometry Icon(string key) => (Geometry)Avalonia.Application.Current!.FindResource(key)!;
        Framework = new FrameworkViewModel(hub);
        MainNav =
        [
            new("overview", Loc.T("Overview"), Icon("HomeIcon"), new OverviewViewModel(hub)),
            new("projects", Loc.T("Projects"), Icon("FolderIcon"), new ProjectsViewModel(hub)),
            new("pending", Loc.T("Pending"), Icon("ListIcon"), new PendingViewModel(hub)),
            new("audits", Loc.T("Audits"), Icon("ShieldIcon"), new AuditsViewModel(hub)),
            new("authorizations", Loc.T("Approvals"), Icon("LockIcon"), new AuthorizationsViewModel(hub)),
        ];
        ToolsNav =
        [
            new("framework", Loc.T("Framework"), Icon("LayersIcon"), Framework),
            new("usage", Loc.T("Usage"), Icon("GaugeIcon"), new UsageViewModel(hub)),
            new("activities", Loc.T("Activity"), Icon("ClockIcon"), new ActivitiesViewModel(hub)),
        ];
        BottomNav = [new("settings", Loc.T("Settings"), Icon("GearIcon"), new SettingsViewModel(hub))];
        Version = "v" + hub.Paths.Version;
        selectedMain = MainNav[0];
        currentPage = MainNav[0].Page;
    }

    public HubApp Hub { get; }
    public string Version { get; }
    public FrameworkViewModel Framework { get; }
    public IReadOnlyList<NavItem> MainNav { get; }
    public IReadOnlyList<NavItem> ToolsNav { get; }
    public IReadOnlyList<NavItem> BottomNav { get; }
    public IEnumerable<NavItem> AllNav => MainNav.Concat(ToolsNav).Concat(BottomNav);

    // Every page including the framework tabs, for callers that address a page by key (tests, deep links).
    public IEnumerable<(string Key, PageViewModel Page)> AllPages =>
        AllNav.Where(n => n.Page != Framework).Select(n => (n.Key, n.Page)).Concat(Framework.Tabs.Select(t => (t.Key, t.Page)));

    [ObservableProperty]
    private NavItem? selectedMain;

    [ObservableProperty]
    private NavItem? selectedTools;

    [ObservableProperty]
    private NavItem? selectedBottom;

    [ObservableProperty]
    private PageViewModel? currentPage;

    [ObservableProperty]
    private string workerStatus = Loc.T("Checking worker…");

    [ObservableProperty]
    private bool workerOk;

    private bool switching;

    partial void OnSelectedMainChanged(NavItem? value) => Select(value, nameof(SelectedMain));
    partial void OnSelectedToolsChanged(NavItem? value) => Select(value, nameof(SelectedTools));
    partial void OnSelectedBottomChanged(NavItem? value) => Select(value, nameof(SelectedBottom));

    // One page selected across the menu lists: picking in one clears the others.
    private void Select(NavItem? item, string source)
    {
        if (switching || item is null)
        {
            return;
        }
        switching = true;
        if (source != nameof(SelectedMain)) SelectedMain = null;
        if (source != nameof(SelectedTools)) SelectedTools = null;
        if (source != nameof(SelectedBottom)) SelectedBottom = null;
        switching = false;
        CurrentPage = item.Page;
        if (!item.Page.Loaded && !item.Page.IsBusy)
        {
            _ = item.Page.RefreshAsync();
        }
    }

    // Accepts a menu key or a framework tab key ("skills", "hooks", ...).
    public void Navigate(string key)
    {
        if (Framework.Tabs.FirstOrDefault(t => t.Key == key) is { } tab)
        {
            Framework.SelectedTab = tab;
            key = "framework";
        }
        var item = AllNav.First(n => n.Key == key);
        if (MainNav.Contains(item)) SelectedMain = item;
        else if (ToolsNav.Contains(item)) SelectedTools = item;
        else SelectedBottom = item;
        if (CurrentPage != item.Page)
        {
            CurrentPage = item.Page;
        }
    }

    public void SetFolderPicker(Func<Task<string?>> picker)
    {
        foreach (var nav in AllNav)
        {
            nav.Page.PickFolder = picker;
        }
        Framework.SetFolderPicker(picker);
    }

    // A language change rebuilds the views; pages reload so text built in view models follows.
    public void ReloadAll()
    {
        foreach (var (_, page) in AllPages)
        {
            page.MarkStale();
        }
        _ = CurrentPage?.RefreshAsync();
    }

    // The worker probe waits up to a second when the worker is down, so it must not delay the first screen.
    public async Task StartAsync(bool startWorker)
    {
        if (SelectedMain is { } first)
        {
            CurrentPage = first.Page;
            await first.Page.RefreshAsync();
        }
        _ = UpdateWorkerAsync(startWorker);
    }

    [RelayCommand]
    private Task RefreshWorkerAsync() => UpdateWorkerAsync(false);

    public async Task UpdateWorkerAsync(bool start)
    {
        var status = start ? await WorkerControl.EnsureRunningAsync(CancellationToken.None) : null;
        var response = await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Status), TimeSpan.FromSeconds(1), CancellationToken.None);
        WorkerOk = response?.Status is not null;
        WorkerStatus = response?.Status is { } s
            ? Loc.F("Worker running · {0} queued · {1} running", s.Queued, s.Running)
            : Loc.T("Worker stopped") + (status is null ? "" : $" ({status})");
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        await WorkerControl.EnsureRunningAsync(CancellationToken.None);
        await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, new JobRequest(JobKind.SyncAll, null, "manual (tray)")), TimeSpan.FromSeconds(3), CancellationToken.None);
        await UpdateWorkerAsync(false);
    }

    [RelayCommand]
    private async Task AuditNowAsync()
    {
        await WorkerControl.EnsureRunningAsync(CancellationToken.None);
        await WorkerPipe.SendAsync(new IpcRequest(IpcCommand.Enqueue, new JobRequest(JobKind.ProjectAuditIncremental, null, "manual (tray)")), TimeSpan.FromSeconds(3), CancellationToken.None);
        await UpdateWorkerAsync(false);
    }
}
