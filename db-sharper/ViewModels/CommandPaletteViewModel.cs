using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public static class CommandPaletteIcons
{
    private static readonly Geometry DisconnectGeom = Geometry.Parse(
        "M9,4 V8 M15,4 V8 M7,8 H17 V11 C17,13.76 14.76,16 12,16 C9.24,16 7,13.76 7,11 V8 Z M12,16 V20 M4,4 L20,20");
    private static readonly Geometry PlusGeom = Geometry.Parse(
        "M12,5 V19 M5,12 H19");
    private static readonly Geometry FolderPlusGeom = Geometry.Parse(
        "M3,7 A2,2 0 0 1 5,5 H9.5 L11.5,7 H19 A2,2 0 0 1 21,9 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 Z M12,10.5 V15.5 M9.5,13 H14.5");
    private static readonly Geometry FolderOpenGeom = Geometry.Parse(
        "M3,7 A2,2 0 0 1 5,5 H9.5 L11.5,7 H19 A2,2 0 0 1 21,9 V10 H5 L3,17 Z M3,17 L5.5,10 H21 L18.8,17.2 A2,2 0 0 1 16.9,18.6 H5 A2,2 0 0 1 3,17 Z");
    private static readonly Geometry DatabaseGeom = Geometry.Parse(
        "M12,4 C7.58,4 4,5.34 4,7 V17 C4,18.66 7.58,20 12,20 C16.42,20 20,18.66 20,17 V7 C20,5.34 16.42,4 12,4 Z M4,7 C4,8.66 7.58,10 12,10 C16.42,10 20,8.66 20,7 M4,12 C4,13.66 7.58,15 12,15 C16.42,15 20,13.66 20,12");
    private static readonly Geometry TableGeom = Geometry.Parse(
        "M4,6 A1.5,1.5 0 0 1 5.5,4.5 H18.5 A1.5,1.5 0 0 1 20,6 V18 A1.5,1.5 0 0 1 18.5,19.5 H5.5 A1.5,1.5 0 0 1 4,18 Z M4,9.5 H20 M4,14.5 H20 M10,9.5 V19.5");
    private static readonly Geometry ViewGeom = Geometry.Parse(
        "M2.5,12 C4.8,7.8 8.1,6 12,6 C15.9,6 19.2,7.8 21.5,12 C19.2,16.2 15.9,18 12,18 C8.1,18 4.8,16.2 2.5,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z");
    private static readonly Geometry ProcedureGeom = Geometry.Parse(
        "M12,15 A3,3 0 1 1 12,9 A3,3 0 1 1 12,15 Z M19.4,15 A1.6,1.6 0 0 0 19.7,16.8 L19.8,16.9 A2,2 0 1 1 17,19.7 L16.9,19.6 A1.6,1.6 0 0 0 15.1,19.3 A1.6,1.6 0 0 0 14,20.8 V21 A2,2 0 1 1 10,21 V20.9 A1.6,1.6 0 0 0 8.9,19.4 A1.6,1.6 0 0 0 7.1,19.7 L7,19.8 A2,2 0 1 1 4.2,17 L4.3,16.9 A1.6,1.6 0 0 0 4.6,15.1 A1.6,1.6 0 0 0 3.1,14 H3 A2,2 0 1 1 3,10 H3.1 A1.6,1.6 0 0 0 4.6,8.9 A1.6,1.6 0 0 0 4.3,7.1 L4.2,7 A2,2 0 1 1 7,4.2 L7.1,4.3 A1.6,1.6 0 0 0 8.9,4.6 H9 A1.6,1.6 0 0 0 10,3.1 V3 A2,2 0 1 1 14,3 V3.1 A1.6,1.6 0 0 0 15.1,4.6 A1.6,1.6 0 0 0 16.9,4.3 L17,4.2 A2,2 0 1 1 19.8,7 L19.7,7.1 A1.6,1.6 0 0 0 19.4,8.9 V9 A1.6,1.6 0 0 0 20.9,10 H21 A2,2 0 1 1 21,14 H20.9 A1.6,1.6 0 0 0 19.4,15 Z");
    private static readonly Geometry FunctionGeom = Geometry.Parse(
        "M9,19.5 C10.4,19.5 11.2,18.2 11.6,15.6 L12.7,8.4 C13.1,5.8 14,4.5 15.5,4.5 C16.3,4.5 17,4.8 17.4,5.3 M8,11 H15.5");
    private static readonly Geometry BoltGeom = Geometry.Parse(
        "M13,2 L4.5,13.5 H11.5 L10.5,22 L19.5,10.5 H12.5 Z");
    private static readonly Geometry SequenceGeom = Geometry.Parse(
        "M5,9 H19 M5,15 H19 M10,4 L8,20 M16,4 L14,20");
    private static readonly Geometry EventGeom = Geometry.Parse(
        "M12,21 A9,9 0 1 1 12,3 A9,9 0 1 1 12,21 Z M12,7 V12 L15.5,14");
    private static readonly Geometry ColumnGeom = Geometry.Parse(
        "M7,4 H17 V20 H7 Z M7,9 H17 M7,14 H17");
    private static readonly Geometry QueryTabGeom = Geometry.Parse(
        "M6,4 H14 L18.5,8.5 V19 A1.5,1.5 0 0 1 17,20.5 H6 A1.5,1.5 0 0 1 4.5,19 V5.5 A1.5,1.5 0 0 1 6,4 Z M14,4 V8.5 H18.5 M8,13 H15 M8,16.5 H12.5");
    private static readonly Geometry HistoryGeom = Geometry.Parse(
        "M3.5,12 A8.5,8.5 0 1 0 6,6 L3.5,8.5 M3.5,4 V8.5 H8 M12,7.5 V12 L15,14");
    private static readonly Geometry CommandGeom = Geometry.Parse(
        "M6,8 L10,12 L6,16 M12,16 H18");
    private static readonly Geometry RunGeom = Geometry.Parse(
        "M7,5 L19,12 L7,19 Z");
    private static readonly Geometry FormatGeom = Geometry.Parse(
        "M4,6 H20 M4,11 H15 M4,16 H18 M4,20 H11");
    private static readonly Geometry ExplainGeom = Geometry.Parse(
        "M4,18 L9,13 L13,16 L20,7 M15,7 H20 V12");
    private static readonly Geometry ThemeGeom = Geometry.Parse(
        "M12,3 A9,9 0 1 0 21,12 C21,10.5 19.8,9.5 18.5,9.5 H16.5 A2,2 0 0 1 14.5,7.5 C14.5,6.2 13.7,5 12.5,3.2 Z M8.5,11 A0.8,0.8 0 1 1 8.4,11 M11.5,8.5 A0.8,0.8 0 1 1 11.4,8.5 M8.5,15 A0.8,0.8 0 1 1 8.4,15");
    private static readonly Geometry RefreshGeom = Geometry.Parse(
        "M19.5,12 A7.5,7.5 0 1 1 17.3,6.7 M18,4 V8.2 H13.8");
    private static readonly Geometry SidebarGeom = Geometry.Parse(
        "M4,5 A1.5,1.5 0 0 1 5.5,3.5 H18.5 A1.5,1.5 0 0 1 20,5 V19 A1.5,1.5 0 0 1 18.5,20.5 H5.5 A1.5,1.5 0 0 1 4,19 Z M9.5,3.5 V20.5");
    private static readonly Geometry BackupGeom = Geometry.Parse(
        "M12,4 V15 M7.5,10.5 L12,15 L16.5,10.5 M5,19 H19");
    private static readonly Geometry RestoreGeom = Geometry.Parse(
        "M12,19 V8 M7.5,12.5 L12,8 L16.5,12.5 M5,5 H19");
    private static readonly Geometry CopyGeom = Geometry.Parse(
        "M9,9 H18.5 A1.5,1.5 0 0 1 20,10.5 V18.5 A1.5,1.5 0 0 1 18.5,20 H10.5 A1.5,1.5 0 0 1 9,18.5 Z M15,9 V5.5 A1.5,1.5 0 0 0 13.5,4 H5.5 A1.5,1.5 0 0 0 4,5.5 V13.5 A1.5,1.5 0 0 0 5.5,15 H9");
    private static readonly Geometry ExportGeom = Geometry.Parse(
        "M14,4 H19.5 V9.5 M10,14 L19.5,4.5 M19,14 V18.5 A1.5,1.5 0 0 1 17.5,20 H5.5 A1.5,1.5 0 0 1 4,18.5 V6.5 A1.5,1.5 0 0 1 5.5,5 H10");
    private static readonly Geometry LockGeom = Geometry.Parse(
        "M6.5,10.5 V7.5 A5.5,5.5 0 0 1 17.5,7.5 V10.5 M5,10.5 H19 V20 H5 Z");
    private static readonly Geometry EditGeom = Geometry.Parse(
        "M15.5,4.5 L19.5,8.5 L8.5,19.5 H4.5 V15.5 Z");
    private static readonly Geometry UpdateGeom = Geometry.Parse(
        "M12,19 V5 M7,10 L12,5 L17,10");

    public static Geometry GetGeometry(CommandPaletteIconKind kind) => kind switch
    {
        CommandPaletteIconKind.Disconnect => DisconnectGeom,
        CommandPaletteIconKind.Plus => PlusGeom,
        CommandPaletteIconKind.FolderPlus => FolderPlusGeom,
        CommandPaletteIconKind.FolderOpen => FolderOpenGeom,
        CommandPaletteIconKind.Database => DatabaseGeom,
        CommandPaletteIconKind.Table => TableGeom,
        CommandPaletteIconKind.View => ViewGeom,
        CommandPaletteIconKind.Procedure => ProcedureGeom,
        CommandPaletteIconKind.Function => FunctionGeom,
        CommandPaletteIconKind.Trigger => BoltGeom,
        CommandPaletteIconKind.Sequence => SequenceGeom,
        CommandPaletteIconKind.Event => EventGeom,
        CommandPaletteIconKind.Column => ColumnGeom,
        CommandPaletteIconKind.QueryTab => QueryTabGeom,
        CommandPaletteIconKind.History => HistoryGeom,
        CommandPaletteIconKind.Command => CommandGeom,
        CommandPaletteIconKind.Run => RunGeom,
        CommandPaletteIconKind.Format => FormatGeom,
        CommandPaletteIconKind.Explain => ExplainGeom,
        CommandPaletteIconKind.Settings => ProcedureGeom,
        CommandPaletteIconKind.Theme => ThemeGeom,
        CommandPaletteIconKind.Refresh => RefreshGeom,
        CommandPaletteIconKind.Sidebar => SidebarGeom,
        CommandPaletteIconKind.Backup => BackupGeom,
        CommandPaletteIconKind.Restore => RestoreGeom,
        CommandPaletteIconKind.Copy => CopyGeom,
        CommandPaletteIconKind.Export => ExportGeom,
        CommandPaletteIconKind.Lock => LockGeom,
        CommandPaletteIconKind.Edit => EditGeom,
        CommandPaletteIconKind.Bolt => BoltGeom,
        CommandPaletteIconKind.Update => UpdateGeom,
        _ => CommandGeom
    };
}

