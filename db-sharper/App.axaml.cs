using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            var win = new MainWindow { DataContext = vm };
            desktop.MainWindow = win;
            desktop.ShutdownRequested += (_, _) => vm.SaveSession();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
