using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class GroupNameDialog : Window
{
    public GroupNameDialog()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            GroupNameInput.Focus();
            GroupNameInput.SelectAll();
        }, DispatcherPriority.Input);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
                e.Handled = true;
            }
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GroupNameDialogViewModel { CanConfirm: true } vm)
            Close(vm.GroupName.Trim());
    }
}
