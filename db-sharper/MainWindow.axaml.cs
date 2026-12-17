using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbSharper.Controls;
using DbSharper.Core.Models;
using DbSharper.ViewModels;
using DbSharper.Views;

namespace DbSharper;

public partial class MainWindow : Window
{
    private double _savedSidebarWidth = 280;
    private QueryTabViewModel? _observedTab;

    public MainWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => WireViewModel();
        Opened += OnWindowOpened;
        KeyDown += OnWindowKeyDown;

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

        ConnectionsList.AddHandler(PointerPressedEvent, OnConnectionsListPointerPressed, RoutingStrategies.Tunnel);
        SchemaTreeView.AddHandler(PointerPressedEvent, OnSchemaTreePointerPressed, RoutingStrategies.Tunnel);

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

        vm.PromptPasswordAsync = async connName =>
        {
            var dlg = new PasswordPromptDialog { DataContext = new PasswordPromptDialogViewModel(connName) };
            return await dlg.ShowDialog<string?>(this);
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

        vm.CopyTextToClipboardAsync = async text =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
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
                AttachObservedTab(vm, vm.ActiveTab);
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
        AttachObservedTab(vm, vm.ActiveTab);
        SyncResultGridStaging(vm.ActiveTab);
        SyncJsonViewerHost(vm, vm.ActiveTab);
        SyncSettingsHost(vm);
    }

    private void AttachObservedTab(MainWindowViewModel vm, QueryTabViewModel? tab)
    {
        if (ReferenceEquals(_observedTab, tab))
            return;

        if (_observedTab is not null)
            _observedTab.PropertyChanged -= OnObservedTabPropertyChanged;

        _observedTab = tab;
        if (_observedTab is not null)
            _observedTab.PropertyChanged += OnObservedTabPropertyChanged;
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
            await vm.RestoreLastConnectionIfSafeAsync();
    }

    private void OnConnectionsListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ConnectionsList).Properties.IsRightButtonPressed)
            return;

        if (e.Source is Visual source)
        {
            var container = source.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (container?.DataContext is ConnectionItemViewModel item)
                ConnectionsList.SelectedItem = item;
        }
    }

    private void OnConnectionsContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (ConnectionsList.SelectedItem is not ConnectionItemViewModel)
            e.Cancel = true;
    }

    private void OnSchemaTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SchemaTreeView).Properties.IsRightButtonPressed)
            return;

        if (e.Source is Visual source)
        {
            var container = source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
            if (container?.DataContext is SchemaTreeNodeViewModel node)
                SchemaTreeView.SelectedItem = node;
        }
    }

    private void OnSchemaTreeContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (SchemaTreeView.SelectedItem is not SchemaTreeNodeViewModel node)
        {
            e.Cancel = true;
            return;
        }

        bool hasSchema = !string.IsNullOrWhiteSpace(node.SchemaName);
        bool hasTable = !string.IsNullOrWhiteSpace(node.TableName);
        SchemaConnectDatabaseMenuItem.IsEnabled = hasSchema;
        SchemaBrowseTableMenuItem.IsEnabled = hasTable;
        SchemaSelectTop100MenuItem.IsEnabled = hasTable;
    }

    private async void OnConnectionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.ConnectAsync(item);
    }

    private async void OnConnectMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.ConnectAsync(item);
    }

    private async void OnEditConnectionMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.EditConnectionCommand.ExecuteAsync(item);
    }

    private async void OnDeleteConnectionMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.DeleteConnectionCommand.ExecuteAsync(item);
    }

    private async void OnConnectionBackupMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.OpenBackupDialogForAsync(item, item.IsConnected ? vm.ActiveDatabase : item.Profile.Database);
    }

    private async void OnConnectionRestoreMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.OpenRestoreDialogForAsync(item, item.IsConnected ? vm.ActiveDatabase : item.Profile.Database);
    }

    private async void OnConnectionCopyMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.OpenCopyDatabaseDialogForAsync(item, item.IsConnected ? vm.ActiveDatabase : item.Profile.Database);
    }

    private async void OnSchemaTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node)
        {
            if (node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName))
            {
                await vm.SwitchDatabaseAsync(node.SchemaName);
            }
            else if (node.Kind is SchemaNodeKind.Table or SchemaNodeKind.View
                && !string.IsNullOrWhiteSpace(node.TableName))
            {
                await vm.OpenTableInActiveOrNewTabAsync(node.SchemaName, node.TableName);
            }
        }
    }

    private async void OnConnectDatabaseMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node
            && !string.IsNullOrWhiteSpace(node.SchemaName))
        {
            await vm.SwitchDatabaseAsync(node.SchemaName);
        }
    }

    private async void OnSchemaBackupDatabaseMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node)
        {
            var conn = vm.Connections.FirstOrDefault(c => c.IsConnected);
            var db = node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName)
                ? node.SchemaName
                : vm.ActiveDatabase;
            await vm.OpenBackupDialogForAsync(conn, db);
        }
    }

    private async void OnSchemaCopyDatabaseMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node)
        {
            var conn = vm.Connections.FirstOrDefault(c => c.IsConnected);
            var db = node.Kind == SchemaNodeKind.Database && !string.IsNullOrWhiteSpace(node.SchemaName)
                ? node.SchemaName
                : vm.ActiveDatabase;
            await vm.OpenCopyDatabaseDialogForAsync(conn, db);
        }
    }

    private async void OnBrowseTableMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node
            && !string.IsNullOrWhiteSpace(node.TableName))
        {
            await vm.OpenTableInActiveOrNewTabAsync(node.SchemaName, node.TableName);
        }
    }

    private void OnSelectTop100MenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && SchemaTreeView.SelectedItem is SchemaTreeNodeViewModel node
            && !string.IsNullOrWhiteSpace(node.TableName))
        {
            vm.InsertSelectTop100(node.SchemaName, node.TableName);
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
        var item = (sender as Control)?.DataContext as ConnectionItemViewModel;
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null && item is not null)
            await vm.ConnectAsync(item);
    }

    private async void OnQuickNewConnectionClick(object? sender, RoutedEventArgs e)
    {
        var vm = DataContext as MainWindowViewModel;
        ConnectionPickerButton.Flyout?.Hide();
        if (vm is not null)
            await vm.NewConnectionCommand.ExecuteAsync(null);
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
        if (vm is not null && option is not null)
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

    private async void OnToolbarBackupClick(object? sender, RoutedEventArgs e)
    {
        BackupCopyToolbarButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
            await vm.OpenBackupDialogCommand.ExecuteAsync(null);
    }

    private async void OnToolbarRestoreClick(object? sender, RoutedEventArgs e)
    {
        BackupCopyToolbarButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
            await vm.OpenRestoreDialogCommand.ExecuteAsync(null);
    }

    private async void OnToolbarCopyDatabaseClick(object? sender, RoutedEventArgs e)
    {
        BackupCopyToolbarButton.Flyout?.Hide();
        if (DataContext is MainWindowViewModel vm)
            await vm.OpenCopyDatabaseDialogCommand.ExecuteAsync(null);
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

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control)
        {
            vm.ToggleSettingsCommand.Execute(null);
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
}
