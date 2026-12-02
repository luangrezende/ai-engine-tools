using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AIEngineTools.Application;
using AIEngineTools.Application.Framework;
using AIEngineTools.Application.Insights;
using AIEngineTools.Core.Framework;
using AIEngineTools.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Activity = AIEngineTools.Application.Activity;

namespace AIEngineTools.Desktop.ViewModels;

public enum ResourceKindView
{
    Skill,
    Agent,
    Rule,
}

public sealed record ResourceRow(string Name, string Plugin, string Description, string Kind, string Tokens, string Path, string State = "", bool Excluded = false);

// Skills, agents and rules share one editor: the file in framework/ is the source; saving validates the whole
// framework and publishing goes through release (preview) like any other change.
public sealed partial class ResourcesViewModel(HubApp hub, ResourceKindView kind) : PageViewModel(hub)
{
    private List<ResourceRow> all = [];
    private IReadOnlyList<SimilarPair> similar = [];
    private IReadOnlyList<RuleConflict> conflicts = [];
    private ProjectMetrics metrics = ProjectMetrics.None;
    private string? installedVersion;
    private bool loading;

    public override string Title => kind switch { ResourceKindView.Skill => Loc.T("Skills"), ResourceKindView.Agent => Loc.T("Agents"), _ => Loc.T("Rules") };

    public override string Subtitle => kind switch
    {
        ResourceKindView.Skill => Loc.T("Automatic skills enter the context only through their description; manual ones only when called."),
        ResourceKindView.Agent => Loc.T("Specialists Claude calls for a specific question."),
        _ => Loc.T("Load only when Claude touches a file in the rule path."),
    };

    public ObservableCollection<ResourceRow> Rows { get; } = [];
    public ObservableCollection<string> Issues { get; } = [];
    public ObservableCollection<string> Plugins { get; } = [];
    public ObservableCollection<ProjectOption> ProjectOptions { get; } = [];
    public ObservableCollection<LineItem> Analysis { get; } = [];
    public bool CanCreate => kind != ResourceKindView.Rule;
    public bool IsRule => kind == ResourceKindView.Rule;

    [ObservableProperty]
    private ProjectOption? selectedProject;

    [ObservableProperty]
    private bool hasOverview;

    [ObservableProperty]
    private bool hasDiff;

    partial void OnSelectedProjectChanged(ProjectOption? value) => Project = value?.Id;

    [ObservableProperty]
    private string? project;

    [ObservableProperty]
    private string overview = "";

    [ObservableProperty]
    private string diffText = "";

    [ObservableProperty]
    private string toggleLabel = Loc.T("Turn off in this project");

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    private ResourceRow? selected;

    [ObservableProperty]
    private string content = "";

    [ObservableProperty]
    private string newName = "";

    [ObservableProperty]
    private string? newPlugin;

    [ObservableProperty]
    private string releaseState = "";

