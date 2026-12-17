using Avalonia.Controls;
using Avalonia.Interactivity;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class PasswordPromptDialog : Window
{
    public PasswordPromptDialog()
    {
        InitializeComponent();
        Opened += (_, _) => PasswordInput.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PasswordPromptDialogViewModel vm)
            Close(vm.Password);
        else
            Close(null);
    }
}
