using Avalonia.Controls;
using Avalonia.Interactivity;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class RestoreBackupDialog : Window
{
    public RestoreBackupDialog()
    {
        InitializeComponent();
    }

    private void OnExistingDbPickClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RestoreBackupDialogViewModel vm
            && (sender as Control)?.DataContext is string dbName)
        {
            vm.TargetDatabaseName = dbName;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close(DataContext is RestoreBackupDialogViewModel vm && vm.RestoreSucceeded);
}