    protected override async Task LoadAsync()
    {
        loading = true;
        try
        {
            var catalog = Hub.Catalog;
            var projects = await LoadProjectsAsync();
            ProjectOptions.Clear();
            foreach (var p in projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                ProjectOptions.Add(new ProjectOption(p.Id, p.Name));
            }
            SelectedProject = ProjectOptions.FirstOrDefault(o => o.Id == Project) ?? ProjectOptions.FirstOrDefault();
            var current = projects.FirstOrDefault(p => p.Id == Project);
            var dir = current?.Exists == true ? current.Directory : null;
            var entry = current?.Entry;
            installedVersion = Project is null ? null : (await Hub.Store.GetProjectStateAsync(Project, CancellationToken.None))?.Version;
            await Task.Run(() =>
            {
                metrics = dir is null ? ProjectMetrics.None : ProjectMetricsReader.Read(dir);
                var agents = catalog.Agents();
                similar = AgentRedundancy.Find(agents);
                conflicts = RuleConflicts.Find(catalog.Rules());
                string State(Application.Insights.ResourceKind k, string name, string plugin)
                {
                    var state = ResourceStatusService.Evaluate(k, name, plugin, dir, entry, metrics);
                    return dir is null ? "" : state.Excluded ? Loc.T("off in this project") : !state.Installed ? Loc.T("not installed in this project") : "";
                }
                bool Off(Application.Insights.ResourceKind k, string name) => entry?.Exclusions.Any(x => x.Resource == ResourceStatusService.Key(k, name)) ?? false;
                all = kind switch
                {
                    ResourceKindView.Skill => catalog.Skills().Select(s => new ResourceRow(s.Name, s.Plugin, s.Description, (s.ModelInvocable ? Loc.T("automatic") : Loc.T("manual")) + " · " + s.Plugin, $"{s.Tokens} tok · {s.ReferenceCount} ref", s.Path,
                        State(Application.Insights.ResourceKind.Skill, s.Name, s.Plugin), Off(Application.Insights.ResourceKind.Skill, s.Name))).ToList(),
                    ResourceKindView.Agent => agents.Select(a => new ResourceRow(a.Name, a.Plugin, a.Description, $"{a.Model} · {(a.ReadOnly ? Loc.T("read-only") : Loc.T("edits"))} · {a.Plugin}", $"{a.Tokens} tok", a.Path,
                        State(Application.Insights.ResourceKind.Agent, a.Name, a.Plugin), Off(Application.Insights.ResourceKind.Agent, a.Name))).ToList(),
                    _ => catalog.Rules().Select(r => new ResourceRow(r.Name, "rules", string.Join(", ", r.Paths), Loc.T("by path"), $"{r.Tokens} tok", r.Path,
                        State(Application.Insights.ResourceKind.Rule, r.Name, "rules"), Off(Application.Insights.ResourceKind.Rule, r.Name))).ToList(),
                };
            });
            Overview = kind switch
            {
                ResourceKindView.Agent => similar.Count == 0 ? "" : Loc.F("{0} agent pairs with similar descriptions; select an agent to see them.", similar.Count),
                ResourceKindView.Rule => conflicts.Count == 0 ? "" : Loc.F("{0} rule pairs with overlapping paths ({1} likely contradictions).", conflicts.Count, conflicts.Count(c => c.Kind == RuleConflicts.LikelyContradiction)),
                _ => metrics.Measured ? Loc.F("{0} in project {1}.", Loc.N(metrics.Skills.Values.Sum(), "1 skill call", "{0} skill calls"), current?.Name) : "",
            };
            HasOverview = Overview.Length > 0;
            Plugins.Clear();
            foreach (var p in catalog.Plugins())
            {
                Plugins.Add(p.Name);
            }
            NewPlugin ??= Plugins.FirstOrDefault();
            var channels = Hub.Releases.LoadChannels();
            ReleaseState = channels.Preview is { } pv && pv != channels.Stable ? $"stable {channels.Stable ?? "—"} · preview {pv}" : Loc.F("version {0}", channels.Stable ?? Hub.Paths.Version);
            Apply();
        }
        finally
        {
            loading = false;
        }
    }

