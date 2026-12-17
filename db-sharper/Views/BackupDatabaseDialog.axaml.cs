using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DbSharper.Views;

public partial class BackupDatabaseDialog : Window
{
    public BackupDatabaseDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(false);
}
