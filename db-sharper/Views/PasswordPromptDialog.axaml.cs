using Avalonia.Controls;
using Avalonia.Interactivity;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class PasswordPromptDialog : Window
{
    public PasswordPromptDialog()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is PasswordPromptDialogViewModel vm)
            {
                if (vm.PromptDatabasePassword)
                    DatabasePasswordInput.Focus();
                else if (vm.PromptSshSecret)
                    SshSecretInput.Focus();
            }
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PasswordPromptDialogViewModel vm)
        {
            Close(new CredentialsPromptResult(
                vm.PromptDatabasePassword ? vm.DatabasePassword : null,
                vm.PromptSshSecret ? vm.SshSecret : null));
        }
        else
        {
            Close(null);
        }
    }
}
