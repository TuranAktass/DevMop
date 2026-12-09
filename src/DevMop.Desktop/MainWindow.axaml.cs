using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DevMop.Desktop.ViewModels;

namespace DevMop.Desktop;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as WorkspaceViewModel)?.CancelCurrent();
    }

    private async void BrowseFolders(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not WorkspaceViewModel model || !StorageProvider.CanPickFolder) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a scan folder",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) model.RootInput = path;
    }

    private async void ExportScanReport(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not WorkspaceViewModel model || !StorageProvider.CanSave) return;
        await model.ExportScanReportAsync(async () =>
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export scan report",
                SuggestedFileName = $"DevMop-scan-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExtension = "zip",
                FileTypeChoices = [new FilePickerFileType("ZIP archive") { Patterns = ["*.zip"] }],
                ShowOverwritePrompt = false
            });
            return file?.TryGetLocalPath();
        });
    }
}
