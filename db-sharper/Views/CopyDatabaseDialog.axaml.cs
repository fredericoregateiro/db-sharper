using Avalonia.Controls;
using Avalonia.Interactivity;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class CopyDatabaseDialog : Window
{
    public CopyDatabaseDialog()
    {
        InitializeComponent();
    }

    private void OnExistingTargetDbPickClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CopyDatabaseDialogViewModel vm
            && (sender as Control)?.DataContext is string dbName)
        {
            vm.TargetDatabase = dbName;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close(DataContext is CopyDatabaseDialogViewModel vm && vm.CopySucceeded);
}
