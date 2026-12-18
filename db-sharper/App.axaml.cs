using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DbSharper.Core.Providers;
using DbSharper.Theming;
using DbSharper.ViewModels;

namespace DbSharper;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeManager.ApplyTheme("Dark");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel();
            var startupFiles = SqliteFileHelper.ExtractFilePathsFromArgs(desktop.Args);
            if (startupFiles.Count > 0)
                vm.EnqueueStartupFile(startupFiles[0]);

            var win = new MainWindow { DataContext = vm };
            desktop.MainWindow = win;

            if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            {
                activatable.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs fileArgs && fileArgs.Files.Count > 0)
                    {
                        var localPath = fileArgs.Files
                            .Select(f => f.TryGetLocalPath())
                            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                        if (!string.IsNullOrWhiteSpace(localPath))
                        {
                            if (!vm.HasCompletedStartup)
                            {
                                vm.EnqueueStartupFile(localPath);
                            }
                            else
                            {
                                Dispatcher.UIThread.Post(() =>
                                {
                                    win.BringToFront();
                                    _ = win.HandleExternalSqliteFileAsync(localPath);
                                });
                            }
                        }
                    }
                };
            }

            if (Program.InstanceIpc is { IsPrimaryInstance: true } ipc)
            {
                ipc.StartListening(msg =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        win.BringToFront();
                        var firstFile = msg.FilePaths.FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(firstFile))
                            _ = win.HandleExternalSqliteFileAsync(firstFile);
                    });
                });
            }

            desktop.ShutdownRequested += (_, _) =>
            {
                Program.InstanceIpc?.Dispose();
                vm.SaveSession();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