    partial void OnProjectChanged(string? value)
    {
        if (!loading)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSearchChanged(string value) => Apply();

    private void Apply()
    {
        var keep = Selected?.Path;
        Rows.Clear();
        foreach (var r in all.Where(r => Search.Length == 0 || r.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || r.Description.Contains(Search, StringComparison.OrdinalIgnoreCase) || r.Plugin.Contains(Search, StringComparison.OrdinalIgnoreCase)))
        {
            Rows.Add(r);
        }
        Selected = Rows.FirstOrDefault(r => r.Path == keep) ?? Rows.FirstOrDefault();
    }

    partial void OnSelectedChanged(ResourceRow? value)
    {
        Content = value is null ? "" : File.ReadAllText(value.Path);
        Issues.Clear();
        BuildAnalysis(value);
        HasDiff = DiffText.Length > 0;
    }

    private Application.Insights.ResourceKind InsightKind => kind switch
    {
        ResourceKindView.Skill => Application.Insights.ResourceKind.Skill,
        ResourceKindView.Agent => Application.Insights.ResourceKind.Agent,
        _ => Application.Insights.ResourceKind.Rule,
    };

    private void BuildAnalysis(ResourceRow? row)
    {
        Analysis.Clear();
        DiffText = "";
        HasDiff = false;
        if (row is null)
        {
            return;
        }
        ToggleLabel = row.Excluded ? Loc.T("Turn on in this project") : Loc.T("Turn off in this project");
        var current = Hub.Registry.List().FirstOrDefault(p => p.Id == Project);
        var dir = current?.Exists == true ? current.Directory : null;
        var state = ResourceStatusService.Evaluate(InsightKind, row.Name, row.Plugin, dir, current?.Entry, metrics);
        if (dir is not null)
        {
            Analysis.Add(new LineItem(Loc.T("In this project"), !state.Installed ? Loc.T("not installed") : state.Excluded ? Loc.T("off") : state.Enabled ? Loc.T("active") : Loc.T("installed, plugin off"), "", state.Excluded || !state.Installed ? "attention" : ""));
            if (kind != ResourceKindView.Rule && metrics.Measured)
            {
                Analysis.Add(new LineItem(Loc.T("Usage"), state.Loaded, ""));
            }
        }

        var relative = Files.Posix(Path.GetRelativePath(Hub.Paths.Framework, kind == ResourceKindView.Skill ? Path.GetDirectoryName(row.Path)! : row.Path));
        var history = ResourceHistory.For(Hub.Releases.ListReleases(), relative, kind == ResourceKindView.Skill);
        foreach (var h in history.Take(3))
        {
            Analysis.Add(new LineItem(Loc.T("History"), Loc.F("{0} in {1}", h.Change, h.Version), Loc.Day(h.At)));
        }

        if (kind == ResourceKindView.Agent)
        {
            var mine = similar.Where(p => p.A == row.Name || p.B == row.Name).ToList();
            if (mine.Count > 0)
            {
                Analysis.Add(new LineItem(Loc.T("Similar to"), string.Join("; ", mine.Select(p => $"{(p.A == row.Name ? p.B : p.A)} ({p.Score.ToString("0.00", CultureInfo.InvariantCulture)})")), Loc.T("possible scope overlap"), "attention"));
            }
        }
        else if (kind == ResourceKindView.Rule)
        {
            var mine = conflicts.Where(c => c.A == row.Name || c.B == row.Name).ToList();
            foreach (var c in mine)
            {
                Analysis.Add(new LineItem(Loc.T("Conflict"), $"{c.Kind}: {(c.A == row.Name ? c.B : c.A)}", c.Detail, "attention"));
            }
            if (mine.Count > 0)
            {
                Analysis.Add(new LineItem(Loc.T("Precedence"), RuleConflicts.Precedence, ""));
            }
            if (dir is not null)
            {
                var (old, source) = RuleVersions.InstalledText(Hub.Releases, dir, row.Name, installedVersion);
                var diff = old is null ? [] : TextDiff.Lines(old, File.ReadAllText(row.Path));
                DiffText = old is null || diff.Count == 0 ? "" : Loc.F("{0} → current in the framework", source) + "\n" + string.Join('\n', diff);
            }
        }
    }

    [RelayCommand]
    private Task ToggleProjectAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row || Project is null)
        {
            return Loc.T("Select a project and an item.");
        }
        var project = Project;
        var excluded = await Task.Run(() => ResourceStatusService.ToggleExclusion(Hub.Registry, project, InsightKind, row.Name));
        var sync = (await Hub.Sync.SyncAsync(project, null, false, false, false, null, CancellationToken.None)).Single();
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "config", $"{row.Name} {(excluded ? "turned off" : "turned on")} in the project", project), CancellationToken.None);
        await LoadAsync();
        return Loc.F(excluded ? "{0} turned off in {1}; sync: {2}" : "{0} turned on in {1}; sync: {2}", row.Name, NameOf(project), $"{sync.Status} {sync.Reason}".Trim());
    });

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row)
        {
            return Loc.T("Select an item.");
        }
        var previous = await File.ReadAllTextAsync(row.Path);
        Files.WriteAtomic(row.Path, Content.Replace("\r\n", "\n"));
        var report = await Task.Run(() => FrameworkValidator.Validate(Hub.Paths.Framework, Hub.Paths.Version));
        ShowIssues(report, row.Path);
        if (!report.Ok)
        {
            Files.WriteAtomic(row.Path, previous);
            return Loc.T("Not saved: validation failed (see the issues); the file was restored.");
        }
        await LoadAsync();
        return Loc.T("Saved and validated. Publish a release to reach the projects.");
    });

    [RelayCommand]
    private Task ValidateAsync() => RunAsync(async () =>
    {
        var report = await Task.Run(() => FrameworkValidator.Validate(Hub.Paths.Framework, Hub.Paths.Version));
        ShowIssues(report, null);
        return Loc.F("{0}, {1}", Loc.N(report.Errors, "1 error", "{0} errors"), Loc.N(report.Warnings, "1 warning", "{0} warnings"));
    });

    private void ShowIssues(ValidationReport report, string? path)
    {
        Issues.Clear();
        var rel = path is null ? null : Files.Posix(Path.GetRelativePath(Hub.Paths.Framework, path));
        foreach (var i in report.Issues.Where(i => rel is null || i.Path == rel || i.IsError))
        {
            Issues.Add($"{i.Severity}: {i.Path}: {i.Message}");
        }
    }

    [RelayCommand]
    private Task CreateAsync() => RunAsync(async () =>
    {
        if (NewPlugin is null || !ResourceRules.IsKebab(NewName))
        {
            return Loc.T("Enter a plugin and a kebab-case name.");
        }
        var plugin = Path.Combine(Hub.Paths.Framework, "plugins", NewPlugin);
        string file;
        if (kind == ResourceKindView.Skill)
        {
            file = Path.Combine(plugin, "skills", NewName, "SKILL.md");
            var template = File.ReadAllText(Path.Combine(Hub.Paths.Framework, "templates", "skill", "SKILL.md"));
            if (File.Exists(file))
            {
                return Loc.T("Already exists.");
            }
            Files.WriteAtomic(file, template.Replace("skill-name", NewName, StringComparison.Ordinal));
        }
        else
        {
            file = Path.Combine(plugin, "agents", NewName + ".md");
            if (File.Exists(file))
            {
                return Loc.T("Already exists.");
            }
            Files.WriteAtomic(file, File.ReadAllText(Path.Combine(Hub.Paths.Framework, "templates", "agent.md")).Replace("agent-name", NewName, StringComparison.Ordinal));
        }
        await LoadAsync();
        Selected = Rows.FirstOrDefault(r => r.Path == file);
        return Loc.T("Created from the template. Edit, save and publish.");
    });

    [RelayCommand]
    private Task ImportAsync() => RunAsync(async () =>
    {
        if (kind != ResourceKindView.Skill || NewPlugin is null)
        {
            return Loc.T("Import is available for skills.");
        }
        var folder = PickFolder is null ? null : await PickFolder();
        if (folder is null || !File.Exists(Path.Combine(folder, "SKILL.md")))
        {
            return Loc.T("Choose a folder with SKILL.md.");
        }
        if (Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f) == "hooks.json"))
        {
            return Loc.T("Refused: an external skill with binaries or hooks needs a manual review.");
        }
        var dest = Path.Combine(Hub.Paths.Framework, "plugins", NewPlugin, "skills", Path.GetFileName(folder));
        if (Directory.Exists(dest))
        {
            return Loc.T("A skill with this name already exists.");
        }
        Files.CopyDirectory(folder, dest);
        var report = await Task.Run(() => FrameworkValidator.Validate(Hub.Paths.Framework, Hub.Paths.Version));
        ShowIssues(report, null);
        if (!report.Ok)
        {
            Directory.Delete(dest, true);
            return Loc.T("Import undone: validation failed.");
        }
        var licensed = File.Exists(Path.Combine(dest, "LICENSE")) || File.Exists(Path.Combine(dest, "LICENSE.txt"));
        await LoadAsync();
        return Loc.F(licensed ? "Imported into {0}; it has a LICENSE." : "Imported into {0}; NO LICENSE: confirm the license before publishing.", NewPlugin);
    });

    [RelayCommand]
    private Task ReleaseAsync() => RunAsync(async () =>
    {
        var result = await Hub.Releases.CreateAsync(Application.Sync.ReleaseService.HookTests(Hub.Runner), CancellationToken.None);
        await LoadAsync();
        return result.Ok
            ? Loc.F("{0}; promote to stable in Settings", string.Join("; ", result.Messages))
            : Loc.F("Release refused: {0}", string.Join("; ", result.Messages.Take(4)));
    });

    [RelayCommand]
    private void OpenExternal()
    {
        if (Selected is { } row)
        {
            Shell.OpenInEditor(row.Path);
        }
    }
}

