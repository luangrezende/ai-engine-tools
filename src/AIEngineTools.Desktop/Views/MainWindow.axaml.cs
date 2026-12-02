using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace AIEngineTools.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public bool AllowClose { get; set; }

    public bool HideOnClose { get; set; } = true;

    public async Task<string?> PickFolderAsync()
    {
        var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Loc.T("Choose a folder") });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!AllowClose && HideOnClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
