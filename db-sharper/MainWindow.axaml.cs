using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbSharper.Core.Models;
using DbSharper.ViewModels;
using DbSharper.Views;

namespace DbSharper;

public partial class MainWindow : Window
{
    private double _savedSidebarWidth = 280;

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
    }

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
                SyncResultGridStaging(vm.ActiveTab);
                if (vm.ActiveTab is not null)
                    Dispatcher.UIThread.Post(() => SqlEditor.FocusEditor(), DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainWindowViewModel.IsSidebarVisible))
            {
                UpdateSidebarColumns(vm.IsSidebarVisible);
            }
        };

        UpdateSidebarColumns(vm.IsSidebarVisible);
        SyncResultGridStaging(vm.ActiveTab);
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

    private async void OnConnectionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && ConnectionsList.SelectedItem is ConnectionItemViewModel item)
            await vm.ConnectAsync(item);
    }

    private async void OnConnectMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
            await vm.ConnectAsync(item);
    }

    private async void OnEditConnectionMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
            await vm.EditConnectionCommand.ExecuteAsync(item);
    }

    private async void OnDeleteConnectionMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
            await vm.DeleteConnectionCommand.ExecuteAsync(item);
    }

    private async void OnConnectionBackupMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
            await vm.OpenBackupDialogForAsync(item, item.IsConnected ? vm.ActiveDatabase : item.Profile.Database);
    }

    private async void OnConnectionRestoreMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
            await vm.OpenRestoreDialogForAsync(item, item.IsConnected ? vm.ActiveDatabase : item.Profile.Database);
    }

    private async void OnConnectionCopyMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (sender as Control)?.DataContext is ConnectionItemViewModel item)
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
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node
            && !string.IsNullOrWhiteSpace(node.SchemaName))
        {
            await vm.SwitchDatabaseAsync(node.SchemaName);
        }
    }

    private async void OnSchemaBackupDatabaseMenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node)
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
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node)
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
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node
            && !string.IsNullOrWhiteSpace(node.TableName))
        {
            await vm.OpenTableInActiveOrNewTabAsync(node.SchemaName, node.TableName);
        }
    }

    private void OnSelectTop100MenuClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm
            && (sender as Control)?.DataContext is SchemaTreeNodeViewModel node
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