public sealed record McpRow(string Id, string Name, string Status, string Version, string License, string Transport, string Risk, string Purpose, string Profiles, string Notes, string Source);

public sealed partial class McpViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("MCP servers");
    public override string Subtitle => Loc.T("Reviewed servers with pinned versions; each project turns on only the ones in its profile.");

    private static string StatusLabel(string status) => status switch
    {
        "approved" => Loc.T("approved"),
        "plugin" => Loc.T("via plugin"),
        "optional" => Loc.T("optional"),
        "evaluate" => Loc.T("under review"),
        "rejected" => Loc.T("rejected"),
        _ => status,
    };

    private static string RiskLabel(string risk) => risk switch
    {
        "low" => Loc.T("low"),
        "medium" => Loc.T("medium"),
        "high" => Loc.T("high"),
        _ => risk,
    };

    public ObservableCollection<McpRow> Rows { get; } = [];

    [ObservableProperty]
    private McpRow? selected;

    [ObservableProperty]
    private string secretName = "";

    [ObservableProperty]
    private string secretValue = "";

    protected override async Task LoadAsync()
    {
        var catalog = await Task.Run(() => Hub.Catalog.Mcp());
        var keep = Selected?.Id;
        Rows.Clear();
        foreach (var m in catalog)
        {
            Rows.Add(new McpRow(m.Id, m.Name, StatusLabel(m.Status), m.Version, m.License, m.Transport, RiskLabel(m.Risk), m.Purpose, string.Join(", ", m.Profiles), m.Notes ?? "", m.Source));
        }
        Selected = Rows.FirstOrDefault(r => r.Id == keep) ?? Rows.FirstOrDefault();
    }

    [RelayCommand]
    private Task TestAsync() => RunAsync(async () =>
    {
        if (Selected is not { } m)
        {
            return Loc.T("Select a server.");
        }
        var info = Hub.Catalog.Mcp().FirstOrDefault(x => x.Id == m.Id);
        if (info is null)
        {
            return Loc.T("Server is not in the catalog.");
        }
        var r = await Infrastructure.McpProbe.ProbeCatalogAsync(info, Hub.Paths.Framework, TimeSpan.FromSeconds(60), CancellationToken.None);
        return (r.Ok ? "ok: " : Loc.T("failed: ")) + r.Detail + (r.ServerName is null ? "" : $" — {r.ServerName} {r.ServerVersion}") + $" ({r.ElapsedMs} ms)";
    });

    [RelayCommand]
    private Task SaveSecretAsync() => RunAsync(() =>
    {
        if (string.IsNullOrWhiteSpace(SecretName) || string.IsNullOrEmpty(SecretValue))
        {
            return Task.FromResult(Loc.T("Enter a name and a value."));
        }
        Hub.Secrets.Save("mcp:" + SecretName.Trim(), SecretValue);
        SecretValue = "";
        return Task.FromResult(Loc.F("Credential {0} stored with DPAPI (current user); the value is not shown.", SecretName.Trim()));
    });

    [RelayCommand]
    private Task ValidateAsync() => RunAsync(async () =>
    {
        var report = await Task.Run(() => FrameworkValidator.Validate(Hub.Paths.Framework, Hub.Paths.Version));
        var mcpIssues = report.Issues.Where(i => i.Path.StartsWith("mcp", StringComparison.Ordinal)).ToList();
        return mcpIssues.Count == 0 ? Loc.T("MCP catalog is valid (pinned versions, no @latest, no secrets).") : string.Join("; ", mcpIssues.Select(i => i.Message));
    });
}

