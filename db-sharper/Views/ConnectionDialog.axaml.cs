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

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionDialogViewModel vm)
            Close(vm.BuildProfile());
        else
            Close(null);
    }
}
