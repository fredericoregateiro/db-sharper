using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DbSharper.Views;

public partial class SqlPreviewDialog : Window
{
    public SqlPreviewDialog()
    {
        InitializeComponent();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
}