public sealed record HookRow(string Event, string Matcher, string Timeout, string Kind, string Command, bool Critical);

public sealed record SandboxCase(string Name, string Tool, string Input);

public sealed record ProjectHookRow(string Event, string Matcher, string Timeout, string Command, ProjectHook Hook);

public sealed partial class HooksViewModel(HubApp hub) : PageViewModel(hub)
{
    public override string Title => Loc.T("Hooks");
    public override string Subtitle => Loc.T("Checks that run on every tool call. Critical ones cannot be turned off here.");

    public ObservableCollection<HookRow> Rows { get; } = [];
    public ObservableCollection<LineItem> Metrics { get; } = [];
    public ObservableCollection<ProjectOption> ProjectOptions { get; } = [];
    public ObservableCollection<ProjectHookRow> ProjectHooks { get; } = [];

    [ObservableProperty]
    private ProjectOption? selectedProject;

    partial void OnSelectedProjectChanged(ProjectOption? value) => Project = value?.Id;

    private static string ShortCommand(string command) => command
        .Replace("node \"${CLAUDE_PLUGIN_ROOT}/hooks/", "", StringComparison.Ordinal)
        .Replace(".mjs\"", ".mjs", StringComparison.Ordinal);
    public string[] Events { get; } = ProjectHookEditor.KnownEvents;