public partial class CommandPaletteScopeTabViewModel(CommandPaletteScope scope, string label) : ObservableObject
{
    public CommandPaletteScope Scope { get; } = scope;
    public string Label { get; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public partial class CommandPaletteRowViewModel : ObservableObject
{
    public bool IsSectionHeader { get; init; }
    public bool IsActionItem => !IsSectionHeader;
    public string SectionTitle { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
    public CommandPaletteIconKind IconKind { get; init; }
    public bool IsSqliteIcon => IconKind == CommandPaletteIconKind.Sqlite;
    public bool IsMariaDbIcon => IconKind == CommandPaletteIconKind.MariaDb;
    public bool IsMySqlIcon => IconKind == CommandPaletteIconKind.MySql;
    public bool IsPostgresIcon => IconKind == CommandPaletteIconKind.Postgres;
    public bool IsMonoIcon => !IsSqliteIcon && !IsMariaDbIcon && !IsMySqlIcon && !IsPostgresIcon;
    public Geometry? IconGeometry => IsMonoIcon ? CommandPaletteIcons.GetGeometry(IconKind) : null;
    public bool ShowStatusDot { get; init; }
    public bool IsStatusActive { get; init; }
    public bool IsStatusError { get; init; }
    public bool IsStatusIdle => ShowStatusDot && !IsStatusActive && !IsStatusError;
    public string RightBadgeText { get; init; } = string.Empty;
    public bool HasRightBadge => !string.IsNullOrWhiteSpace(RightBadgeText);
    public IReadOnlyList<string> ShortcutKeys { get; init; } = [];
    public bool HasShortcutKeys => ShortcutKeys.Count > 0;
    public string ActionVerb { get; init; } = "Run";
    public Func<Task>? ExecuteAsync { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public static CommandPaletteRowViewModel Header(string title) =>
        new() { IsSectionHeader = true, SectionTitle = title };
}

public partial class CommandPaletteViewModel : ObservableObject
{
    private const int AllEmptyMaxConnections = 5;
    private const int AllEmptyMaxQueries = 4;
    private const int AllEmptyMaxCommands = 6;
    private const int AllEmptyMaxObjects = 5;
    private const int AllEmptyMaxHistory = 4;
    private const int AllFilteredMaxPerSection = 8;
    private const int ObjectsMaxUnfiltered = 60;
    private const int ObjectsMaxFiltered = 80;
    private const int HistoryMaxItems = 50;

    private static readonly string PrimaryKeyLabel = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
    private static readonly IReadOnlyList<string> NewConnectionKeys = [PrimaryKeyLabel, "Shift", "N"];
    private static readonly IReadOnlyList<string> OpenSqliteKeys = [PrimaryKeyLabel, "O"];
    private static readonly IReadOnlyList<string> RunCurrentKeys = [PrimaryKeyLabel, "Enter"];
    private static readonly IReadOnlyList<string> RunAllKeys = [PrimaryKeyLabel, "Shift", "Enter"];
    private static readonly IReadOnlyList<string> ExplainKeys = [PrimaryKeyLabel, "E"];
    private static readonly IReadOnlyList<string> FormatKeys = [PrimaryKeyLabel, "Shift", "F"];
    private static readonly IReadOnlyList<string> SidebarKeys = [PrimaryKeyLabel, "B"];
    private static readonly IReadOnlyList<string> SettingsKeys = [PrimaryKeyLabel, ","];

    private readonly MainWindowViewModel _host;

    public ObservableCollection<CommandPaletteScopeTabViewModel> ScopeTabs { get; } =
    [
        new(CommandPaletteScope.All, "All"),
        new(CommandPaletteScope.Commands, "Commands"),
        new(CommandPaletteScope.Objects, "Objects"),
        new(CommandPaletteScope.Queries, "Queries"),
        new(CommandPaletteScope.History, "History"),
        new(CommandPaletteScope.Connections, "Connections")
    ];

    public BulkObservableCollection<CommandPaletteRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CommandPaletteScope ActiveScope { get; set; } = CommandPaletteScope.All;

    [ObservableProperty]
    public partial CommandPaletteRowViewModel? SelectedRow { get; set; }

    public string PlaceholderText => ActiveScope switch
    {
        CommandPaletteScope.All => "Search commands, objects, queries, history, connections...",
        CommandPaletteScope.Commands => "Type a command...",
        CommandPaletteScope.Objects => "Jump to a table, view, routine, or column...",
        CommandPaletteScope.Queries => "Switch to a query tab...",
        CommandPaletteScope.History => "Search query history...",
        CommandPaletteScope.Connections => "Switch to a connection...",
        _ => "Search..."
    };

    public string SelectedActionVerb =>
        SelectedRow?.ActionVerb ?? (ActiveScope == CommandPaletteScope.Connections ? "Switch" : "Run");

    public bool HasResults => Rows.Any(r => r.IsActionItem);

    public string EmptyStateMessage
    {
        get
        {
            if (ActiveScope == CommandPaletteScope.Objects && !_host.HasActiveConnection)
                return "Connect to a database to browse schema objects.";
            if (ActiveScope == CommandPaletteScope.History && string.IsNullOrWhiteSpace(SearchQuery))
                return "No query history yet.";
            if (ActiveScope == CommandPaletteScope.Connections && _host.Connections.Count == 0 && !string.IsNullOrWhiteSpace(SearchQuery))
                return "No matching connections.";
            return "No matching results.";
        }
    }

    public CommandPaletteViewModel(MainWindowViewModel host)
    {
        _host = host;
        SyncScopeTabSelection();
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (IsOpen)
            RebuildRows();
    }

    partial void OnActiveScopeChanged(CommandPaletteScope value)
    {
        SyncScopeTabSelection();
        OnPropertyChanged(nameof(PlaceholderText));
        OnPropertyChanged(nameof(SelectedActionVerb));
        OnPropertyChanged(nameof(EmptyStateMessage));
        if (IsOpen)
            RebuildRows();
    }

    partial void OnSelectedRowChanged(CommandPaletteRowViewModel? oldValue, CommandPaletteRowViewModel? newValue)
    {
        oldValue?.IsSelected = false;
        newValue?.IsSelected = true;
        OnPropertyChanged(nameof(SelectedActionVerb));
    }

    public void Open(CommandPaletteScope scope = CommandPaletteScope.All)
    {
        SearchQuery = string.Empty;
        ActiveScope = scope;
        SyncScopeTabSelection();
        RebuildRows();
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    [RelayCommand]
    public void SelectScope(CommandPaletteScope scope)
    {
        if (ActiveScope == scope)
            return;

        ActiveScope = scope;
    }

    public void MoveScope(int delta)
    {
        int count = ScopeTabs.Count;
        if (count == 0)
            return;

        int currentIdx = 0;
        for (int i = 0; i < count; i++)
        {
            if (ScopeTabs[i].Scope == ActiveScope)
            {
                currentIdx = i;
                break;
            }
        }

        int nextIdx = ((currentIdx + delta) % count + count) % count;
        ActiveScope = ScopeTabs[nextIdx].Scope;
    }

    public void MoveSelection(int delta)
    {
        var items = GetActionItems();
        if (items.Count == 0)
            return;

        int currentIdx = SelectedRow is null ? -1 : items.IndexOf(SelectedRow);
        int nextIdx = currentIdx < 0
            ? (delta >= 0 ? 0 : items.Count - 1)
            : ((currentIdx + delta) % items.Count + items.Count) % items.Count;

        SelectedRow = items[nextIdx];
    }

    public void MoveSelectionByPage(int pageSteps)
    {
        var items = GetActionItems();
        if (items.Count == 0)
            return;

        int currentIdx = SelectedRow is null ? 0 : items.IndexOf(SelectedRow);
        if (currentIdx < 0)
            currentIdx = 0;

        int nextIdx = Math.Clamp(currentIdx + pageSteps, 0, items.Count - 1);
        SelectedRow = items[nextIdx];
    }

    public void SelectItem(CommandPaletteRowViewModel? item)
    {
        if (item is { IsActionItem: true })
            SelectedRow = item;
    }

    public Task ExecuteSelectedAsync() => ExecuteItemAsync(SelectedRow);

    public async Task ExecuteItemAsync(CommandPaletteRowViewModel? item)
    {
        if (item?.ExecuteAsync is null)
            return;

        Close();
        await item.ExecuteAsync();
    }

    private List<CommandPaletteRowViewModel> GetActionItems()
    {
        var list = new List<CommandPaletteRowViewModel>(Rows.Count);
        for (int i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].IsActionItem)
                list.Add(Rows[i]);
        }
        return list;
    }

    private void SyncScopeTabSelection()
    {
        for (int i = 0; i < ScopeTabs.Count; i++)
            ScopeTabs[i].IsSelected = ScopeTabs[i].Scope == ActiveScope;
    }

    private void RebuildRows()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        var nextRows = ActiveScope switch
        {
            CommandPaletteScope.Connections => BuildConnectionsRows(query),
            CommandPaletteScope.Commands => BuildCommandsRows(query),
            CommandPaletteScope.Objects => BuildObjectsRows(query),
            CommandPaletteScope.Queries => BuildQueriesRows(query),
            CommandPaletteScope.History => BuildHistoryRows(query),
            _ => BuildAllRows(query)
        };

        SelectedRow = null;
        Rows.ReplaceAll(nextRows);

        var firstAction = nextRows.FirstOrDefault(r => r.IsActionItem);
        if (firstAction is not null)
            SelectedRow = firstAction;

        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(EmptyStateMessage));
        OnPropertyChanged(nameof(SelectedActionVerb));
    }

    private readonly record struct ScoredRow(CommandPaletteRowViewModel Row, int Score);
    private readonly record struct ScoredSection(string Title, List<ScoredRow> Items, int TopScore, int Order);

    private List<CommandPaletteRowViewModel> BuildAllRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();
        bool hasFilter = !string.IsNullOrEmpty(query);

        if (!hasFilter)
        {
            var disconnect = CreateDisconnectRow();
            if (disconnect is not null)
                result.Add(disconnect);

            AppendSectionIfAny(result, "Connections", BuildConnectionCandidates(string.Empty, AllEmptyMaxConnections));
            AppendSectionIfAny(result, "Queries", BuildQueryTabCandidates(string.Empty, AllEmptyMaxQueries));
            AppendSectionIfAny(result, "Commands", BuildQuickCommandCandidates(AllEmptyMaxCommands));
            AppendSectionIfAny(result, "Objects", BuildAllObjectsCandidates(string.Empty, AllEmptyMaxObjects));
            AppendSectionIfAny(result, "History", BuildHistoryCandidates(string.Empty, AllEmptyMaxHistory));
            return result;
        }

        var sections = new List<ScoredSection>(6);

        var connMatches = BuildConnectionCandidates(query, AllFilteredMaxPerSection);
        if (connMatches.Count > 0)
            sections.Add(new ScoredSection("Connections", connMatches, connMatches[0].Score, 0));

        var manageMatches = BuildConnectionManageCandidates(query, isConnectionsScope: false);
        if (manageMatches.Count > 0)
            sections.Add(new ScoredSection("Manage", manageMatches, manageMatches[0].Score, 1));

        var queryMatches = BuildQueryTabCandidates(query, AllFilteredMaxPerSection);
        if (queryMatches.Count > 0)
            sections.Add(new ScoredSection("Queries", queryMatches, queryMatches[0].Score, 2));

        var cmdMatches = BuildAllCommandCandidates(query, AllFilteredMaxPerSection);
        if (cmdMatches.Count > 0)
            sections.Add(new ScoredSection("Commands", cmdMatches, cmdMatches[0].Score, 3));

        var objMatches = BuildAllObjectsCandidates(query, AllFilteredMaxPerSection);
        if (objMatches.Count > 0)
            sections.Add(new ScoredSection("Objects", objMatches, objMatches[0].Score, 4));

        var historyMatches = BuildHistoryCandidates(query, AllFilteredMaxPerSection);
        if (historyMatches.Count > 0)
            sections.Add(new ScoredSection("History", historyMatches, historyMatches[0].Score, 5));

        sections.Sort((a, b) =>
        {
            int cmp = b.TopScore.CompareTo(a.TopScore);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        for (int i = 0; i < sections.Count; i++)
            AppendSectionIfAny(result, sections[i].Title, sections[i].Items);

        return result;
    }

    private List<CommandPaletteRowViewModel> BuildConnectionsRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();
        bool hasFilter = !string.IsNullOrEmpty(query);

        var disconnect = CreateDisconnectRow();
        if (disconnect is not null)
        {
            int score = CommandPaletteSearch.Score(query, disconnect.Title, _host.ActiveProfile?.Name, "disconnect close offline");
            if (!hasFilter || score > 0)
                result.Add(disconnect);
        }

        AppendSectionIfAny(result, "Connections", BuildConnectionCandidates(query, maxItems: int.MaxValue));
        AppendSectionIfAny(result, "Manage", BuildConnectionManageCandidates(query, isConnectionsScope: true));
        return result;
    }

    private List<CommandPaletteRowViewModel> BuildCommandsRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();

        AppendSectionIfAny(result, "Query", BuildQueryCommands(query));
        AppendSectionIfAny(result, "Database", BuildDatabaseCommands(query));
        AppendSectionIfAny(result, "Connections", BuildConnectionCommands(query));
        AppendSectionIfAny(result, "View", BuildViewCommands(query));
        AppendSectionIfAny(result, "Themes", BuildThemeCommands(query));

        return result;
    }

