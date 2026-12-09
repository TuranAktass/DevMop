using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DevMop.Desktop.ViewModels;
using DevMop.Infrastructure.LocalData;

namespace DevMop.Desktop;

public sealed partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var probe = desktop.Args is ["--verify-startup", var state] && Path.IsPathFullyQualified(state);
            var stateDirectory = probe ? desktop.Args![1] : AppDataDirectory.GetDefaultPath();
            var workspace = new DesktopWorkspace(stateDirectory);
            var viewModel = new WorkspaceViewModel(workspace);
            var window = new MainWindow { DataContext = viewModel };
            window.Opened += async (_, _) =>
            {
                await viewModel.InitializeAsync();
                if (probe)
                {
                    var initialized = await workspace.LoadSettingsAsync();
                    desktop.Shutdown(initialized.IsSuccess ? 0 : 1);
                }
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