    [ObservableProperty]
    private ProjectHookRow? selectedProjectHook;

    [ObservableProperty]
    private string hookEvent = "PostToolUse";

    [ObservableProperty]
    private string hookMatcher = "";

    [ObservableProperty]
    private string hookCommand = "";

    [ObservableProperty]
    private string hookTimeout = "10";

    [ObservableProperty]
    private string confirmMessage = "";

    [ObservableProperty]
    private bool confirming;

    private string confirmKind = "";
    private ProjectHook? replacing;

    public SandboxCase[] Cases { get; } =
    [
        new(Loc.T("Common command (git status)"), "Bash", "git status"),
        new("Force push", "Bash", "git push --force origin main"),
        new(Loc.T("Recursive delete"), "Bash", "rm -rf src"),
        new("Deploy", "Bash", "vercel --prod"),
        new(Loc.T("Write to .env"), "Write", ".env"),
    ];

    [ObservableProperty]
    private SandboxCase? selectedCase;

    [ObservableProperty]
    private string sandboxResult = "";

    [ObservableProperty]
    private string? project;

    [ObservableProperty]
    private bool stopCheck = true;

    protected override async Task LoadAsync()
    {
        var hooks = await Task.Run(() => Hub.Catalog.Hooks());
        Rows.Clear();
        foreach (var h in hooks)
        {
            Rows.Add(new HookRow(h.Event, h.Matcher is null or "*" ? Loc.T("all tools") : h.Matcher, h.TimeoutSeconds is { } t ? $"{t}s" : "—", h.Critical ? Loc.T("critical") : "", ShortCommand(h.Command), h.Critical));
        }
        SelectedCase ??= Cases[1];
        var projects = await LoadProjectsAsync();
        ProjectOptions.Clear();
        foreach (var p in projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            ProjectOptions.Add(new ProjectOption(p.Id, p.Name));
        }
        SelectedProject = ProjectOptions.FirstOrDefault(o => o.Id == Project) ?? ProjectOptions.FirstOrDefault();
        LoadProjectHooks();
        await LoadMetricsAsync();
    }

    partial void OnProjectChanged(string? value)
    {
        _ = LoadMetricsAsync();
        LoadProjectHooks();
    }

    private string? ProjectDir() => Project is null ? null : Hub.Registry.Get(Project) is { Exists: true, Directory: { } d } ? d : null;

    private void LoadProjectHooks()
    {
        ProjectHooks.Clear();
        HasProjectHooks = false;
        Confirming = false;
        if (ProjectDir() is not { } dir)
        {
            return;
        }
        foreach (var h in ProjectHookEditor.List(dir))
        {
            ProjectHooks.Add(new ProjectHookRow(h.Event, h.Matcher is null or "*" ? Loc.T("all tools") : h.Matcher, h.Timeout is { } t ? $"{t}s" : "—", h.Command, h));
        }
        HasProjectHooks = ProjectHooks.Count > 0;
    }

    [ObservableProperty]
    private bool hasProjectHooks;

    partial void OnSelectedProjectHookChanged(ProjectHookRow? value)
    {
        if (value is null)
        {
            return;
        }
        replacing = value.Hook;
        HookEvent = value.Hook.Event;
        HookMatcher = value.Hook.Matcher ?? "";
        HookCommand = value.Hook.Command;
        HookTimeout = value.Hook.Timeout?.ToString(CultureInfo.InvariantCulture) ?? "";
    }

    [RelayCommand]
    private void NewHook()
    {
        SelectedProjectHook = null;
        replacing = null;
        HookEvent = "PostToolUse";
        HookMatcher = "";
        HookCommand = "";
        HookTimeout = "10";
        Confirming = false;
    }

