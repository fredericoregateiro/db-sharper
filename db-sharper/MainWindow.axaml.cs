using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbSharper.Controls;
using DbSharper.Core.Export;
using DbSharper.Core.Maintenance;
using DbSharper.Core.Models;
using DbSharper.Core.Providers;
using DbSharper.Core.Sql;
using DbSharper.Theming;
using DbSharper.ViewModels;
using DbSharper.Views;

namespace DbSharper;

public partial class MainWindow : Window
{
    private const double ConnectionDragThresholdPixels = 5.0;
    private static readonly DataFormat<ConnectionTreeRowViewModel> SidebarRowDragFormat =
        DataFormat.CreateInProcessFormat<ConnectionTreeRowViewModel>("dbsharper-sidebar-connection-row");
    private static readonly IBrush InvalidDropBorderBrush = new SolidColorBrush(Color.Parse("#EF4444"));
    private double _savedSidebarWidth = 280;
    private QueryTabViewModel? _observedTab;
    private string? _cachedDragFilePath;
    private SqliteFileValidationResult? _cachedDragValidation;
    private Point _connDragStartPoint;
    private PointerPressedEventArgs? _connDragPressedArgs;
    private ConnectionTreeRowViewModel? _connDragSourceRow;
    private bool _isConnDragging;

    public MainWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => WireViewModel();
        Opened += OnWindowOpened;
        KeyDown += OnWindowKeyDown;
        AddHandler(KeyDownEvent, OnWindowPreviewKeyDown, RoutingStrategies.Tunnel);

