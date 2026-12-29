using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DbSharper.ViewModels;

namespace DbSharper.Controls;

public partial class CommandPaletteOverlay : UserControl
{
    private CommandPaletteViewModel? _observedVm;

    public event EventHandler? PaletteClosed;

    public CommandPaletteOverlay()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnOverlayPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_observedVm is not null)
            _observedVm.PropertyChanged -= OnViewModelPropertyChanged;

        _observedVm = DataContext as CommandPaletteViewModel;
        if (_observedVm is not null)
            _observedVm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_observedVm is null)
            return;

        if (e.PropertyName == nameof(CommandPaletteViewModel.IsOpen))
        {
            if (_observedVm.IsOpen)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    PaletteSearchBox.Focus();
                    PaletteSearchBox.CaretIndex = PaletteSearchBox.Text?.Length ?? 0;
                    ResultsScrollViewer.Offset = new Vector(0, 0);
                }, DispatcherPriority.Input);
            }
            else
            {
                PaletteClosed?.Invoke(this, EventArgs.Empty);
            }
        }
        else if (e.PropertyName == nameof(CommandPaletteViewModel.SelectedRow) && _observedVm.IsOpen)
        {
            Dispatcher.UIThread.Post(ScrollSelectedRowIntoView, DispatcherPriority.Loaded);
        }
    }

    private void ScrollSelectedRowIntoView()
    {
        if (_observedVm?.SelectedRow is not { } selected)
            return;

        int idx = _observedVm.Rows.IndexOf(selected);
        if (idx < 0)
            return;

        var container = ResultsItemsControl.ContainerFromIndex(idx);
        container?.BringIntoView();
    }

    private void OnOverlayPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_observedVm is not { IsOpen: true } vm)
            return;

        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        switch (e.Key)
        {
            case Key.Down:
                vm.MoveSelection(1);
                e.Handled = true;
                break;

            case Key.Up:
                vm.MoveSelection(-1);
                e.Handled = true;
                break;

            case Key.PageDown:
                vm.MoveSelectionByPage(6);
                e.Handled = true;
                break;

            case Key.PageUp:
                vm.MoveSelectionByPage(-6);
                e.Handled = true;
                break;

            case Key.Enter:
                _ = vm.ExecuteSelectedAsync();
                e.Handled = true;
                break;

            case Key.Escape:
                vm.Close();
                e.Handled = true;
                break;

            case Key.Tab:
                vm.MoveScope(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
                break;

            case Key.Left:
            case Key.Right:
                if (string.IsNullOrEmpty(vm.SearchQuery) || e.KeyModifiers.HasFlag(primary))
                {
                    vm.MoveScope(e.Key == Key.Right ? 1 : -1);
                    e.Handled = true;
                }
                break;
        }
    }

    private void OnBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_observedVm is { IsOpen: true } vm)
        {
            vm.Close();
            e.Handled = true;
        }
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e) =>
        _observedVm?.Close();

    private void OnScopeButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_observedVm is not { } vm
            || (sender as Control)?.DataContext is not CommandPaletteScopeTabViewModel tab)
        {
            return;
        }

        vm.SelectScope(tab.Scope);
        Dispatcher.UIThread.Post(() => PaletteSearchBox.Focus(), DispatcherPriority.Input);
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_observedVm is not { } vm
            || (sender as Control)?.DataContext is not CommandPaletteRowViewModel row)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        vm.SelectItem(row);
        _ = vm.ExecuteItemAsync(row);
        e.Handled = true;
    }
}
