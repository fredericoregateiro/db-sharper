using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DbSharper.ViewModels;

namespace DbSharper.Views;

public partial class SettingsView : UserControl
{
    private const double DragThresholdPixels = 5.0;
    private static readonly DataFormat<ConnectionItemViewModel> ConnectionDragFormat =
        DataFormat.CreateInProcessFormat<ConnectionItemViewModel>("dbsharper-connection-reorder");

    private Point _dragStartPoint;
    private PointerPressedEventArgs? _dragPressedArgs;
    private ConnectionItemViewModel? _dragSourceItem;
    private bool _isDragging;

    public SettingsView()
    {
        InitializeComponent();

        DragDrop.AddDragOverHandler(ConnectionsSettingsList, OnConnectionsDragOver);
        DragDrop.AddDragLeaveHandler(ConnectionsSettingsList, OnConnectionsDragLeave);
        DragDrop.AddDropHandler(ConnectionsSettingsList, OnConnectionsDrop);
    }

    private void OnConnectionDragHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { IsConnectionReorderEnabled: true })
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if ((sender as Control)?.DataContext is not ConnectionItemViewModel item)
            return;

        _dragStartPoint = e.GetPosition(this);
        _dragPressedArgs = e;
        _dragSourceItem = item;
    }

    private async void OnConnectionDragHandlePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isDragging || _dragSourceItem is null || _dragPressedArgs is null)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ResetDragState();
            return;
        }

        var current = e.GetPosition(this);
        var dx = current.X - _dragStartPoint.X;
        var dy = current.Y - _dragStartPoint.Y;
        if ((dx * dx) + (dy * dy) < DragThresholdPixels * DragThresholdPixels)
            return;

        _isDragging = true;
        var source = _dragSourceItem;
        var pressedArgs = _dragPressedArgs;

        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ConnectionDragFormat, source));
            await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Move);
        }
        finally
        {
            ClearAllDropIndicators();
            ResetDragState();
        }
    }

    private void OnConnectionDragHandlePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
            ResetDragState();
    }

    private void OnConnectionsDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is not SettingsViewModel { IsConnectionReorderEnabled: true }
            || e.DataTransfer.TryGetValue(ConnectionDragFormat) is not { } source)
        {
            ClearAllDropIndicators();
            e.DragEffects = DragDropEffects.None;
            return;
        }

        var card = FindTargetConnectionCard(e.Source as Visual);
        if (card?.DataContext is not ConnectionItemViewModel target || ReferenceEquals(source, target))
        {
            ClearAllDropIndicators();
            e.DragEffects = DragDropEffects.None;
            return;
        }

        bool insertAfter = e.GetPosition(card).Y >= card.Bounds.Height / 2.0;
        SetDropIndicator(target, insertAfter);
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnConnectionsDragLeave(object? sender, DragEventArgs e)
    {
        ClearAllDropIndicators();
    }

    private void OnConnectionsDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (DataContext is not SettingsViewModel vm
                || !vm.IsConnectionReorderEnabled
                || e.DataTransfer.TryGetValue(ConnectionDragFormat) is not { } source)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }

            var card = FindTargetConnectionCard(e.Source as Visual);
            if (card?.DataContext is not ConnectionItemViewModel target || ReferenceEquals(source, target))
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }

            bool insertAfter = e.GetPosition(card).Y >= card.Bounds.Height / 2.0;
            vm.ReorderConnection(source, target, insertAfter);
            e.DragEffects = DragDropEffects.Move;
            e.Handled = true;
        }
        finally
        {
            ClearAllDropIndicators();
        }
    }

    private static Border? FindTargetConnectionCard(Visual? source)
    {
        return source?.FindAncestorOfType<Border>(includeSelf: true) is { } border
            && border.Classes.Contains("connection-card")
            ? border
            : source?
                .GetSelfAndVisualAncestors()
                .OfType<Border>()
                .FirstOrDefault(b => b.Classes.Contains("connection-card"));
    }

    private void SetDropIndicator(ConnectionItemViewModel activeTarget, bool insertAfter)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        foreach (var item in vm.FilteredConnections)
        {
            if (ReferenceEquals(item, activeTarget))
            {
                item.IsDropTargetBefore = !insertAfter;
                item.IsDropTargetAfter = insertAfter;
            }
            else
            {
                item.IsDropTargetBefore = false;
                item.IsDropTargetAfter = false;
            }
        }
    }

    private void ClearAllDropIndicators()
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        foreach (var item in vm.FilteredConnections)
        {
            item.IsDropTargetBefore = false;
            item.IsDropTargetAfter = false;
        }
    }

    private void ResetDragState()
    {
        _dragPressedArgs = null;
        _dragSourceItem = null;
        _isDragging = false;
    }

    private void OnConnectionCardGroupSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm
            || sender is not ComboBox { DataContext: ConnectionItemViewModel item, SelectedItem: ConnectionGroupOption option })
        {
            return;
        }

        if (string.Equals(item.GroupId, option.Id, StringComparison.OrdinalIgnoreCase))
            return;

        vm.AssignConnectionToGroup(item, option.Id);
    }
}
