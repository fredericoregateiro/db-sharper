using Avalonia.Controls;
using Avalonia.Interactivity;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class DatabaseMaintenanceDialog : Window
{
    public DatabaseMaintenanceDialog()
    {
        InitializeComponent();
        Opened += OnDialogOpened;
        Closing += (_, _) => (DataContext as DatabaseMaintenanceDialogViewModel)?.RequestCancelIfRunning();
    }

    private async void OnDialogOpened(object? sender, EventArgs e)
    {
        if (DataContext is DatabaseMaintenanceDialogViewModel vm)
            await vm.StartAsync();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
