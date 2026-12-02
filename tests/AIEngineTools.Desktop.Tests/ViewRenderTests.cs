using AIEngineTools.Application;
using AIEngineTools.Core.Pending;
using AIEngineTools.Desktop.ViewModels;
using AIEngineTools.Desktop.Views;
using AIEngineTools.Tests.Support;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace AIEngineTools.Desktop.Tests;

// Renders the real window with the real styles and seeded data (Skia, nothing on screen). Fails on any binding error
// and saves PNGs under bin/.../renders for visual review.
public sealed partial class ViewRenderTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(RenderApp));

    internal static Task OnUiThread(Func<Task> body) => Session.Dispatch(async () =>
    {
        await body();
        return true;
    }, CancellationToken.None);

    internal static async Task<TestHub> SeedAsync()
    {
        var hub = await TestHub.CreateAsync();
        await hub.ReleaseAndPromoteAsync();
        var api = hub.App.Registry.Add(hub.DotnetProject("shop-api"));
        var tool = hub.App.Registry.Add(hub.GoProject("tool-with-a-very-long-name-to-test-truncation"));
        await hub.App.Sync.SyncAsync(null, null, false, false, false, null, CancellationToken.None);
        hub.App.Pending.Add(api, new PendingEntry("N+1 query in the order list filtered by period and customer", "P2", "src/Orders/OrderQueries.cs", "N+1 when loading items", "Performance", Evidence: "SQL log: 51 queries"));
        hub.App.Pending.Add(api, new PendingEntry("Secret in a configuration file", "P1", "appsettings.json", "connection string with a password", "Security"));
        hub.App.Pending.Add(tool, new PendingEntry("README without commands", "P4", "README.md", "build commands are missing"));
        var metrics = Path.Combine(api.Directory!, ".claude", "session");
        Directory.CreateDirectory(metrics);
        File.WriteAllLines(Path.Combine(metrics, "metrics.jsonl"), ["{\"event\":\"session\"}", "{\"event\":\"tool\",\"tool\":\"Agent\",\"ok\":true,\"agent\":\"architect\"}", "{\"event\":\"tool\",\"tool\":\"Skill\",\"ok\":true,\"skill\":\"learn\"}"]);
        Application.Insights.ProjectHookEditor.Save(api.Directory!, new Application.Insights.ProjectHook("PostToolUse", "Edit|Write", "node .claude/hooks/format.mjs", 10));
        await hub.App.Audits.AuditAsync(api, new Application.Audit.AuditOptions(RegisterBacklog: false, ApplyAutoFix: false), CancellationToken.None);
        var at = DateTimeOffset.Now.AddHours(-1);
        TranscriptFixture.Session(hub.Paths.ClaudeConfigDir, api.Directory!, "render", at,
            TranscriptFixture.SkillListing(api.Directory!, at, 80, 28000),
            TranscriptFixture.DeferredTools(api.Directory!, at, [.. Enumerable.Range(0, 200).Select(i => $"mcp__elevenlabs__tool_{i}")]),
            TranscriptFixture.Assistant(api.Directory!, at, "m1", 2, 30000, 52000, 300),
            TranscriptFixture.Assistant(api.Directory!, at, "m2", 2, 82300, 400, 120));
        hub.App.Efficiency.Save(hub.App.Efficiency.Analyze(at.AddMinutes(-1), null, CancellationToken.None));
        await hub.App.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "sync", "synced to 0.1.0 (6 files)", api.Id), CancellationToken.None);
        await hub.App.Store.AddActivityAsync(new Activity(DateTimeOffset.Now, "job", "ProjectAuditIncremental failed: timed out", tool.Id, "error"), CancellationToken.None);
        return hub;
    }

    [Fact]
    public Task Every_page_renders_with_data_in_dark_and_light_without_binding_errors() => OnUiThread(async () =>
    {
        await using var hub = await SeedAsync();
        var main = new MainViewModel(hub.App);
        var window = new MainWindow { DataContext = main, Width = 1280, Height = 820, HideOnClose = false };
        var sink = new BindingErrorSink();
        Logger.Sink = sink;
        window.Show();
        var folder = Path.Combine(AppContext.BaseDirectory, "renders");
        Directory.CreateDirectory(folder);
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            Avalonia.Application.Current!.RequestedThemeVariant = variant;
            foreach (var (key, page) in main.AllPages)
            {
                main.Navigate(key);
                await page.RefreshAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(page, main.CurrentPage!.Active);
                Assert.Null(page.Error);
                var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame!.Save(Path.Combine(folder, $"{key}-{variant}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
        window.AllowClose = true;
        window.Close();
        Logger.Sink = null;
        File.WriteAllLines(Path.Combine(folder, "binding-errors.txt"), sink.Errors.Distinct());
        Assert.Empty(sink.Errors);
    });

    [Fact]
    public Task Narrow_window_and_empty_state_render() => OnUiThread(async () =>
    {
        await using var hub = await TestHub.CreateAsync();
        var main = new MainViewModel(hub.App);
        var window = new MainWindow { DataContext = main, Width = 900, Height = 600, HideOnClose = false };
        var sink = new BindingErrorSink();
        Logger.Sink = sink;
        window.Show();
        var folder = Path.Combine(AppContext.BaseDirectory, "renders");
        Directory.CreateDirectory(folder);
        foreach (var key in new[] { "overview", "projects", "pending", "audits", "settings" })
        {
            main.Navigate(key);
            await main.CurrentPage!.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, $"empty-900-{key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        var overview = (OverviewViewModel)main.AllNav.First(n => n.Key == "overview").Page;
        Assert.False(overview.HasProjects);
        Assert.Contains(overview.Kpis, k => k.Label == "Average health" && !k.Measured);
        window.AllowClose = true;
        window.Close();
        Logger.Sink = null;
        Assert.Empty(sink.Errors);
    });

    [Fact]
    public Task Resource_editor_refuses_invalid_content_and_restores_file() => OnUiThread(async () =>
    {
        await using var hub = await TestHub.CreateAsync();
        var skills = new ResourcesViewModel(hub.App, ResourceKindView.Skill);
        await skills.RefreshAsync();
        var target = skills.Rows.First(r => r.Name == "dotnet");
        skills.Selected = target;
        var original = File.ReadAllText(target.Path);
        skills.Content = "no frontmatter";
        await skills.SaveCommand.ExecuteAsync(null);
        Assert.Contains("validation failed", skills.Notice);
        Assert.Equal(original, File.ReadAllText(target.Path));
        Assert.NotEmpty(skills.Issues);
    });

    private sealed class BindingErrorSink : ILogSink
    {
        public List<string> Errors { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area == LogArea.Binding;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Errors.Add(messageTemplate);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) =>
            Errors.Add(messageTemplate + " " + string.Join(" | ", propertyValues));
    }
}

public sealed class RenderApp : Avalonia.Application
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<RenderApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MainWindow).TypeHandle);
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://AIEngineTools/")) { Source = new Uri("avares://AIEngineTools/Views/Styles.axaml") });
    }
}