    private List<CommandPaletteRowViewModel> BuildObjectsRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();
        if (!_host.HasActiveConnection)
            return result;

        if (_host.SupportsDatabaseSwitching && !_host.HasActiveDatabase && _host.AvailableDatabases.Count > 0)
        {
            var dbs = BuildDatabaseSwitchCandidates(query, ObjectsMaxFiltered);
            AppendSectionIfAny(result, "Databases", dbs);
            return result;
        }

        var index = _host.SchemaSearchIndex;
        if (index is null)
            return result;

        var search = index.Search(query);
        int maxTotal = string.IsNullOrEmpty(query) ? ObjectsMaxUnfiltered : ObjectsMaxFiltered;
        int remaining = maxTotal;

        var tables = new List<CommandPaletteRowViewModel>();
        var views = new List<CommandPaletteRowViewModel>();
        var procedures = new List<CommandPaletteRowViewModel>();
        var functions = new List<CommandPaletteRowViewModel>();
        var triggers = new List<CommandPaletteRowViewModel>();
        var sequences = new List<CommandPaletteRowViewModel>();
        var events = new List<CommandPaletteRowViewModel>();

        for (int g = 0; g < search.Groups.Count && remaining > 0; g++)
        {
            var group = search.Groups[g];
            for (int m = 0; m < group.Matches.Count && remaining > 0; m++)
            {
                var match = group.Matches[m];
                var tbl = match.Table;
                var row = CreateTableObjectRow(tbl, match.MatchingColumns);
                if (tbl.IsView)
                    views.Add(row);
                else
                    tables.Add(row);
                remaining--;
            }

            AppendIndexedObjectRows(procedures, group.ProcedureMatches, CommandPaletteIconKind.Procedure, SchemaObjectKind.Procedure, ref remaining);
            AppendIndexedObjectRows(functions, group.FunctionMatches, CommandPaletteIconKind.Function, SchemaObjectKind.Function, ref remaining);
            AppendIndexedObjectRows(triggers, group.TriggerMatches, CommandPaletteIconKind.Trigger, SchemaObjectKind.Trigger, ref remaining);
            AppendIndexedObjectRows(sequences, group.SequenceMatches, CommandPaletteIconKind.Sequence, SchemaObjectKind.Sequence, ref remaining);
            AppendIndexedObjectRows(events, group.EventMatches, CommandPaletteIconKind.Event, SchemaObjectKind.Event, ref remaining);
        }