        CommandPaletteOverlay.PaletteClosed += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm && !vm.IsSettingsOpen && vm.ActiveTab is not null)
                Dispatcher.UIThread.Post(() => SqlEditor.FocusEditor(), DispatcherPriority.Background);
        };

        ResultGrid.CellEditCommitted += (_, args) =>
        {
            if (DataContext is MainWindowViewModel vm)
                vm.ActiveTab?.HandleCellEdit(args);
        };

        ResultGrid.ToggleDeleteRowRequested += (_, row) =>
        {
            if (DataContext is MainWindowViewModel vm)
                vm.ActiveTab?.HandleToggleDeleteRow(row);
        };

        ResultGrid.ColumnSortRequested += async (_, args) =>
        {
            if (DataContext is MainWindowViewModel vm && vm.ActiveTab is { } tab)
                await tab.SortBrowseOrResultAsync(args.ColumnIndex, args.ColumnName, args.Descending);
        };

        ResultGrid.CellViewerRequested += async (_, args) => await OpenCellViewerAsync(args);

        ResultGrid.StatusMessageRequested += (_, message) =>
        {
            if (DataContext is MainWindowViewModel vm)
                vm.GlobalStatus = message;
        };

        ConnectionsList.AddHandler(PointerPressedEvent, OnConnectionsListPointerPressed, RoutingStrategies.Tunnel);
        ConnectionsList.AddHandler(PointerMovedEvent, OnConnectionsListPointerMoved, RoutingStrategies.Tunnel);
        ConnectionsList.AddHandler(PointerReleasedEvent, OnConnectionsListPointerReleased, RoutingStrategies.Tunnel);
        DragDrop.AddDragOverHandler(ConnectionsList, OnConnectionsListDragOver);
        DragDrop.AddDragLeaveHandler(ConnectionsList, OnConnectionsListDragLeave);
        DragDrop.AddDropHandler(ConnectionsList, OnConnectionsListDrop);
        SchemaTreeView.AddHandler(PointerPressedEvent, OnSchemaTreePointerPressed, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragEnterEvent, OnWindowFileDragEnter, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnWindowFileDragOver, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnWindowFileDragLeave, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnWindowFileDrop, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => HideFileDropOverlay();

        if (OperatingSystem.IsMacOS())
        {
            WindowCaptionButtons.IsVisible = false;
            LeftQuickConnectorPanel.Margin = new Thickness(76, 0, 0, 0);
        }

        SyncWindowChromeState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == OffScreenMarginProperty
            || change.Property == WindowStateProperty
            || change.Property == IsActiveProperty)
        {
            SyncWindowChromeState();
        }
    }

    private void SyncWindowChromeState()
    {
        if (WindowRootGrid is null)
            return;

        WindowRootGrid.Margin = OffScreenMargin;

        bool isMaximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.IsVisible = !isMaximized;
        RestoreGlyph.IsVisible = isMaximized;
        ToolTip.SetTip(MaximizeRestoreButton, isMaximized ? "Restore" : "Maximize");
        TopToolbarContentGrid.Opacity = IsActive ? 1.0 : 0.78;
    }

    private void OnMinimizeWindowClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreWindowClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseWindowClick(object? sender, RoutedEventArgs e) =>
        Close();

    private void WireViewModel()
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        vm.ShowConnectionDialogAsync = async dialogVm =>
        {
            var dlg = new ConnectionDialog { DataContext = dialogVm };
            return await dlg.ShowDialog<ConnectionProfile?>(this);
        };

        vm.ShowGroupNameDialogAsync = async dialogVm =>
        {
            var dlg = new GroupNameDialog { DataContext = dialogVm };
            return await dlg.ShowDialog<string?>(this);
        };

        vm.PromptCredentialsAsync = async (connName, promptDb, promptSsh, sshLabel) =>
        {
            var dlg = new PasswordPromptDialog
            {
                DataContext = new PasswordPromptDialogViewModel(connName, promptDb, promptSsh, sshLabel)
            };
            return await dlg.ShowDialog<CredentialsPromptResult?>(this);
        };

        vm.ConfirmSqlPreviewAsync = async (summary, sql) =>
        {
            var dlg = new SqlPreviewDialog { DataContext = new SqlPreviewDialogViewModel(summary, sql) };
            return await dlg.ShowDialog<bool>(this);
        };

        vm.ConfirmDestructiveSqlAsync = async (env, reason, sql) =>
        {
            var dlg = new DestructiveConfirmDialog { DataContext = new DestructiveConfirmDialogViewModel(env, reason, sql) };
            return await dlg.ShowDialog<bool>(this);
        };

        vm.PickSaveExportPathAsync = async (defaultName, ext) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Export {ext.ToUpperInvariant()}",
                SuggestedFileName = defaultName,
                DefaultExtension = ext
            });
            return file?.TryGetLocalPath();
        };

        vm.PickDemoDbSavePathAsync = async defaultName =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Demo SQLite Database",
                SuggestedFileName = defaultName,
                DefaultExtension = "sqlite",
                FileTypeChoices =
                [
                    new FilePickerFileType("SQLite Database") { Patterns = ["*.sqlite", "*.db"] }
                ]
            });
            return file?.TryGetLocalPath();
        };

        vm.PickOpenSqliteFileAsync = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open SQLite Database",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("SQLite Databases") { Patterns = SqliteFileHelper.FilePickerPatterns },
                    FilePickerFileTypes.All
                ]
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        };

        vm.CopyTextToClipboardAsync = async text =>
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(text);
        };

        vm.PickFolderAsync = async title =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        };

        vm.PickExecutablePathAsync = async (title, suggestedName) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };

        vm.ShowBackupDialogAsync = async dialogVm =>
        {
            dialogVm.PickSaveFileAsync = async (title, defaultName, ext) =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = title,
                    SuggestedFileName = defaultName,
                    DefaultExtension = ext
                });
                return file?.TryGetLocalPath();
            };

            var dlg = new BackupDatabaseDialog { DataContext = dialogVm };
            await dlg.ShowDialog<bool>(this);
        };

        vm.ShowRestoreDialogAsync = async dialogVm =>
        {
            dialogVm.PickOpenFileAsync = async title =>
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title,
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("Database Backups") { Patterns = ["*.sql", "*.sql.gz", "*.gz", "*.dump", "*.backup", "*.sqlite", "*.sqlite3", "*.db"] },
                        new FilePickerFileType("All Files") { Patterns = ["*.*"] }
                    ]
                });
                return files.Count > 0 ? files[0].TryGetLocalPath() : null;
            };

            var dlg = new RestoreBackupDialog { DataContext = dialogVm };
            return await dlg.ShowDialog<bool>(this);
        };

        vm.ShowCopyDatabaseDialogAsync = async dialogVm =>
        {
            var dlg = new CopyDatabaseDialog { DataContext = dialogVm };
            return await dlg.ShowDialog<bool>(this);
        };

        vm.ShowMaintenanceDialogAsync = async dialogVm =>
        {
            var dlg = new DatabaseMaintenanceDialog { DataContext = dialogVm };
            await dlg.ShowDialog(this);
        };

        vm.ShowUpdateDialogAsync = async dialogVm =>
        {
            var dlg = new UpdateDialog { DataContext = dialogVm };
            await dlg.ShowDialog(this);
        };

        vm.ShutdownForUpdate = () =>
        {
            vm.SaveSession();
            Program.ReleaseSingleInstanceLock();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown(0);
            else
                Close();
        };

        vm.OpenPathInExplorer = (path, selectFile) =>
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    if (selectFile && File.Exists(path))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                        {
                            UseShellExecute = true
                        });
                    }
                    else
                    {
                        var dir = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Process.Start(new ProcessStartInfo(dir)
                            {
                                UseShellExecute = true
                            });
                        }
                    }
                }
                else if (OperatingSystem.IsMacOS())
                {
                    var args = selectFile && File.Exists(path) ? $"-R \"{path}\"" : $"\"{path}\"";
                    Process.Start("open", args);
                }
                else
                {
                    var dir = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                    if (!string.IsNullOrEmpty(dir))
                        Process.Start("xdg-open", $"\"{dir}\"");
                }
            }
            catch
            {
                // Best-effort shell reveal; ignore OS launcher failures.
            }
        };

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ActiveTab))
            {
                AttachObservedTab(vm.ActiveTab);
                SyncResultGridStaging(vm.ActiveTab);
                SyncJsonViewerHost(vm, vm.ActiveTab);
                if (vm.ActiveTab is not null)
                    Dispatcher.UIThread.Post(() => SqlEditor.FocusEditor(), DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsSidebarVisible))
            {
                UpdateSidebarColumns(vm.IsSidebarVisible);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsSettingsOpen))
            {
                SyncSettingsHost(vm);
            }
            else if (e.PropertyName is nameof(MainWindowViewModel.JsonEditorFontFamily)
                or nameof(MainWindowViewModel.JsonEditorFontSize))
            {
                SyncJsonViewerHost(vm, vm.ActiveTab);
            }
        };

        UpdateSidebarColumns(vm.IsSidebarVisible);
        AttachObservedTab(vm.ActiveTab);
        SyncResultGridStaging(vm.ActiveTab);
        SyncJsonViewerHost(vm, vm.ActiveTab);
        SyncSettingsHost(vm);
    }

    private void AttachObservedTab(QueryTabViewModel? tab)
    {
        if (ReferenceEquals(_observedTab, tab))
            return;

        _observedTab?.PropertyChanged -= OnObservedTabPropertyChanged;

        _observedTab = tab;
        _observedTab?.PropertyChanged += OnObservedTabPropertyChanged;
    }

    private void OnObservedTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !ReferenceEquals(sender, vm.ActiveTab))
            return;

        if (e.PropertyName is nameof(QueryTabViewModel.ResultViewMode)
            or nameof(QueryTabViewModel.JsonResultText)
            or nameof(QueryTabViewModel.HasJsonResult)
            or nameof(QueryTabViewModel.IsGeneratingJson)
            or nameof(QueryTabViewModel.JsonWordWrap))
        {
            SyncJsonViewerHost(vm, vm.ActiveTab);
        }
    }

    private void SyncJsonViewerHost(MainWindowViewModel vm, QueryTabViewModel? tab)
    {
        if (tab?.IsJsonResultView == true)
        {
            if (JsonViewerHost.Content is not JsonResultViewer viewer)
            {
                viewer = new JsonResultViewer();
                JsonViewerHost.Content = viewer;
            }

            viewer.JsonText = tab.JsonResultText;
            viewer.HasResult = tab.HasJsonResult;
            viewer.IsGenerating = tab.IsGeneratingJson;
            viewer.WordWrap = tab.JsonWordWrap;
            viewer.ViewerFontFamily = vm.JsonEditorFontFamily;
            viewer.ViewerFontSize = vm.JsonEditorFontSize;
        }
        else if (JsonViewerHost.Content is JsonResultViewer existing)
        {
            existing.JsonText = string.Empty;
            JsonViewerHost.Content = null;
        }
    }

    private void SyncSettingsHost(MainWindowViewModel vm)
    {
        if (vm.IsSettingsOpen)
        {
            if (SettingsHost.Content is not SettingsView)
                SettingsHost.Content = new SettingsView { DataContext = vm.GetOrCreateSettings() };
        }
        else if (SettingsHost.Content is not null)
        {
            SettingsHost.Content = null;
            vm.ReleaseSettings();
        }
    }

    private void UpdateSidebarColumns(bool visible)
    {
        if (MainBodyGrid.ColumnDefinitions.Count < 2)
            return;

        if (visible)
        {
            var width = _savedSidebarWidth > 80 ? _savedSidebarWidth : 280;
            MainBodyGrid.ColumnDefinitions[0].Width = new GridLength(width);
            MainBodyGrid.ColumnDefinitions[1].Width = new GridLength(4);
        }
        else
        {
            var current = MainBodyGrid.ColumnDefinitions[0].Width.Value;
            if (current > 80)
                _savedSidebarWidth = current;
            MainBodyGrid.ColumnDefinitions[0].Width = new GridLength(0);
            MainBodyGrid.ColumnDefinitions[1].Width = new GridLength(0);
        }
    }

    private async Task OpenCellViewerAsync(CellViewerRequestedEventArgs args)
    {
        var vm = DataContext as MainWindowViewModel;

        if (args.DraftText is null && CellContentInspector.TryDetectImage(args.EffectiveValue, out var image) && image is not null)
        {
            var imgDialog = new CellImageViewerDialog();
            imgDialog.Configure(args.ColumnName, args.Row.DisplayRowIndex + 1, image);
            var action = await imgDialog.ShowDialog<CellImageViewerAction>(this);
            if (action != CellImageViewerAction.OpenAsText)
            {
                ResultGrid.FocusGrid();
                return;
            }
        }

        bool isBinary = args.EffectiveValue is byte[];
        bool canEditInTextEditor = args.IsEditable && !isBinary;
        string initialText = args.DraftText ?? (args.IsNull ? string.Empty : DataExporter.FormatCellDisplay(args.EffectiveValue));
        var syntaxMode = CellContentInspector.DetectSyntaxMode(initialText, args.ColumnDataType);
        var fontFamily = vm?.EditorFontFamily ?? FontHelper.BuildFontFamily(AppSettings.DefaultEditorFontFamily, FontHelper.EditorFallbackStack);
        var fontSize = vm?.EditorFontSize ?? AppSettings.DefaultEditorFontSize;

        var editorDialog = new CellEditorDialog();
        editorDialog.Configure(
            args.ColumnName,
            args.ColumnDataType,
            args.Row.DisplayRowIndex + 1,
            initialText,
            args.IsNull && args.DraftText is null,
            canEditInTextEditor,
            syntaxMode,
            fontFamily,
            fontSize);

        var result = await editorDialog.ShowDialog<CellEditorDialogResult?>(this);
        if (result is { Applied: true } && canEditInTextEditor)
        {
            vm?.ActiveTab?.HandleCellEdit(new CellEditCommittedEventArgs(args.Row, args.ColumnIndex, result.Text, result.SetNull));
            ResultGrid.RedrawRows();
        }

        ResultGrid.FocusGrid();
    }

    private void SyncResultGridStaging(QueryTabViewModel? tab)
    {
        if (tab is null)
            ResultGrid.BindStagingState(null, null, null);
        else
            ResultGrid.BindStagingState(tab.PendingCellEdits, tab.PendingRowInserts, tab.PendingRowDeletes);
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            await vm.InitializeStartupConnectionAsync();
            _ = vm.CheckForUpdatesOnStartupAsync();
        }
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Show();
        Activate();

        if (OperatingSystem.IsWindows() && !Topmost)
        {
            Topmost = true;
            Topmost = false;
        }
    }

    public async Task HandleExternalSqliteFileAsync(string filePath)
    {
        if (DataContext is MainWindowViewModel vm)
            await vm.OpenSqliteFileAsync(filePath);
    }

    private void OnConnectionsListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(ConnectionsList).Properties;
        var source = e.Source as Visual;
        var container = source?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

        if (props.IsRightButtonPressed)
        {
            ConnectionsList.SelectedItem = container?.DataContext is ConnectionTreeRowViewModel row
                ? row
                : null;
            return;
        }

        if (props.IsLeftButtonPressed
            && source?.FindAncestorOfType<Button>(includeSelf: true) is null
            && container?.DataContext is ConnectionTreeRowViewModel dragRow)
        {
            _connDragStartPoint = e.GetPosition(ConnectionsList);
            _connDragPressedArgs = e;
            _connDragSourceRow = dragRow;
        }
    }

    private async void OnConnectionsListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isConnDragging || _connDragSourceRow is null || _connDragPressedArgs is null)
            return;

        if (!e.GetCurrentPoint(ConnectionsList).Properties.IsLeftButtonPressed)
        {
            ResetConnectionDragState();
            return;
        }

        var current = e.GetPosition(ConnectionsList);
        var dx = current.X - _connDragStartPoint.X;
        var dy = current.Y - _connDragStartPoint.Y;
        if ((dx * dx) + (dy * dy) < ConnectionDragThresholdPixels * ConnectionDragThresholdPixels)
            return;

        _isConnDragging = true;
        var sourceRow = _connDragSourceRow;
        var pressedArgs = _connDragPressedArgs;

        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SidebarRowDragFormat, sourceRow));
            await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Move);
        }
        finally
        {
            ClearConnectionTreeDropIndicators();
            ResetConnectionDragState();
        }
    }

    private void OnConnectionsListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isConnDragging)
            ResetConnectionDragState();
    }

    private void OnConnectionsListDragOver(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || e.DataTransfer.TryGetValue(SidebarRowDragFormat) is not { } sourceRow)
        {
            return;
        }

        e.Handled = true;
        var targetContainer = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        var targetRow = targetContainer?.DataContext as ConnectionTreeRowViewModel;

        if (sourceRow.IsConnection && sourceRow.Connection is { } sourceConn)
        {
            if (targetRow is null)
            {
                ClearConnectionTreeDropIndicators();
                e.DragEffects = !string.IsNullOrWhiteSpace(sourceConn.GroupId)
                    ? DragDropEffects.Move
                    : DragDropEffects.None;
                return;
            }

            if (ReferenceEquals(sourceRow, targetRow))
            {
                ClearConnectionTreeDropIndicators();
                e.DragEffects = DragDropEffects.None;
                return;
            }

            if (targetRow.IsGroup && targetRow.Group is not null)
            {
                SetConnectionTreeDropIndicator(targetRow, before: false, after: false, inside: true);
                e.DragEffects = DragDropEffects.Move;
                return;
            }

            if (targetRow.IsConnection && targetRow.Connection is not null)
            {
                bool insertAfter = e.GetPosition(targetContainer!).Y >= targetContainer!.Bounds.Height / 2.0;
                SetConnectionTreeDropIndicator(targetRow, before: !insertAfter, after: insertAfter, inside: false);
                e.DragEffects = DragDropEffects.Move;
                return;
            }
        }
        else if (sourceRow.IsGroup && sourceRow.Group is not null
            && targetRow is { IsGroup: true, Group: not null }
            && !ReferenceEquals(sourceRow, targetRow))
        {
            bool insertAfter = e.GetPosition(targetContainer!).Y >= targetContainer!.Bounds.Height / 2.0;
            SetConnectionTreeDropIndicator(targetRow, before: !insertAfter, after: insertAfter, inside: false);
            e.DragEffects = DragDropEffects.Move;
            return;
        }

        ClearConnectionTreeDropIndicators();
        e.DragEffects = DragDropEffects.None;
    }

    private void OnConnectionsListDragLeave(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(SidebarRowDragFormat) is not null)
            ClearConnectionTreeDropIndicators();
    }

    private void OnConnectionsListDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || e.DataTransfer.TryGetValue(SidebarRowDragFormat) is not { } sourceRow)
        {
            return;
        }

        e.Handled = true;
        try
        {
            var targetContainer = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            var targetRow = targetContainer?.DataContext as ConnectionTreeRowViewModel;

            if (sourceRow.IsConnection && sourceRow.Connection is { } sourceConn)
            {
                if (targetRow is null)
                {
                    if (!string.IsNullOrWhiteSpace(sourceConn.GroupId))
                    {
                        vm.AssignConnectionToGroup(sourceConn, null);
                        e.DragEffects = DragDropEffects.Move;
                    }
                    else
                    {
                        e.DragEffects = DragDropEffects.None;
                    }
                    return;
                }

                if (ReferenceEquals(sourceRow, targetRow))
                {
                    e.DragEffects = DragDropEffects.None;
                    return;
                }

                if (targetRow.IsGroup && targetRow.Group is { } targetGroup)
                {
                    vm.AssignConnectionToGroup(sourceConn, targetGroup.Id);
                    e.DragEffects = DragDropEffects.Move;
                    return;
                }

                if (targetRow.IsConnection && targetRow.Connection is { } targetConn)
                {
                    bool insertAfter = e.GetPosition(targetContainer!).Y >= targetContainer!.Bounds.Height / 2.0;
                    vm.DropConnectionOnConnection(sourceConn, targetConn, insertAfter);
                    e.DragEffects = DragDropEffects.Move;
                    return;
                }
            }
            else if (sourceRow.IsGroup && sourceRow.Group is { } sourceGroup
                && targetRow is { IsGroup: true, Group: { } targetGroup }
                && !ReferenceEquals(sourceRow, targetRow))
            {
                bool insertAfter = e.GetPosition(targetContainer!).Y >= targetContainer!.Bounds.Height / 2.0;
                vm.MoveConnectionGroupTo(sourceGroup, targetGroup, insertAfter);
                e.DragEffects = DragDropEffects.Move;
                return;
            }

            e.DragEffects = DragDropEffects.None;
        }
        finally
        {
            ClearConnectionTreeDropIndicators();
        }
    }

    private void SetConnectionTreeDropIndicator(
        ConnectionTreeRowViewModel activeTarget,
        bool before,
        bool after,
        bool inside)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        foreach (var row in vm.ConnectionTree)
        {
            if (ReferenceEquals(row, activeTarget))
            {
                row.IsDropTargetBefore = before;
                row.IsDropTargetAfter = after;
                row.IsDropTargetInside = inside;
            }
            else
            {
                row.IsDropTargetBefore = false;
                row.IsDropTargetAfter = false;
                row.IsDropTargetInside = false;
            }
        }
    }

    private void ClearConnectionTreeDropIndicators()
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        foreach (var row in vm.ConnectionTree)
        {
            row.IsDropTargetBefore = false;
            row.IsDropTargetAfter = false;
            row.IsDropTargetInside = false;
        }
    }

    private void ResetConnectionDragState()
    {
        _connDragPressedArgs = null;
        _connDragSourceRow = null;
        _isConnDragging = false;
    }

    private void OnConnectionsContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            e.Cancel = true;
            return;
        }

        ConnectionsContextMenu.Items.Clear();

        if (ConnectionsList.SelectedItem is not ConnectionTreeRowViewModel selectedRow)
        {
            ConnectionsContextMenu.Items.Add(CreateMenuItem("New Connection...", async () => await vm.NewConnectionCommand.ExecuteAsync(null)));
            ConnectionsContextMenu.Items.Add(CreateMenuItem("New Group...", async () => await vm.NewConnectionGroupAsync()));
            return;
        }

        if (selectedRow.IsGroup && selectedRow.Group is { } groupVm)
        {
            int groupIdx = vm.ConnectionGroups.IndexOf(groupVm);
            var groupState = ContextMenuRules.BuildConnectionGroupMenuState(
                groupVm.Name,
                groupVm.TotalCount,
                groupVm.IsExpanded,
                groupIdx,
                vm.ConnectionGroups.Count);

            ConnectionsContextMenu.Items.Add(CreateMenuItem(
                "New Connection in Group...",
                async () => await vm.NewConnectionInGroupAsync(groupVm)));
            ConnectionsContextMenu.Items.Add(CreateMenuItem(
                groupState.ToggleExpandLabel,
                () =>
                {
                    vm.ToggleConnectionGroupExpanded(groupVm);
                    return Task.CompletedTask;
                }));
            ConnectionsContextMenu.Items.Add(new Separator());
            ConnectionsContextMenu.Items.Add(CreateMenuItem(
                "Rename Group...",
                async () => await vm.RenameConnectionGroupAsync(groupVm)));

            if (groupState.CanMoveUp)
            {
                ConnectionsContextMenu.Items.Add(CreateMenuItem("Move Up", () =>
                {
                    vm.MoveConnectionGroupUp(groupVm);
                    return Task.CompletedTask;
                }));
            }

            if (groupState.CanMoveDown)
            {
                ConnectionsContextMenu.Items.Add(CreateMenuItem("Move Down", () =>
                {
                    vm.MoveConnectionGroupDown(groupVm);
                    return Task.CompletedTask;
                }));
            }

            ConnectionsContextMenu.Items.Add(new Separator());
            var deleteGroupItem = CreateMenuItem(
                "Delete Group",
                () =>
                {
                    vm.TryDeleteConnectionGroup(groupVm);
                    return Task.CompletedTask;
                },
                isEnabled: groupState.CanDelete);
            if (!groupState.CanDelete && !string.IsNullOrWhiteSpace(groupState.DeleteDisabledTooltip))
            {
                ToolTip.SetShowOnDisabled(deleteGroupItem, true);
                ToolTip.SetTip(deleteGroupItem, groupState.DeleteDisabledTooltip);
            }
            ConnectionsContextMenu.Items.Add(deleteGroupItem);
            return;
        }

        if (selectedRow.Connection is not { } item)
        {
            e.Cancel = true;
            return;
        }

        var state = ContextMenuRules.BuildConnectionMenuState(
            item.Profile,
            item.IsConnected,
            vm.ActiveEffectiveEngine,
            vm.ActiveDatabase);

        if (state.ShowConnect)
            ConnectionsContextMenu.Items.Add(CreateMenuItem("Connect", async () => await vm.ConnectAsync(item)));

        if (state.ShowTestConnection)
        {
            ConnectionsContextMenu.Items.Add(CreateMenuItem(
                item.IsTesting ? "Testing..." : "Test Connection",
                async () => await vm.TestConnectionFromMenuAsync(item),
                isEnabled: !item.IsTesting));
        }

        if (state.ShowDisconnect)
            ConnectionsContextMenu.Items.Add(CreateMenuItem("Disconnect", async () => await vm.DisconnectAsync()));

        if (state.ShowRefresh)
            ConnectionsContextMenu.Items.Add(CreateMenuItem("Refresh", async () => await vm.RefreshConnectionContextAsync()));

        ConnectionsContextMenu.Items.Add(CreateMenuItem("Edit", async () => await vm.EditConnectionCommand.ExecuteAsync(item)));
        ConnectionsContextMenu.Items.Add(BuildMoveToGroupSubmenu(vm, item));
        ConnectionsContextMenu.Items.Add(new Separator());
        ConnectionsContextMenu.Items.Add(CreateMenuItem(
            "Backup Database...",
            async () => await vm.OpenBackupDialogForAsync(item, state.MaintenanceTargetDatabase)));
        ConnectionsContextMenu.Items.Add(CreateMenuItem(
            "Restore Backup...",
            async () => await vm.OpenRestoreDialogForAsync(item, state.MaintenanceTargetDatabase)));
        ConnectionsContextMenu.Items.Add(CreateMenuItem(
            "Copy Database...",
            async () => await vm.OpenCopyDatabaseDialogForAsync(item, state.MaintenanceTargetDatabase)));

        if (state.ShowMaintenance)
        {
            ConnectionsContextMenu.Items.Add(new Separator());
            ConnectionsContextMenu.Items.Add(BuildMaintenanceSubmenu(
                state.MaintenanceOperations,
                state.IsReadOnly,
                op => vm.RunMaintenanceOperationAsync(item, state.MaintenanceTargetDatabase, null, null, op)));
        }

        ConnectionsContextMenu.Items.Add(new Separator());
        ConnectionsContextMenu.Items.Add(CreateMenuItem("Delete", async () => await vm.DeleteConnectionCommand.ExecuteAsync(item)));
    }

    private static MenuItem BuildMoveToGroupSubmenu(MainWindowViewModel vm, ConnectionItemViewModel item)
    {
        var submenu = new MenuItem { Header = "Move to Group" };

        foreach (var group in vm.ConnectionGroups)
        {
            bool isCurrent = string.Equals(item.GroupId, group.Id, StringComparison.OrdinalIgnoreCase);
            var targetGroupId = group.Id;
            var header = isCurrent ? $"✓ {group.Name}" : group.Name;
            submenu.Items.Add(CreateMenuItem(
                header,
                () =>
                {
                    vm.AssignConnectionToGroup(item, targetGroupId);
                    return Task.CompletedTask;
                },
                isEnabled: !isCurrent));
        }

        if (!string.IsNullOrWhiteSpace(item.GroupId))
        {
            if (submenu.Items.Count > 0)
                submenu.Items.Add(new Separator());

            submenu.Items.Add(CreateMenuItem("Remove from Group", () =>
            {
                vm.AssignConnectionToGroup(item, null);
                return Task.CompletedTask;
            }));
        }

        if (submenu.Items.Count > 0)
            submenu.Items.Add(new Separator());

        submenu.Items.Add(CreateMenuItem(
            "+ New Group...",
            async () => await vm.MoveConnectionToNewGroupAsync(item)));

        return submenu;
    }

    private void OnSchemaTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SchemaTreeView).Properties.IsRightButtonPressed)
            return;

        if (e.Source is Visual source)
        {
            var container = source.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (container?.DataContext is SchemaTreeNodeViewModel node)
                SchemaTreeView.SelectedItem = node;
        }
    }

    private void OnSchemaTreeContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || SchemaTreeView.SelectedItem is not SchemaTreeNodeViewModel node
            || vm.ActiveProfile is null)
        {
            e.Cancel = true;
            return;
        }

        var kind = node.Kind switch
        {
            SchemaNodeKind.Database => SchemaContextNodeKind.Database,
            SchemaNodeKind.Schema => SchemaContextNodeKind.Schema,
            SchemaNodeKind.Table => SchemaContextNodeKind.Table,
            SchemaNodeKind.View => SchemaContextNodeKind.View,
            SchemaNodeKind.Procedure => SchemaContextNodeKind.Procedure,
            SchemaNodeKind.Function => SchemaContextNodeKind.Function,
            SchemaNodeKind.Trigger => SchemaContextNodeKind.Trigger,
            SchemaNodeKind.Sequence => SchemaContextNodeKind.Sequence,
            SchemaNodeKind.Event => SchemaContextNodeKind.Event,
            SchemaNodeKind.Column => SchemaContextNodeKind.Column,
            SchemaNodeKind.Index => SchemaContextNodeKind.Index,
            SchemaNodeKind.ForeignKey => SchemaContextNodeKind.ForeignKey,
            _ => SchemaContextNodeKind.Folder
        };

        var state = ContextMenuRules.BuildSchemaNodeMenuState(
            kind,
            node.SchemaName,
            node.TableName ?? node.ObjectName,
            vm.ActiveEffectiveEngine ?? vm.ActiveProfile.Engine,
            vm.ActiveDatabase,
            vm.SupportsDatabaseSwitching,
            vm.ActiveProfile.AccessMode);

        if (state.CancelMenu)
        {
            e.Cancel = true;
            return;
        }

        var activeConn = vm.Connections.FirstOrDefault(c => c.IsConnected);
        var groups = new List<List<object>>();

        var connectionGroup = new List<object>();
        if (state.ShowConnectToDatabase && !string.IsNullOrWhiteSpace(node.SchemaName))
        {
            var dbToConnect = node.SchemaName;
            connectionGroup.Add(CreateMenuItem("Connect to Database", async () => await vm.SwitchDatabaseAsync(dbToConnect)));
        }
        if (state.ShowRefreshSchema)
            connectionGroup.Add(CreateMenuItem("Refresh Schema", async () => await vm.RefreshSchemaAsync()));
        if (connectionGroup.Count > 0)
            groups.Add(connectionGroup);

        if (state.ShowDatabaseTransferActions)
        {
            var targetDb = node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName)
                ? node.SchemaName
                : vm.ActiveDatabase;

            groups.Add(
            [
                CreateMenuItem("Backup Database...", async () => await vm.OpenBackupDialogForAsync(activeConn, targetDb)),
                CreateMenuItem("Restore Backup...", async () => await vm.OpenRestoreDialogForAsync(activeConn, targetDb)),
                CreateMenuItem("Copy Database...", async () => await vm.OpenCopyDatabaseDialogForAsync(activeConn, targetDb))
            ]);
        }

        var objectGroup = new List<object>();
        if (state.ShowBrowseData && !string.IsNullOrWhiteSpace(node.TableName))
        {
            var schemaName = node.SchemaName;
            var tableName = node.TableName;
            objectGroup.Add(CreateMenuItem(
                state.BrowseDataLabel,
                async () => await vm.OpenTableInActiveOrNewTabAsync(schemaName, tableName)));
        }
        if (state.ShowSelectTop100 && !string.IsNullOrWhiteSpace(node.TableName))
        {
            var schemaName = node.SchemaName;
            var tableName = node.TableName;
            objectGroup.Add(CreateMenuItem(
                "New SELECT TOP 100",
                () =>
                {
                    vm.InsertSelectTop100(schemaName, tableName);
                    return Task.CompletedTask;
                }));
        }
        if (objectGroup.Count > 0)
            groups.Add(objectGroup);

        var ddlAndCopyGroup = new List<object>();
        if (!string.IsNullOrWhiteSpace(state.ViewSqlLabel))
        {
            ddlAndCopyGroup.Add(CreateMenuItem(
                state.ViewSqlLabel,
                async () => await vm.OpenObjectDdlInNewTabAsync(node)));
        }
        if (!string.IsNullOrWhiteSpace(state.CopySqlLabel))
        {
            ddlAndCopyGroup.Add(CreateMenuItem(
                state.CopySqlLabel,
                async () => await vm.CopyObjectDdlAsync(node)));
        }
        if (!string.IsNullOrWhiteSpace(state.CopyNameLabel))
        {
            var textToCopy = node.ObjectName ?? node.Title;
            ddlAndCopyGroup.Add(CreateMenuItem(state.CopyNameLabel, async () =>
            {
                if (vm.CopyTextToClipboardAsync is not null)
                {
                    await vm.CopyTextToClipboardAsync(textToCopy);
                    vm.GlobalStatus = $"Copied '{textToCopy}' to clipboard";
                }
            }));
        }
        if (ddlAndCopyGroup.Count > 0)
            groups.Add(ddlAndCopyGroup);

        if (state.ShowMaintenance && activeConn is not null)
        {
            var maintSchema = state.MaintenanceScope == MaintenanceTargetScope.Table ? node.SchemaName : null;
            var maintTable = state.MaintenanceScope == MaintenanceTargetScope.Table ? node.TableName : null;
            groups.Add(
            [
                BuildMaintenanceSubmenu(
                    state.MaintenanceOperations,
                    state.IsReadOnly,
                    op => vm.RunMaintenanceOperationAsync(activeConn, state.MaintenanceTargetDatabase, maintSchema, maintTable, op))
            ]);
        }

        if (groups.Count == 0)
        {
            e.Cancel = true;
            return;
        }

        SchemaTreeContextMenu.Items.Clear();
        for (int g = 0; g < groups.Count; g++)
        {
            if (g > 0)
                SchemaTreeContextMenu.Items.Add(new Separator());

            foreach (var menuItem in groups[g])
                SchemaTreeContextMenu.Items.Add(menuItem);
        }
    }

    private static MenuItem CreateMenuItem(string header, Func<Task> onClick, bool isEnabled = true)
    {
        var mi = new MenuItem
        {
            Header = header,
            IsEnabled = isEnabled
        };
        mi.Click += async (_, _) => await onClick();
        return mi;
    }

    private static MenuItem BuildMaintenanceSubmenu(
        IReadOnlyList<MaintenanceOperationDescriptor> ops,
        bool isReadOnly,
        Func<MaintenanceOperationDescriptor, Task> onInvoke)
    {
        var submenu = new MenuItem { Header = "Maintenance" };
        foreach (var op in ops)
        {
            if (op.StartsNewGroup && submenu.Items.Count > 0)
                submenu.Items.Add(new Separator());

            bool enabled = ContextMenuRules.IsOperationEnabled(op, isReadOnly);
            var mi = new MenuItem
            {
                Header = op.DisplayName,
                IsEnabled = enabled
            };
            ToolTip.SetShowOnDisabled(mi, true);
            ToolTip.SetTip(mi, enabled ? op.Description : $"Blocked in Read-Only mode. {op.Description}");
            mi.Click += async (_, _) => await onInvoke(op);
            submenu.Items.Add(mi);
        }

        return submenu;
    }

    private async void OnConnectionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        if (DataContext is not MainWindowViewModel vm
            || ConnectionsList.SelectedItem is not ConnectionTreeRowViewModel row)
        {
            return;
        }

        if (row.IsGroup && row.Group is not null)
        {
            vm.ToggleConnectionGroupExpanded(row.Group);
        }
        else if (row.Connection is { IsConnected: false } item)
        {
            await vm.ConnectAsync(item);
        }
    }

    private void OnConnectionGroupChevronClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (sender as Control)?.DataContext is ConnectionTreeRowViewModel { Group: not null } row)
        {
            vm.ToggleConnectionGroupExpanded(row.Group);
            e.Handled = true;
        }
    }

    private async void OnConnectionsListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || ConnectionsList.SelectedItem is not ConnectionTreeRowViewModel row)
        {
            return;
        }

        if (e.Key == Key.Right && row.IsGroup && row.Group is { IsExpanded: false } expandGroup)
        {
            vm.SetConnectionGroupExpanded(expandGroup, true);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            if (row.IsGroup && row.Group is { IsExpanded: true } collapseGroup)
            {
                vm.SetConnectionGroupExpanded(collapseGroup, false);
                e.Handled = true;
            }
            else if (row.IsGroupedConnection && row.Connection is not null)
            {
                var parentRow = vm.ConnectionTree.FirstOrDefault(r =>
                    r.IsGroup && string.Equals(r.Group?.Id, row.Connection.GroupId, StringComparison.OrdinalIgnoreCase));
                if (parentRow is not null)
                {
                    ConnectionsList.SelectedItem = parentRow;
                    ConnectionsList.ScrollIntoView(parentRow);
                    e.Handled = true;
                }
            }
        }
        else if (e.Key == Key.Enter)
        {
            if (row.IsGroup && row.Group is not null)
            {
                vm.ToggleConnectionGroupExpanded(row.Group);
                e.Handled = true;
            }
            else if (row.Connection is { IsConnected: false } item)
            {
                await vm.ConnectAsync(item);
                e.Handled = true;
            }
        }
    }

    private void OnSchemaChevronClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node)
        {
            vm.ToggleSchemaNodeExpand(node);
            e.Handled = true;
        }
    }

    private void OnSchemaFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(vm.SchemaFilter))
            {
                vm.ClearSchemaFilterCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Down && vm.SchemaTree.Count > 0)
        {
            int targetIndex = 0;
            for (int i = 0; i < vm.SchemaTree.Count; i++)
            {
                var k = vm.SchemaTree[i].Kind;
                if (k != SchemaNodeKind.Schema && k != SchemaNodeKind.Folder)
                {
                    targetIndex = i;
                    break;
                }
            }
            var target = vm.SchemaTree[targetIndex];
            SchemaTreeView.SelectedItem = target;
            SchemaTreeView.ScrollIntoView(target);
            SchemaTreeView.Focus();
            e.Handled = true;
        }
    }

    private async void OnSchemaTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm
            || SchemaTreeView.SelectedItem is not SchemaTreeNodeViewModel node)
        {
            return;
        }

        if (e.Key == Key.Right)
        {
            if (node.HasChildren && !node.IsExpanded)
            {
                vm.SetSchemaNodeExpanded(node, true);
                e.Handled = true;
            }
            else if (node.HasChildren && node.IsExpanded)
            {
                int idx = vm.SchemaTree.IndexOf(node);
                if (idx >= 0 && idx + 1 < vm.SchemaTree.Count)
                {
                    var next = vm.SchemaTree[idx + 1];
                    SchemaTreeView.SelectedItem = next;
                    SchemaTreeView.ScrollIntoView(next);
                }
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Left)
        {
            if (node.HasChildren && node.IsExpanded)
            {
                vm.SetSchemaNodeExpanded(node, false);
                e.Handled = true;
            }
            else if (node.Parent is not null)
            {
                SchemaTreeView.SelectedItem = node.Parent;
                SchemaTreeView.ScrollIntoView(node.Parent);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Enter)
        {
            if (node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName))
            {
                if (!string.Equals(node.SchemaName, vm.ActiveDatabase, StringComparison.OrdinalIgnoreCase))
                    await vm.SwitchDatabaseAsync(node.SchemaName);
                e.Handled = true;
            }
            else if (node.Kind is SchemaNodeKind.Table or SchemaNodeKind.View
                && !string.IsNullOrWhiteSpace(node.TableName))
            {
                await vm.OpenTableInActiveOrNewTabAsync(node.SchemaName, node.TableName);
                e.Handled = true;
            }
            else if (node.Kind is SchemaNodeKind.Procedure
                or SchemaNodeKind.Function
                or SchemaNodeKind.Trigger
                or SchemaNodeKind.Sequence
                or SchemaNodeKind.Event)
            {
                await vm.OpenObjectDdlInNewTabAsync(node);
                e.Handled = true;
            }
            else if (node.HasChildren)
            {
                vm.ToggleSchemaNodeExpand(node);
                e.Handled = true;
            }
        }
    }

    private async void OnSchemaTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node)
        {
            if (node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName))
            {
                if (!string.Equals(node.SchemaName, vm.ActiveDatabase, StringComparison.OrdinalIgnoreCase))
                    await vm.SwitchDatabaseAsync(node.SchemaName);
            }
            else if (node.Kind is SchemaNodeKind.Table or SchemaNodeKind.View
                && !string.IsNullOrWhiteSpace(node.TableName))
            {
                await vm.OpenTableInActiveOrNewTabAsync(node.SchemaName, node.TableName);
            }
            else if (node.Kind is SchemaNodeKind.Procedure
                or SchemaNodeKind.Function
                or SchemaNodeKind.Trigger
                or SchemaNodeKind.Sequence
                or SchemaNodeKind.Event)
            {
                await vm.OpenObjectDdlInNewTabAsync(node);
            }
            else if (node.HasChildren)
            {
                vm.ToggleSchemaNodeExpand(node);
            }
        }
    }

    private void OnHistoryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && HistoryList.SelectedItem is QueryHistoryEntry entry)
            vm.LoadHistoryEntry(entry);
    }

    private void OnConnectionPickerFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.ConnectionQuickFilter = string.Empty;

        Dispatcher.UIThread.Post(() => ConnectionQuickSearchBox.Focus(), DispatcherPriority.Input);
    }

    private async void OnDatabasePickerFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (!vm.SupportsDatabaseSwitching)
        {
            DatabasePickerButton.Flyout?.Hide();
            return;
        }

        vm.DatabaseFilter = string.Empty;
        Dispatcher.UIThread.Post(() => DatabaseQuickSearchBox.Focus(), DispatcherPriority.Input);

        if (vm.AvailableDatabases.Count == 0)
            await vm.RefreshConnectionContextAsync();
    }

    private async void OnQuickConnectionItemClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        var dataContext = (sender as Control)?.DataContext;
        var item = dataContext switch
        {
            QuickConnectionRowViewModel row => row.Connection,
            ConnectionItemViewModel conn => conn,
            _ => null
        };
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null && item is not null && !item.IsConnected)
            await vm.ConnectAsync(item);
    }

    private async void OnQuickNewConnectionClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.NewConnectionCommand.ExecuteAsync(null);
    }

    private async void OnQuickOpenSqliteFileClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.OpenSqliteFileDialogCommand.ExecuteAsync(null);
    }

    private async void OnQuickDisconnectClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.DisconnectAsync();
    }

    private async void OnQuickDatabaseItemClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        var option = (sender as Control)?.DataContext as DatabaseOptionViewModel;
        DatabasePickerButton.Flyout?.Hide();
        if (vm is not null && option is not null && !option.IsSelected)
            await vm.SwitchDatabaseAsync(option.Name);
    }

    private async void OnQuickRefreshDatabasesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            await vm.RefreshConnectionContextAsync();
    }

    private async void OnQuickBackupActiveDbClick(object? sender, RoutedEventArgs e)
    {
        DatabasePickerButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
        {
            var conn = vm.Connections.FirstOrDefault(c => c.IsConnected);
            await vm.OpenBackupDialogForAsync(conn, vm.ActiveDatabase);
        }
    }

    private async void OnQuickCopyActiveDbClick(object? sender, RoutedEventArgs e)
    {
        DatabasePickerButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
        {
            var conn = vm.Connections.FirstOrDefault(c => c.IsConnected);
            await vm.OpenCopyDatabaseDialogForAsync(conn, vm.ActiveDatabase);
        }
    }

    private async void OnQuickAccessModeReadOnlyClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        AccessModePickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.SetActiveAccessModeAsync(AccessMode.ReadOnly);
    }

    private async void OnQuickAccessModeReadWriteClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        AccessModePickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.SetActiveAccessModeAsync(AccessMode.ReadWriteSafe);
    }

    private async void OnQuickAccessModeFullClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        AccessModePickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.SetActiveAccessModeAsync(AccessMode.Full);
    }

    private void OnWindowPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        if (e.Key == Key.K && e.KeyModifiers == primary)
        {
            if (vm.CommandPalette.IsOpen)
                vm.CommandPalette.Close();
            else
                vm.CommandPalette.Open(CommandPaletteScope.All);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.P && e.KeyModifiers == (primary | KeyModifiers.Shift))
        {
            vm.CommandPalette.Open(CommandPaletteScope.Commands);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.P && e.KeyModifiers == primary)
        {
            vm.CommandPalette.Open(CommandPaletteScope.Objects);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.N && e.KeyModifiers == (primary | KeyModifiers.Shift))
        {
            if (vm.CommandPalette.IsOpen)
                vm.CommandPalette.Close();
            vm.NewConnectionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && vm.CommandPalette.IsOpen)
        {
            vm.CommandPalette.Close();
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control)
        {
            vm.ToggleSettingsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.O
            && (e.KeyModifiers == KeyModifiers.Control
                || (OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Meta)))
        {
            vm.OpenSqliteFileDialogCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.B && e.KeyModifiers == KeyModifiers.Control)
        {
            vm.ToggleSidebarCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && vm.IsSettingsOpen)
        {
            vm.CloseSettings();
            e.Handled = true;
        }
    }

    private void OnTabTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && source.FindAncestorOfType<Button>() is not null)
            return;

        if ((sender as Control)?.DataContext is QueryTabViewModel tab && !tab.IsRenaming)
        {
            tab.BeginRename();
            e.Handled = true;
        }
    }

    private void OnCloseTabMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (sender as Control)?.DataContext is QueryTabViewModel tab)
        {
            vm.CloseTabCommand.Execute(tab);
        }
    }

    private void OnTabRenameBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty
            && e.NewValue is true
            && sender is TextBox box)
        {
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    private void OnTabRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if ((sender as Control)?.DataContext is not QueryTabViewModel tab)
            return;

        if (e.Key == Key.Enter)
        {
            tab.CommitRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            tab.CancelRename();
            e.Handled = true;
        }
    }

    private void OnTabRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is QueryTabViewModel tab && tab.IsRenaming)
            tab.CommitRename();
    }

    private void OnWindowFileDragEnter(object? sender, DragEventArgs e) =>
        HandleFileDragPreview(e);

    private void OnWindowFileDragOver(object? sender, DragEventArgs e) =>
        HandleFileDragPreview(e);

    private void OnWindowFileDragLeave(object? sender, DragEventArgs e)
    {
        if (!FileDropOverlay.IsVisible)
            return;

        var pos = e.GetPosition(this);
        if (pos.X <= 1 || pos.Y <= 1 || pos.X >= Bounds.Width - 1 || pos.Y >= Bounds.Height - 1)
            HideFileDropOverlay();
    }

    private async void OnWindowFileDrop(object? sender, DragEventArgs e)
    {
        if (!TryExtractCandidateFilePath(e.DataTransfer, out var candidatePath))
            return;

        var validation = GetOrEvaluateDragValidation(candidatePath);
        HideFileDropOverlay();
        e.Handled = true;

        if (DataContext is not MainWindowViewModel vm)
            return;

        if (validation.IsValid && !string.IsNullOrWhiteSpace(validation.NormalizedPath))
        {
            e.DragEffects = DragDropEffects.Copy;
            await vm.OpenSqliteFileAsync(validation.NormalizedPath);
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            vm.GlobalStatus = validation.ErrorMessage
                ?? "Unsupported file dropped. Drop a SQLite database (.sqlite, .sqlite3, .db, .db3).";
        }
    }

    private void HandleFileDragPreview(DragEventArgs e)
    {
        if (!TryExtractCandidateFilePath(e.DataTransfer, out var candidatePath))
            return;

        var validation = GetOrEvaluateDragValidation(candidatePath);
        if (validation.IsValid && !string.IsNullOrWhiteSpace(validation.NormalizedPath))
        {
            e.DragEffects = DragDropEffects.Copy;
            ShowFileDropOverlay(
                isValid: true,
                title: "Drop SQLite database to open",
                subtitle: Path.GetFileName(validation.NormalizedPath));
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            ShowFileDropOverlay(
                isValid: false,
                title: "Unsupported file",
                subtitle: validation.ErrorMessage ?? "Drop a SQLite database (.sqlite, .sqlite3, .db, .db3).");
        }

        e.Handled = true;
    }

    private bool TryExtractCandidateFilePath(IDataTransfer dataTransfer, out string? candidatePath)
    {
        candidatePath = null;
        if (!dataTransfer.Contains(DataFormat.File))
            return false;

        var items = dataTransfer.TryGetFiles();
        if (items is null)
            return true;

        List<string>? localPaths = null;
        foreach (var item in items)
        {
            var localPath = item.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath))
                continue;

            localPaths ??= [];
            localPaths.Add(localPath);
            if (localPaths.Count >= 16)
                break;
        }

        if (localPaths is null || localPaths.Count == 0)
            return true;

        if (localPaths.Count == 1)
        {
            candidatePath = localPaths[0];
            return true;
        }

        if (!string.IsNullOrEmpty(_cachedDragFilePath)
            && _cachedDragValidation?.IsValid == true
            && localPaths.Contains(_cachedDragFilePath, StringComparer.Ordinal))
        {
            candidatePath = _cachedDragFilePath;
            return true;
        }

        foreach (var path in localPaths)
        {
            if (SqliteFileHelper.ValidateFile(path).IsValid)
            {
                candidatePath = path;
                return true;
            }
        }

        candidatePath = localPaths[0];
        return true;
    }

    private SqliteFileValidationResult GetOrEvaluateDragValidation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new SqliteFileValidationResult(
                false,
                null,
                "Drop a local SQLite database file (.sqlite, .sqlite3, .db, .db3).");
        }

        if (string.Equals(_cachedDragFilePath, path, StringComparison.Ordinal)
            && _cachedDragValidation is { } cached)
        {
            return cached;
        }

        var result = SqliteFileHelper.ValidateFile(path);
        _cachedDragFilePath = path;
        _cachedDragValidation = result;
        return result;
    }

    private void ShowFileDropOverlay(bool isValid, string title, string subtitle)
    {
        FileDropTitleText.Text = title;
        FileDropSubtitleText.Text = subtitle;
        FileDropCard.BorderBrush = isValid
            ? (this.FindResource("AccentBrush") as IBrush ?? new SolidColorBrush(ThemeManager.CurrentPalette.Accent))
            : InvalidDropBorderBrush;
        FileDropOverlay.IsVisible = true;
    }

    private void HideFileDropOverlay()
    {
        FileDropOverlay.IsVisible = false;
        _cachedDragFilePath = null;
        _cachedDragValidation = null;
    }
}
