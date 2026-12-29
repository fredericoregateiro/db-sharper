using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DbSharper.Core.Providers;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class ConnectionDialog : Window
{
    public ConnectionDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ConnectionDialogViewModel vm)
            {
                vm.BrowseSqliteFileAsync = PickSqliteFileAsync;
                vm.BrowseSshKeyFileAsync = PickSshKeyFileAsync;
            }
        };
    }

    private async Task<string?> PickSqliteFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select SQLite Database",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SQLite Databases") { Patterns = SqliteFileHelper.FilePickerPatterns },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickSshKeyFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select SSH Private Key",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SSH Private Keys") { Patterns = ["id_*", "*.pem", "*.key"] },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionDialogViewModel vm)
            Close(vm.BuildProfile());
        else
            Close(null);
    }
}
