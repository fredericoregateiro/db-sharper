using Avalonia.Controls;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class UpdateDialog : Window
{
    private UpdateDialogViewModel? _viewModel;

    public UpdateDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closing += OnWindowClosing;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.RequestClose -= OnRequestClose;

        _viewModel = DataContext as UpdateDialogViewModel;

        if (_viewModel is not null)
            _viewModel.RequestClose += OnRequestClose;
    }

    private void OnRequestClose() => Close();

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.RequestClose -= OnRequestClose;
            _viewModel.Dispose();
            _viewModel = null;
        }
    }
}