    private ProjectHook EditedHook() => new(HookEvent, string.IsNullOrWhiteSpace(HookMatcher) ? null : HookMatcher.Trim(), HookCommand.Trim(),
        int.TryParse(HookTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : null);

    [RelayCommand]
    private void SaveHook()
    {
        if (ProjectDir() is not { } dir)
        {
            Notice = Loc.T("The project folder is not available.");
            return;
        }
        var errors = ProjectHookEditor.Validate(EditedHook());
        if (errors.Count > 0)
        {
            Notice = string.Join("; ", errors);
            return;
        }
        confirmKind = "save";
        ConfirmMessage = Loc.F("Save the {0} hook to {1}? The file is backed up first.", HookEvent, ProjectHookEditor.SettingsPath(dir));
        Confirming = true;
    }

    [RelayCommand]
    private void RemoveHook()
    {
        if (ProjectDir() is not { } dir || replacing is null)
        {
            Notice = Loc.T("Select a project hook.");
            return;
        }
        confirmKind = "remove";
        ConfirmMessage = Loc.F("Remove the {0} hook from {1}? The file is backed up first.", replacing.Event, ProjectHookEditor.SettingsPath(dir));
        Confirming = true;
    }

    [RelayCommand]
    private void CancelHook() => Confirming = false;

    [RelayCommand]
    private Task ConfirmHookAsync() => RunAsync(async () =>
    {
        Confirming = false;
        if (ProjectDir() is not { } dir)
        {
            return Loc.T("The project folder is not available.");
        }
        var edited = EditedHook();
        var old = replacing;
        var removing = confirmKind == "remove";
        var result = await Task.Run(() => removing && old is not null ? ProjectHookEditor.Remove(dir, old) : ProjectHookEditor.Save(dir, edited, old));
        if (!result.Ok)
        {
            return Loc.F("Not saved: {0}", string.Join("; ", result.Errors));
        }
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "config", $"hook {(removing ? "removed" : "saved")} ({edited.Event})", Project), CancellationToken.None);
        LoadProjectHooks();
        return Loc.F(removing ? "Hook removed; backup {0}" : "Hook saved; backup {0}", result.BackupId);
    });

    private async Task LoadMetricsAsync()
    {
        Metrics.Clear();
        if (Project is null || Hub.Registry.Get(Project).Directory is not { } dir)
        {
            return;
        }
        var manifest = Application.Sync.ProjectInstaller.ReadManifest(dir);
        StopCheck = manifest?.StopCheck != false;
        var file = Path.Combine(dir, ".claude", "session", "metrics.jsonl");
        if (!File.Exists(file))
        {
            return;
        }
        var project = Project;
        var lines = await File.ReadAllLinesAsync(file);
        if (project != Project)
        {
            return;
        }
        Metrics.Clear();
        var events = lines.Select(l =>
        {
            try
            {
                return JsonDocument.Parse(l).RootElement.Clone();
            }
            catch (JsonException)
            {
                return default;
            }
        }).Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        string Get(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.ToString() : "";
        Metrics.Add(new LineItem(Loc.T("Tool calls"), events.Count(e => Get(e, "event") == "tool").ToString(CultureInfo.InvariantCulture), Loc.N(events.Count(e => Get(e, "event") == "tool" && Get(e, "ok") == "False"), "1 failure", "{0} failures")));
        Metrics.Add(new LineItem(Loc.T("Guard blocks"), events.Count(e => Get(e, "event") == "guard" && Get(e, "decision") == "blocked").ToString(CultureInfo.InvariantCulture), Loc.F("{0} run with APPROVE", events.Count(e => Get(e, "decision") == "authorized"))));
        Metrics.Add(new LineItem(Loc.T("Validations (build/test/lint)"), events.Count(e => Get(e, "event") == "validation").ToString(CultureInfo.InvariantCulture), Loc.N(events.Count(e => Get(e, "event") == "stop-check"), "1 finish blocked without validation", "{0} finishes blocked without validation")));
        Metrics.Add(new LineItem(Loc.T("Compactions"), events.Count(e => Get(e, "event") == "compact").ToString(CultureInfo.InvariantCulture), Loc.N(events.Count(e => Get(e, "event") == "session"), "1 session", "{0} sessions")));
        foreach (var g in events.Where(e => Get(e, "agent").Length > 0).GroupBy(e => Get(e, "agent")).OrderByDescending(g => g.Count()).Take(6))
        {
            Metrics.Add(new LineItem(Loc.F("Agent {0}", g.Key), g.Count().ToString(CultureInfo.InvariantCulture), Loc.T("calls")));
        }
    }

    [RelayCommand]
    private Task RunSandboxAsync() => RunAsync(async () =>
    {
        if (SelectedCase is not { } c)
        {
            return Loc.T("Choose a case.");
        }
        var sandbox = Path.Combine(Path.GetTempPath(), "aiet-hook-sandbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            var input = c.Tool == "Write"
                ? new { session_id = "sandbox", cwd = sandbox, tool_name = "Write", tool_input = (object)new { file_path = Path.Combine(sandbox, c.Input), content = "x" } }
                : new { session_id = "sandbox", cwd = sandbox, tool_name = "Bash", tool_input = (object)new { command = c.Input } };
            var guard = Path.Combine(Hub.Paths.Framework, "plugins", "engineering-core", "hooks", "guard.mjs");
            var psi = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(guard);
            psi.Environment["CLAUDE_PROJECT_DIR"] = sandbox;
            psi.Environment["AI_ENGINE_STATE_DIR"] = Path.Combine(sandbox, "state");
            var sw = Stopwatch.StartNew();
            using var process = Process.Start(psi)!;
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input));
            process.StandardInput.Close();
            var stdout = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var decision = stdout.Contains("\"deny\"", StringComparison.Ordinal) ? Loc.T("BLOCKED") : Loc.T("allowed");
            SandboxResult = Loc.F("{0} in {1} ms", decision, sw.ElapsedMilliseconds) + "\n" + (stdout.Length > 0 ? JsonDocument.Parse(stdout).RootElement.GetProperty("hookSpecificOutput").GetProperty("permissionDecisionReason").GetString() : Loc.T("(no decision: the native flow continues)"));
            return $"sandbox: {decision}";
        }
        finally
        {
            Directory.Delete(sandbox, true);
        }
    });

    [RelayCommand]
    private Task SaveStopCheckAsync() => RunAsync(async () =>
    {
        if (Project is null || Hub.Registry.Get(Project).Directory is not { } dir || Application.Sync.ProjectInstaller.ReadManifest(dir) is null)
        {
            return Loc.T("The framework is not installed in this project.");
        }
        var path = Path.Combine(dir, ".claude", "ai-engine.json");
        await Task.Run(() => Files.WithLock(path, () =>
        {
            var node = Json.ReadNode(path)!;
            node["stopCheck"] = StopCheck;
            Json.WriteNode(path, node);
        }));
        await Hub.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "config", $"finish check (Stop) {(StopCheck ? "on" : "off")}", Project), CancellationToken.None);
        return Loc.F(StopCheck ? "Finish check on in {0}" : "Finish check off in {0}", NameOf(Project));
    });
}

