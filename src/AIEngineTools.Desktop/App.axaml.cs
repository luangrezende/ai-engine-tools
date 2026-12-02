using AIEngineTools.Application;
using AIEngineTools.Desktop.Services;
using AIEngineTools.Desktop.ViewModels;
using AIEngineTools.Desktop.Views;
using AIEngineTools.Infrastructure;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AIEngineTools.Desktop;

public partial class App : Avalonia.Application
{
    private readonly CancellationTokenSource lifetime = new();
    private MainWindow? window;
    private MainViewModel? main;
    private HubApp? hub;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // XAML text is resolved when a view is built, so the language must be set before the first window exists.
            Loc.Use(Loc.Default(UiPreferences.Read(DataDir()).Language));
            window = new MainWindow { Icon = AppIcon.Create() };
            desktop.MainWindow = window;
            if (desktop.Args?.Contains("--hidden") != true)
            {
                window.Show();
            }
            desktop.ShutdownRequested += (_, _) => lifetime.Cancel();
            SettingsViewModel.LanguageChanged += () => Dispatcher.UIThread.Post(() => Rebuild(desktop));
            _ = StartAsync(desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static string DataDir() =>
        Environment.GetEnvironmentVariable("AIET_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIEngineTools");

    private async Task StartAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            hub = await HubFactory.CreateAsync(ct: lifetime.Token);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            window!.Content = new TextBlock { Text = Loc.F("Could not start: {0}", e.Message), Margin = new Avalonia.Thickness(32), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            return;
        }
        RequestedThemeVariant = hub.Settings.Theme == "Light" ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        Attach(window!, hub);
        CreateTray(desktop, hub);
        _ = WorkerControl.ListenForShowAsync(() => Dispatcher.UIThread.Post(ShowWindow), lifetime.Token);
        await main!.StartAsync(startWorker: false);
        var startup = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime;
        Directory.CreateDirectory(hub.Paths.Logs);
        await File.AppendAllTextAsync(Path.Combine(hub.Paths.Logs, "desktop-startup.log"),
            $"{DateTimeOffset.Now:O} startup_ms={startup.TotalMilliseconds:0} (process start to first screen with data)\n");
        if (Environment.GetEnvironmentVariable("AIET_NO_WORKER") != "1")
        {
            await main.UpdateWorkerAsync(true);
        }
    }

    private void Attach(MainWindow target, HubApp app)
    {
        main = new MainViewModel(app);
        main.SetFolderPicker(target.PickFolderAsync);
        target.HideOnClose = app.Settings.MinimizeToTray;
        target.DataContext = main;
    }

    // A new language needs new views and new view models (menu titles are built once); the old window closes behind the new one.
    private void Rebuild(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (hub is null || window is null)
        {
            return;
        }
        var old = window;
        window = new MainWindow { Icon = old.Icon, Width = old.Width, Height = old.Height, Position = old.Position, WindowState = old.WindowState, WindowStartupLocation = WindowStartupLocation.Manual };
        Attach(window, hub);
        desktop.MainWindow = window;
        window.Show();
        old.AllowClose = true;
        old.Close();
        CreateTray(desktop, hub);
        main!.Navigate("settings");
        _ = main.StartAsync(startWorker: false);
    }

    private void ShowWindow()
    {
        if (window is null)
        {
            return;
        }
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void CreateTray(IClassicDesktopStyleApplicationLifetime desktop, HubApp app)
    {
        var menu = new NativeMenu();
        var open = new NativeMenuItem(Loc.T("Open AI Engine Tools"));
        open.Click += (_, _) => ShowWindow();
        var sync = new NativeMenuItem(Loc.T("Sync projects now"));
        sync.Click += (_, _) => main?.SyncNowCommand.Execute(null);
        var audit = new NativeMenuItem(Loc.T("Run incremental audit now"));
        audit.Click += (_, _) => main?.AuditNowCommand.Execute(null);
        var quit = new NativeMenuItem(Loc.T("Quit (the worker keeps running)"));
        quit.Click += (_, _) =>
        {
            if (window is not null)
            {
                window.AllowClose = true;
            }
            desktop.Shutdown();
        };
        menu.Items.Add(open);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(sync);
        menu.Items.Add(audit);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);
        var tray = new TrayIcon { Icon = window!.Icon, ToolTipText = $"AI Engine Tools {app.Paths.Version}", Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => ShowWindow();
        TrayIcon.SetIcons(this, [tray]);
    }
}