        AppendRawSectionIfAny(result, "Tables", tables);
        AppendRawSectionIfAny(result, "Views", views);
        AppendRawSectionIfAny(result, "Procedures", procedures);
        AppendRawSectionIfAny(result, "Functions", functions);
        AppendRawSectionIfAny(result, "Triggers", triggers);
        AppendRawSectionIfAny(result, "Sequences", sequences);
        AppendRawSectionIfAny(result, "Events", events);

        return result;
    }

    private List<CommandPaletteRowViewModel> BuildQueriesRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();
        AppendSectionIfAny(result, "Open Tabs", BuildQueryTabCandidates(query, maxItems: int.MaxValue));

        var manage = new List<ScoredRow>(2);
        AddScored(manage, query, new CommandPaletteRowViewModel
        {
            Title = "New query tab",
            IconKind = CommandPaletteIconKind.Plus,
            ActionVerb = "Create",
            ExecuteAsync = () =>
            {
                _host.AddNewTabCommand.Execute(null);
                return Task.CompletedTask;
            }
        }, "new tab sql script editor");

        AddScored(manage, query, new CommandPaletteRowViewModel
        {
            Title = "Open scripts folder",
            IconKind = CommandPaletteIconKind.FolderOpen,
            ActionVerb = "Open",
            ExecuteAsync = () =>
            {
                _host.OpenCurrentScopeScriptsFolderCommand.Execute(null);
                return Task.CompletedTask;
            }
        }, "scripts folder explorer directory sql");

        SortAndTrim(manage, int.MaxValue);
        AppendSectionIfAny(result, "Manage", manage);
        return result;
    }

    private List<CommandPaletteRowViewModel> BuildHistoryRows(string query)
    {
        var result = new List<CommandPaletteRowViewModel>();
        AppendSectionIfAny(result, "History", BuildHistoryCandidates(query, HistoryMaxItems));
        return result;
    }

    private CommandPaletteRowViewModel? CreateDisconnectRow()
    {
        if (!_host.HasActiveConnection || _host.ActiveProfile is null)
            return null;

        return new CommandPaletteRowViewModel
        {
            Title = $"Disconnect from {_host.ActiveProfile.Name}",
            IconKind = CommandPaletteIconKind.Disconnect,
            ActionVerb = "Disconnect",
            ExecuteAsync = () => _host.DisconnectAsync()
        };
    }

    private List<ScoredRow> BuildConnectionCandidates(string query, int maxItems)
    {
        bool hasFilter = !string.IsNullOrEmpty(query);
        var items = new List<ScoredRow>(_host.Connections.Count);

        for (int i = 0; i < _host.Connections.Count; i++)
        {
            var conn = _host.Connections[i];
            var subtitle = FormatConnectionSubtitle(conn);
            var keywords = $"{conn.EngineBadge} {conn.GroupName ?? string.Empty} {conn.EnvironmentLabel}";
            int score = CommandPaletteSearch.Score(query, conn.Name, subtitle, keywords);
            if (score == 0)
                continue;

            var capturedConn = conn;
            items.Add(new ScoredRow(new CommandPaletteRowViewModel
            {
                Title = conn.Name,
                Subtitle = subtitle,
                IconKind = GetEngineIcon(conn.Profile.Engine),
                ShowStatusDot = true,
                IsStatusActive = conn.IsConnected,
                RightBadgeText = conn.IsConnected ? "current" : string.Empty,
                ActionVerb = "Switch",
                ExecuteAsync = async () =>
                {
                    if (!capturedConn.IsConnected)
                        await _host.ConnectAsync(capturedConn);
                }
            }, score));
        }

        if (hasFilter)
            SortAndTrim(items, maxItems);
        else if (items.Count > maxItems)
            items.RemoveRange(maxItems, items.Count - maxItems);

        return items;
    }

    private List<ScoredRow> BuildConnectionManageCandidates(string query, bool isConnectionsScope)
    {
        var items = new List<ScoredRow>(3);

        if (!isConnectionsScope)
        {
            var disconnect = CreateDisconnectRow();
            if (disconnect is not null)
                AddScored(items, query, disconnect, $"{_host.ActiveProfile?.Name} disconnect close offline");
        }

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "New connection...",
            IconKind = CommandPaletteIconKind.Plus,
            ShortcutKeys = NewConnectionKeys,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.NewConnectionCommand.ExecuteAsync(null)
        }, "add create database server profile connect");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "New group...",
            IconKind = CommandPaletteIconKind.FolderPlus,
            ActionVerb = "Create",
            ExecuteAsync = async () => await _host.NewConnectionGroupAsync()
        }, "folder organize group connections project");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Open SQLite file...",
            IconKind = CommandPaletteIconKind.FolderOpen,
            ShortcutKeys = OpenSqliteKeys,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.OpenSqliteFileDialogCommand.ExecuteAsync(null)
        }, "sqlite db file browse local open");

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, int.MaxValue);

        return items;
    }

    private List<ScoredRow> BuildQueryTabCandidates(string query, int maxItems)
    {
        bool hasFilter = !string.IsNullOrEmpty(query);
        var items = new List<ScoredRow>(_host.Tabs.Count);

        for (int i = 0; i < _host.Tabs.Count; i++)
        {
            var tab = _host.Tabs[i];
            var preview = CommandPaletteSearch.FormatCompactSqlPreview(tab.SqlText, 72);
            var subtitle = !string.IsNullOrEmpty(preview)
                ? preview
                : (tab.FullFilePath ?? string.Empty);

            int score = CommandPaletteSearch.Score(query, tab.Title, subtitle, tab.BrowseTable ?? string.Empty);
            if (score == 0)
                continue;

            bool isActive = ReferenceEquals(tab, _host.ActiveTab);
            var capturedTab = tab;
            items.Add(new ScoredRow(new CommandPaletteRowViewModel
            {
                Title = tab.Title,
                Subtitle = subtitle,
                IconKind = CommandPaletteIconKind.QueryTab,
                RightBadgeText = isActive ? "active" : string.Empty,
                ActionVerb = "Switch",
                ExecuteAsync = () =>
                {
                    _host.ActiveTab = capturedTab;
                    return Task.CompletedTask;
                }
            }, score));
        }

        if (hasFilter)
            SortAndTrim(items, maxItems);
        else if (items.Count > maxItems)
            items.RemoveRange(maxItems, items.Count - maxItems);

        return items;
    }

    private List<ScoredRow> BuildHistoryCandidates(string query, int maxItems)
    {
        var history = _host.GetAllHistorySnapshot();
        var items = new List<ScoredRow>(Math.Min(history.Count, maxItems));
        bool hasFilter = !string.IsNullOrEmpty(query);

        for (int i = 0; i < history.Count; i++)
        {
            var entry = history[i];
            var preview = CommandPaletteSearch.FormatCompactSqlPreview(entry.Sql, 84);
            if (string.IsNullOrEmpty(preview))
                continue;

            var subtitle = $"{entry.ConnectionName} · {entry.DurationMs:0.#} ms";
            int score = CommandPaletteSearch.Score(query, preview, subtitle, entry.Sql);
            if (score == 0)
                continue;

            var capturedEntry = entry;
            items.Add(new ScoredRow(new CommandPaletteRowViewModel
            {
                Title = preview,
                Subtitle = subtitle,
                IconKind = CommandPaletteIconKind.History,
                ShowStatusDot = true,
                IsStatusActive = entry.Succeeded,
                IsStatusError = !entry.Succeeded,
                ActionVerb = "Open",
                ExecuteAsync = () =>
                {
                    _host.LoadHistoryEntry(capturedEntry);
                    return Task.CompletedTask;
                }
            }, score));

            if (!hasFilter && items.Count >= maxItems)
                break;
        }

        if (hasFilter)
            SortAndTrim(items, maxItems);

        return items;
    }

    private List<ScoredRow> BuildAllObjectsCandidates(string query, int maxItems)
    {
        var items = new List<ScoredRow>();
        if (!_host.HasActiveConnection)
            return items;

        if (_host.SupportsDatabaseSwitching && !_host.HasActiveDatabase && _host.AvailableDatabases.Count > 0)
            return BuildDatabaseSwitchCandidates(query, maxItems);

        var index = _host.SchemaSearchIndex;
        if (index is null)
            return items;

        var search = index.Search(query);
        for (int g = 0; g < search.Groups.Count; g++)
        {
            var group = search.Groups[g];
            for (int m = 0; m < group.Matches.Count; m++)
            {
                var match = group.Matches[m];
                items.Add(new ScoredRow(CreateTableObjectRow(match.Table, match.MatchingColumns), match.Score));
            }

            AddScoredObjectMatches(items, group.ProcedureMatches, CommandPaletteIconKind.Procedure, SchemaObjectKind.Procedure);
            AddScoredObjectMatches(items, group.FunctionMatches, CommandPaletteIconKind.Function, SchemaObjectKind.Function);
            AddScoredObjectMatches(items, group.TriggerMatches, CommandPaletteIconKind.Trigger, SchemaObjectKind.Trigger);
            AddScoredObjectMatches(items, group.SequenceMatches, CommandPaletteIconKind.Sequence, SchemaObjectKind.Sequence);
            AddScoredObjectMatches(items, group.EventMatches, CommandPaletteIconKind.Event, SchemaObjectKind.Event);
        }

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, maxItems);
        else if (items.Count > maxItems)
            items.RemoveRange(maxItems, items.Count - maxItems);

        return items;
    }

    private List<ScoredRow> BuildDatabaseSwitchCandidates(string query, int maxItems)
    {
        var items = new List<ScoredRow>(_host.AvailableDatabases.Count);
        for (int i = 0; i < _host.AvailableDatabases.Count; i++)
        {
            var db = _host.AvailableDatabases[i];
            int score = CommandPaletteSearch.Score(query, db, "Switch database", "database schema");
            if (score == 0)
                continue;

            bool isCurrent = !string.IsNullOrWhiteSpace(_host.ActiveDatabase)
                && db.Equals(_host.ActiveDatabase, StringComparison.OrdinalIgnoreCase);
            var capturedDb = db;
            items.Add(new ScoredRow(new CommandPaletteRowViewModel
            {
                Title = db,
                Subtitle = "Database",
                IconKind = CommandPaletteIconKind.Database,
                RightBadgeText = isCurrent ? "current" : string.Empty,
                ActionVerb = "Switch",
                ExecuteAsync = async () =>
                {
                    if (!isCurrent)
                        await _host.SwitchDatabaseAsync(capturedDb);
                }
            }, score));
        }

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, maxItems);
        else if (items.Count > maxItems)
            items.RemoveRange(maxItems, items.Count - maxItems);

        return items;
    }

    private List<ScoredRow> BuildQuickCommandCandidates(int maxItems)
    {
        var items = new List<ScoredRow>(maxItems);
        if (_host.ActiveTab is { } tab)
        {
            items.Add(new ScoredRow(CreateRunCurrentRow(tab), 1));
            items.Add(new ScoredRow(CreateFormatSqlRow(tab), 1));
            items.Add(new ScoredRow(CreateNewTabRow(), 1));
        }
        items.Add(new ScoredRow(CreateNewConnectionRow(), 1));
        items.Add(new ScoredRow(CreateToggleSidebarRow(), 1));
        items.Add(new ScoredRow(CreateOpenSettingsRow(), 1));

        if (items.Count > maxItems)
            items.RemoveRange(maxItems, items.Count - maxItems);

        return items;
    }

    private List<ScoredRow> BuildAllCommandCandidates(string query, int maxItems)
    {
        var items = new List<ScoredRow>();
        items.AddRange(BuildQueryCommands(query));
        items.AddRange(BuildDatabaseCommands(query));
        items.AddRange(BuildConnectionCommands(query));
        items.AddRange(BuildViewCommands(query));
        items.AddRange(BuildThemeCommands(query));
        SortAndTrim(items, maxItems);
        return items;
    }

    private List<ScoredRow> BuildQueryCommands(string query)
    {
        var items = new List<ScoredRow>();
        if (_host.ActiveTab is { } tab)
        {
            AddScored(items, query, CreateRunCurrentRow(tab), "execute query statement sql run f5");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Run all statements",
                IconKind = CommandPaletteIconKind.Run,
                ShortcutKeys = RunAllKeys,
                ActionVerb = "Run",
                ExecuteAsync = () => tab.ExecuteAllCommand.ExecuteAsync(null)
            }, "execute script all queries sql");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Explain query plan",
                IconKind = CommandPaletteIconKind.Explain,
                ShortcutKeys = ExplainKeys,
                ActionVerb = "Run",
                ExecuteAsync = () => tab.ExplainCommand.ExecuteAsync(null)
            }, "execution plan query optimize");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Explain & analyze query",
                IconKind = CommandPaletteIconKind.Explain,
                ActionVerb = "Run",
                ExecuteAsync = () => tab.ExplainAnalyzeCommand.ExecuteAsync(null)
            }, "analyze execution plan benchmark");
            AddScored(items, query, CreateFormatSqlRow(tab), "prettify beautify indent sql format");
            AddScored(items, query, CreateNewTabRow(), "add create script editor query tab");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Close current tab",
                IconKind = CommandPaletteIconKind.QueryTab,
                ActionVerb = "Close",
                ExecuteAsync = () =>
                {
                    _host.CloseTabCommand.Execute(tab);
                    return Task.CompletedTask;
                }
            }, "close remove tab");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "View results as Table",
                IconKind = CommandPaletteIconKind.Table,
                RightBadgeText = tab.IsTableResultView ? "active" : string.Empty,
                ActionVerb = "Switch",
                ExecuteAsync = () =>
                {
                    tab.ShowTableResultViewCommand.Execute(null);
                    return Task.CompletedTask;
                }
            }, "grid rows table view");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "View results as JSON",
                IconKind = CommandPaletteIconKind.Command,
                RightBadgeText = tab.IsJsonResultView ? "active" : string.Empty,
                ActionVerb = "Switch",
                ExecuteAsync = () =>
                {
                    tab.ShowJsonResultViewCommand.Execute(null);
                    return Task.CompletedTask;
                }
            }, "json view document formatted");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Export results to CSV",
                IconKind = CommandPaletteIconKind.Export,
                ActionVerb = "Export",
                ExecuteAsync = () => tab.ExportCsvCommand.ExecuteAsync(null)
            }, "save download csv export");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Export results to JSON",
                IconKind = CommandPaletteIconKind.Export,
                ActionVerb = "Export",
                ExecuteAsync = () => tab.ExportJsonCommand.ExecuteAsync(null)
            }, "save download json export");
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = "Export results to SQL",
                IconKind = CommandPaletteIconKind.Export,
                ActionVerb = "Export",
                ExecuteAsync = () => tab.ExportSqlCommand.ExecuteAsync(null)
            }, "save download sql insert export");
        }
        else
        {
            AddScored(items, query, CreateNewTabRow(), "add create script editor query tab");
        }

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, int.MaxValue);

        return items;
    }

    private List<ScoredRow> BuildDatabaseCommands(string query)
    {
        var items = new List<ScoredRow>();
        if (!_host.HasActiveConnection)
            return items;

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Refresh databases & schema",
            IconKind = CommandPaletteIconKind.Refresh,
            ActionVerb = "Run",
            ExecuteAsync = () => _host.RefreshConnectionContextAsync()
        }, "reload sync tables columns schema");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Access mode: Read-only",
            Subtitle = "Blocks writes, edits, and DDL",
            IconKind = CommandPaletteIconKind.Lock,
            RightBadgeText = _host.IsModeReadOnly ? "current" : string.Empty,
            ActionVerb = "Switch",
            ExecuteAsync = () => _host.SetActiveAccessModeAsync(AccessMode.ReadOnly)
        }, "safe lock readonly read-only mode");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Access mode: Read-write",
            Subtitle = "Allows edits; confirms destructive SQL",
            IconKind = CommandPaletteIconKind.Edit,
            RightBadgeText = _host.IsModeReadWrite ? "current" : string.Empty,
            ActionVerb = "Switch",
            ExecuteAsync = () => _host.SetActiveAccessModeAsync(AccessMode.ReadWriteSafe)
        }, "safe write edit read-write mode");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Access mode: Full access",
            Subtitle = "Runs all statements without prompts",
            IconKind = CommandPaletteIconKind.Bolt,
            RightBadgeText = _host.IsModeFull ? "current" : string.Empty,
            ActionVerb = "Switch",
            ExecuteAsync = () => _host.SetActiveAccessModeAsync(AccessMode.Full)
        }, "danger unrestricted full access mode");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Backup database...",
            IconKind = CommandPaletteIconKind.Backup,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.OpenBackupDialogForAsync(null, _host.ActiveDatabase)
        }, "dump export backup sql");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Restore backup...",
            IconKind = CommandPaletteIconKind.Restore,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.OpenRestoreDialogForAsync(null, _host.ActiveDatabase)
        }, "import load restore backup sql");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Copy database...",
            IconKind = CommandPaletteIconKind.Copy,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.OpenCopyDatabaseDialogForAsync(null, _host.ActiveDatabase)
        }, "clone duplicate transfer copy database");

        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Open scripts folder",
            IconKind = CommandPaletteIconKind.FolderOpen,
            ActionVerb = "Open",
            ExecuteAsync = () =>
            {
                _host.OpenCurrentScopeScriptsFolderCommand.Execute(null);
                return Task.CompletedTask;
            }
        }, "explorer directory sql scripts");

        if (_host.SupportsDatabaseSwitching)
        {
            for (int i = 0; i < _host.AvailableDatabases.Count; i++)
            {
                var db = _host.AvailableDatabases[i];
                bool isCurrent = !string.IsNullOrWhiteSpace(_host.ActiveDatabase)
                    && db.Equals(_host.ActiveDatabase, StringComparison.OrdinalIgnoreCase);
                var capturedDb = db;
                AddScored(items, query, new CommandPaletteRowViewModel
                {
                    Title = $"Switch database: {db}",
                    IconKind = CommandPaletteIconKind.Database,
                    RightBadgeText = isCurrent ? "current" : string.Empty,
                    ActionVerb = "Switch",
                    ExecuteAsync = async () =>
                    {
                        if (!isCurrent)
                            await _host.SwitchDatabaseAsync(capturedDb);
                    }
                }, $"database switch use {db}");
            }
        }

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, int.MaxValue);

        return items;
    }

    private List<ScoredRow> BuildConnectionCommands(string query) =>
        BuildConnectionManageCandidates(query, isConnectionsScope: false);

    private List<ScoredRow> BuildViewCommands(string query)
    {
        var items = new List<ScoredRow>(4);
        AddScored(items, query, CreateToggleSidebarRow(), "sidebar panel explorer left hide show");
        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = _host.ShowHistoryDrawer ? "Hide query history drawer" : "Show query history drawer",
            IconKind = CommandPaletteIconKind.History,
            ActionVerb = "Toggle",
            ExecuteAsync = () =>
            {
                _host.ToggleHistoryDrawerCommand.Execute(null);
                return Task.CompletedTask;
            }
        }, "history drawer right panel toggle");
        AddScored(items, query, CreateOpenSettingsRow(), "preferences config theme fonts settings");
        AddScored(items, query, new CommandPaletteRowViewModel
        {
            Title = "Check for updates",
            IconKind = CommandPaletteIconKind.Update,
            ActionVerb = "Run",
            ExecuteAsync = () => _host.CheckForUpdatesManuallyAsync()
        }, "version release github update");

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, int.MaxValue);

        return items;
    }

    private List<ScoredRow> BuildThemeCommands(string query)
    {
        var items = new List<ScoredRow>(_host.ThemeNames.Count);
        for (int i = 0; i < _host.ThemeNames.Count; i++)
        {
            var themeName = _host.ThemeNames[i];
            bool isCurrent = string.Equals(_host.SelectedThemeName, themeName, StringComparison.OrdinalIgnoreCase);
            var capturedTheme = themeName;
            AddScored(items, query, new CommandPaletteRowViewModel
            {
                Title = $"Theme: {themeName}",
                IconKind = CommandPaletteIconKind.Theme,
                RightBadgeText = isCurrent ? "current" : string.Empty,
                ActionVerb = "Apply",
                ExecuteAsync = () =>
                {
                    _host.SelectedThemeName = capturedTheme;
                    return Task.CompletedTask;
                }
            }, $"color appearance palette {themeName}");
        }

        if (!string.IsNullOrEmpty(query))
            SortAndTrim(items, int.MaxValue);

        return items;
    }

    private CommandPaletteRowViewModel CreateRunCurrentRow(QueryTabViewModel tab) => new()
    {
        Title = "Run current query",
        IconKind = CommandPaletteIconKind.Run,
        ShortcutKeys = RunCurrentKeys,
        ActionVerb = "Run",
        ExecuteAsync = () => tab.ExecuteCurrentCommand.ExecuteAsync(null)
    };

    private CommandPaletteRowViewModel CreateFormatSqlRow(QueryTabViewModel tab) => new()
    {
        Title = "Format SQL",
        IconKind = CommandPaletteIconKind.Format,
        ShortcutKeys = FormatKeys,
        ActionVerb = "Run",
        ExecuteAsync = () =>
        {
            tab.FormatSqlCommand.Execute(null);
            return Task.CompletedTask;
        }
    };

    private CommandPaletteRowViewModel CreateNewTabRow() => new()
    {
        Title = "New query tab",
        IconKind = CommandPaletteIconKind.Plus,
        ActionVerb = "Create",
        ExecuteAsync = () =>
        {
            _host.AddNewTabCommand.Execute(null);
            return Task.CompletedTask;
        }
    };

    private CommandPaletteRowViewModel CreateNewConnectionRow() => new()
    {
        Title = "New connection...",
        IconKind = CommandPaletteIconKind.Plus,
        ShortcutKeys = NewConnectionKeys,
        ActionVerb = "Open",
        ExecuteAsync = () => _host.NewConnectionCommand.ExecuteAsync(null)
    };

    private CommandPaletteRowViewModel CreateToggleSidebarRow() => new()
    {
        Title = _host.IsSidebarVisible ? "Hide sidebar" : "Show sidebar",
        IconKind = CommandPaletteIconKind.Sidebar,
        ShortcutKeys = SidebarKeys,
        ActionVerb = "Toggle",
        ExecuteAsync = () =>
        {
            _host.ToggleSidebarCommand.Execute(null);
            return Task.CompletedTask;
        }
    };

    private CommandPaletteRowViewModel CreateOpenSettingsRow() => new()
    {
        Title = _host.IsSettingsOpen ? "Close settings" : "Open settings",
        IconKind = CommandPaletteIconKind.Settings,
        ShortcutKeys = SettingsKeys,
        ActionVerb = "Open",
        ExecuteAsync = () =>
        {
            _host.ToggleSettingsCommand.Execute(null);
            return Task.CompletedTask;
        }
    };

    private CommandPaletteRowViewModel CreateTableObjectRow(IndexedTable tbl, IReadOnlyList<IndexedColumn> matchingColumns)
    {
        var schemaPart = string.IsNullOrEmpty(tbl.SchemaName) ? string.Empty : $"{tbl.SchemaName} · ";
        var colHint = matchingColumns.Count > 0 ? $" · col: {matchingColumns[0].Name}" : string.Empty;
        var subtitle = $"{schemaPart}{tbl.Subtitle}{colHint}";
        var capturedSchema = tbl.SchemaName;
        var capturedName = tbl.Name;

        return new CommandPaletteRowViewModel
        {
            Title = tbl.Name,
            Subtitle = subtitle,
            IconKind = tbl.IsView ? CommandPaletteIconKind.View : CommandPaletteIconKind.Table,
            ActionVerb = "Open",
            ExecuteAsync = () => _host.OpenTableInActiveOrNewTabAsync(capturedSchema, capturedName)
        };
    }

    private void AppendIndexedObjectRows(
        List<CommandPaletteRowViewModel> target,
        IReadOnlyList<ObjectSearchMatch> matches,
        CommandPaletteIconKind icon,
        SchemaObjectKind kind,
        ref int remaining)
    {
        for (int i = 0; i < matches.Count && remaining > 0; i++)
        {
            target.Add(CreateSchemaObjectRow(matches[i].Object, icon, kind));
            remaining--;
        }
    }

    private void AddScoredObjectMatches(
        List<ScoredRow> target,
        IReadOnlyList<ObjectSearchMatch> matches,
        CommandPaletteIconKind icon,
        SchemaObjectKind kind)
    {
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            target.Add(new ScoredRow(CreateSchemaObjectRow(m.Object, icon, kind), m.Score));
        }
    }

    private CommandPaletteRowViewModel CreateSchemaObjectRow(
        IndexedSchemaObject obj,
        CommandPaletteIconKind icon,
        SchemaObjectKind kind)
    {
        var schemaPrefix = string.IsNullOrEmpty(obj.SchemaName) ? string.Empty : obj.SchemaName;
        var subtitle = string.IsNullOrEmpty(obj.Subtitle)
            ? schemaPrefix
            : (string.IsNullOrEmpty(schemaPrefix) ? obj.Subtitle : $"{schemaPrefix} · {obj.Subtitle}");

        var objectRef = new SchemaObjectRef(
            kind,
            obj.SchemaName,
            obj.Name,
            ParentTableName: obj.ParentTableName,
            SpecificIdentifier: obj.SpecificIdentifier);

        return new CommandPaletteRowViewModel
        {
            Title = obj.Name,
            Subtitle = subtitle,
            IconKind = icon,
            ActionVerb = "Open DDL",
            ExecuteAsync = () => _host.OpenObjectDdlInNewTabAsync(objectRef)
        };
    }

    private static string FormatConnectionSubtitle(ConnectionItemViewModel conn)
    {
        var profile = conn.Profile;
        if (profile.Engine == DatabaseEngine.Sqlite)
            return string.IsNullOrWhiteSpace(profile.FilePath) ? "(no file path)" : profile.FilePath;

        bool isDefaultPort = (profile.Engine is DatabaseEngine.MySql or DatabaseEngine.MariaDb && profile.Port == 3306)
            || (profile.Engine == DatabaseEngine.PostgreSql && profile.Port == 5432);

        if (string.IsNullOrWhiteSpace(profile.Database) && isDefaultPort && !profile.UsesSshTunnel)
            return profile.Host;

        return conn.FullEndpointDetail;
    }

    private static CommandPaletteIconKind GetEngineIcon(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => CommandPaletteIconKind.Sqlite,
        DatabaseEngine.MariaDb => CommandPaletteIconKind.MariaDb,
        DatabaseEngine.MySql => CommandPaletteIconKind.MySql,
        DatabaseEngine.PostgreSql => CommandPaletteIconKind.Postgres,
        _ => CommandPaletteIconKind.Database
    };

    private static void AddScored(List<ScoredRow> list, string query, CommandPaletteRowViewModel row, string? keywords = null)
    {
        int score = CommandPaletteSearch.Score(query, row.Title, row.Subtitle, keywords);
        if (score > 0)
            list.Add(new ScoredRow(row, score));
    }

    private static void SortAndTrim(List<ScoredRow> list, int maxItems)
    {
        list.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : string.Compare(a.Row.Title, b.Row.Title, StringComparison.OrdinalIgnoreCase);
        });

        if (list.Count > maxItems)
            list.RemoveRange(maxItems, list.Count - maxItems);
    }

    private static void AppendSectionIfAny(
        List<CommandPaletteRowViewModel> target,
        string sectionTitle,
        List<ScoredRow> items)
    {
        if (items.Count == 0)
            return;

        target.Add(CommandPaletteRowViewModel.Header(sectionTitle));
        for (int i = 0; i < items.Count; i++)
            target.Add(items[i].Row);
    }

    private static void AppendRawSectionIfAny(
        List<CommandPaletteRowViewModel> target,
        string sectionTitle,
        List<CommandPaletteRowViewModel> items)
    {
        if (items.Count == 0)
            return;

        target.Add(CommandPaletteRowViewModel.Header(sectionTitle));
        for (int i = 0; i < items.Count; i++)
            target.Add(items[i]);
    }
}