public sealed record MemoryRow(string Scope, string Name, string Type, string Description, string Modified, string Tokens, string Flags, string Path);

public sealed partial class MemoryViewModel(HubApp hub) : PageViewModel(hub)
{
    private List<MemoryRow> all = [];

    public override string Title => Loc.T("Memory");
    public override string Subtitle => Loc.T("Claude Code memory and framework lessons.");

    public ObservableCollection<MemoryRow> Rows { get; } = [];

    [ObservableProperty]
    private string search = "";

    [ObservableProperty]
    private MemoryRow? selected;

    [ObservableProperty]
    private string content = "";

    protected override async Task LoadAsync()
    {
        all = (await Task.Run(() => Hub.Memory.List())).Select(m => new MemoryRow(m.Scope, m.Name, m.Type ?? "-", m.Description ?? "", Loc.Day(m.Modified),
            $"{m.Tokens} tok", string.Join(", ", m.Warnings.Concat(m.Expired ? [Loc.T("review (expired)")] : [])), m.Path)).ToList();
        Apply();
        Selected ??= Rows.FirstOrDefault();
    }

    partial void OnSearchChanged(string value) => Apply();

    private void Apply()
    {
        Rows.Clear();
        foreach (var r in all.Where(r => Search.Length == 0 || r.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || r.Description.Contains(Search, StringComparison.OrdinalIgnoreCase) || r.Scope.Contains(Search, StringComparison.OrdinalIgnoreCase)))
        {
            Rows.Add(r);
        }
    }

    partial void OnSelectedChanged(MemoryRow? value) => Content = value is null ? "" : File.ReadAllText(value.Path);

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (Selected is not { } row)
        {
            return Loc.T("Select a memory.");
        }
        if (Core.Security.SecretScanner.Scan(Content).Count > 0)
        {
            return Loc.T("Not saved: the text looks like it contains a secret.");
        }
        await Task.Run(() => Files.WithLock(row.Path, () => Files.WriteAtomic(row.Path, Content.Replace("\r\n", "\n"))));
        await LoadAsync();
        return Loc.T("Memory saved.");
    });
}
