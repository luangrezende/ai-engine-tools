using Avalonia;

namespace AIEngineTools.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var instance = new Mutex(true, @"Local\AIEngineTools.Desktop" + Infrastructure.HubInstance.Suffix, out var first);
        if (!first)
        {
            Services.WorkerControl.SignalExistingWindow();
            return 0;
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
