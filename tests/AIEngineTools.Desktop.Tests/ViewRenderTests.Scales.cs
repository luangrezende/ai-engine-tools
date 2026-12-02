using AIEngineTools.Desktop.ViewModels;
using AIEngineTools.Desktop.Views;
using AIEngineTools.Tests.Support;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace AIEngineTools.Desktop.Tests;

public sealed partial class ViewRenderTests
{
    private static readonly (double Scale, int Width, int Height)[] Shots =
    [
        (1.0, 1280, 820), (1.25, 1280, 820), (1.5, 1280, 820),
        (1.25, 900, 600), (1.5, 900, 600),
    ];

    // Headless pins RenderScaling to 1, so DPI is simulated with a ScaleTransform on the window content; the window is
    // (width × scale) by (height × scale) px, which gives the layout the same logical space as a scaled monitor.
    [Fact]
    [Trait("Category", "VisualAudit")]
    public Task Pages_render_at_125_and_150_percent_without_clipping() => OnUiThread(async () =>
    {
        await using var hub = await SeedAsync();
        var main = new MainViewModel(hub.App);
        var window = new MainWindow { DataContext = main, HideOnClose = false };
        var content = (Control)window.Content!;
        window.Content = null;
        var scaler = new LayoutTransformControl { Child = content };
        window.Content = scaler;
        var sink = new BindingErrorSink();
        Avalonia.Logging.Logger.Sink = sink;
        window.Show();
        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var folder = EvidenceFolder();
        var overflow = new List<string>();
        foreach (var (scale, width, height) in Shots)
        {
            scaler.LayoutTransform = new ScaleTransform(scale, scale);
            window.Width = width * scale;
            window.Height = height * scale;
            foreach (var (key, page) in main.AllPages)
            {
                main.Navigate(key);
                await page.RefreshAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(page, main.CurrentPage!.Active);
                var tag = $"{(int)(scale * 100)}pct-{width}x{height}";
                window.CaptureRenderedFrame()!.Save(Path.Combine(folder, $"{key}-{tag}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                foreach (var viewer in window.GetVisualDescendants().OfType<ScrollViewer>().Where(v => !v.GetVisualAncestors().OfType<TextBox>().Any()))
                {
                    if (viewer.Extent.Width > viewer.Viewport.Width + 1 && viewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
                        overflow.Add($"{tag} {key}: ScrollViewer horizontal {viewer.Extent.Width:0}>{viewer.Viewport.Width:0}");
                }
                foreach (var block in window.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && !string.IsNullOrEmpty(b.Text)))
                {
                    if (block.TextTrimming == TextTrimming.None && block.TextWrapping == TextWrapping.NoWrap && block.DesiredSize.Width > block.Bounds.Width + 1)
                        overflow.Add($"{tag} {key}: texto cortado '{Short(block.Text!)}' {block.DesiredSize.Width:0}>{block.Bounds.Width:0}");
                }
            }
        }
        window.AllowClose = true;
        window.Close();
        Avalonia.Logging.Logger.Sink = null;
        File.WriteAllLines(Path.Combine(folder, "overflow.txt"), overflow.Distinct());
        File.WriteAllLines(Path.Combine(folder, "binding-errors.txt"), sink.Errors.Distinct());
        Assert.Empty(sink.Errors);
    });

    private static string Short(string text) => text.Length > 40 ? text[..40] : text;

    private static string EvidenceFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AIEngineTools.slnx"))) dir = dir.Parent;
        var folder = Path.Combine(dir?.FullName ?? AppContext.BaseDirectory, "artifacts", "audit-evidence", "visual-escalas");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
