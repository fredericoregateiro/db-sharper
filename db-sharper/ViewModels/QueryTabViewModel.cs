using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbSharper.Controls;
using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using System.Collections.ObjectModel;
using System.Text;

namespace DbSharper.ViewModels;

public sealed partial class ResultSetOption(int index, string label, QueryResult result, IRelayCommand selectCommand) : ObservableObject
{
    public int Index { get; } = index;
    public string Label { get; } = label;
    public QueryResult Result { get; } = result;
    public IRelayCommand SelectCommand { get; } = selectCommand;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

public partial class QueryTabViewModel(
    MainWindowViewModel host,
    string title,
    string initialSql = "",
    string? id = null,
    string? relativeFilePath = null) : ObservableObject, IDisposable
{
    private readonly MainWindowViewModel _host = host;
    private CancellationTokenSource? _cts;
    private int _nextTempInsertId = -1;
    private bool _isJsonDirty = true;
    private int _jsonGenerationVersion;
    private bool _disposed;
    private const int AsyncJsonRowThreshold = 1000;

    public string Id { get; } = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;

    [ObservableProperty]
    public partial string Title { get; set; } = title;

    [ObservableProperty]
    public partial string? RelativeFilePath { get; set; } = relativeFilePath;

    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    [ObservableProperty]
    public partial string RenameDraft { get; set; } = string.Empty;

    internal bool IsFileDirty { get; set; }

    public string? FullFilePath => _host.ResolveScriptFullPath(RelativeFilePath);
    public bool HasFileOnDisk => !string.IsNullOrWhiteSpace(FullFilePath) && File.Exists(FullFilePath);
    public string FilePathTooltip => FullFilePath ?? "Empty script (saved to .sql automatically when you type or rename)";

    [ObservableProperty]
    public partial string SqlText { get; set; } = initialSql;

    [ObservableProperty]
    public partial string SelectedSqlText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int CaretOffset { get; set; }

    [ObservableProperty]
    public partial int RowLimit { get; set; } = 500;

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial int ResultSubTabIndex { get; set; }

    [ObservableProperty]
    public partial ResultViewMode ResultViewMode { get; set; } = ResultViewMode.Table;

    [ObservableProperty]
    public partial string JsonResultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsGeneratingJson { get; set; }

    [ObservableProperty]
    public partial bool JsonWordWrap { get; set; }

    [ObservableProperty]
    public partial QueryResult? Result { get; set; }

    public ObservableCollection<ResultSetOption> ResultSets { get; } = [];

    [ObservableProperty]
    public partial ResultSetOption? SelectedResultSet { get; set; }

    public bool HasMultipleResultSets => ResultSets.Count > 1;

    [ObservableProperty]
    public partial ExecutionPlanResult? PlanResult { get; set; }

    [ObservableProperty]
    public partial string PlanRawText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MessagesText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusSummary { get; set; } = "Ready";

    [ObservableProperty]
    public partial bool IsBrowsingTable { get; set; }

    [ObservableProperty]
    public partial string? BrowseSchema { get; set; }

    [ObservableProperty]
    public partial string? BrowseTable { get; set; }

    [ObservableProperty]
    public partial int BrowseOffset { get; set; }

    [ObservableProperty]
    public partial string? SortColumn { get; set; }

    [ObservableProperty]
    public partial int SortColumnIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool SortDescending { get; set; }

    [ObservableProperty]
    public partial string WhereFilter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int EditVersion { get; set; }
    public ObservableCollection<ExecutionPlanNodeViewModel> PlanNodes { get; } = [];

    // Inline editing staging
    public Dictionary<CellCoordinate, PendingCellEdit> PendingCellEdits { get; } = [];
    public List<PendingRowInsert> PendingRowInserts { get; } = [];
    public HashSet<int> PendingRowDeletes { get; } = [];

    public int PendingChangesCount =>
        PendingCellEdits.Count + PendingRowInserts.Count + PendingRowDeletes.Count;

    public bool HasPendingChanges => PendingChangesCount > 0;
    public bool IsTableResultView => ResultViewMode == ResultViewMode.Table;
    public bool IsJsonResultView => ResultViewMode == ResultViewMode.Json;
    public bool HasJsonResult => Result is { IsSuccess: true, Columns.Count: > 0 };
    public bool CanCopyJson => HasJsonResult && !IsGeneratingJson && !string.IsNullOrEmpty(JsonResultText);
    public bool IsResultEditable => Result?.IsEditable == true && _host.ActiveProfile?.AccessMode != AccessMode.ReadOnly;
    public bool ShowReadOnlyIndicator => Result is { IsSuccess: true, Columns.Count: > 0 } && !IsResultEditable;
    public string EditableTableBadge => IsResultEditable && !string.IsNullOrWhiteSpace(Result?.SourceTable)
        ? $"Editable: {Result.SourceTable}"
        : string.Empty;
    public string EditStatusTooltip => _host.ActiveProfile?.AccessMode == AccessMode.ReadOnly
        ? "Connection is in Read-Only mode. Switch access mode to Read-write in the top toolbar to edit."
        : !string.IsNullOrWhiteSpace(Result?.ReadOnlyReason)
            ? Result.ReadOnlyReason!
            : "Query result is read-only.";

    public string PageInfoText
    {
        get
        {
            if (!IsBrowsingTable || Result is null)
                return string.Empty;

            var start = Result.Rows.Count == 0 ? 0 : BrowseOffset + 1;
            var end = BrowseOffset + Result.Rows.Count;
            var total = Result.TotalRowCount.HasValue ? $" of {Result.TotalRowCount.Value:N0}" : "";
            return $"Rows {start:N0}–{end:N0}{total}";
        }
    }

    public bool CanGoPreviousPage => IsBrowsingTable && BrowseOffset > 0 && !IsRunning;
    public bool CanGoNextPage => IsBrowsingTable && Result is not null && !IsRunning &&
        (Result.HasMoreRows || (Result.TotalRowCount.HasValue && BrowseOffset + Result.Rows.Count < Result.TotalRowCount.Value) || Result.Rows.Count >= RowLimit);

    public DatabaseSchema? ActiveSchema => _host.CurrentSchema;

    public void NotifySchemaUpdated() => OnPropertyChanged(nameof(ActiveSchema));
    public void NotifyFilePathChanged()
    {
        OnPropertyChanged(nameof(FullFilePath));
        OnPropertyChanged(nameof(HasFileOnDisk));
        OnPropertyChanged(nameof(FilePathTooltip));
    }

    partial void OnRelativeFilePathChanged(string? value) => NotifyFilePathChanged();

    partial void OnSqlTextChanged(string value) => _host.NotifyTabSqlChanged(this);

    [RelayCommand]
    public void BeginRename()
    {
        RenameDraft = Title;
        IsRenaming = true;
    }

    [RelayCommand]
    public void CommitRename()
    {
        if (!IsRenaming)
            return;

        IsRenaming = false;
        _host.RenameTab(this, RenameDraft);
    }

    [RelayCommand]
    public void CancelRename()
    {
        IsRenaming = false;
        RenameDraft = Title;
    }

    [RelayCommand]
    private void RevealInExplorer() => _host.RevealTabInExplorer(this);

    [RelayCommand]
    private async Task CopyFilePathAsync()
    {
        if (_host.CopyTextToClipboardAsync is null)
            return;

        var path = FullFilePath ?? _host.GetCurrentScopeDirectoryFullPath();
        await _host.CopyTextToClipboardAsync(path);
        _host.GlobalStatus = $"Copied path: {path}";
    }
    public void NotifyAccessModeUpdated()
    {
        OnPropertyChanged(nameof(IsResultEditable));
        OnPropertyChanged(nameof(ShowReadOnlyIndicator));
        OnPropertyChanged(nameof(EditableTableBadge));
        OnPropertyChanged(nameof(EditStatusTooltip));
    }

    partial void OnResultChanged(QueryResult? value)
    {
        OnPropertyChanged(nameof(IsResultEditable));
        OnPropertyChanged(nameof(ShowReadOnlyIndicator));
        OnPropertyChanged(nameof(EditableTableBadge));
        OnPropertyChanged(nameof(EditStatusTooltip));
        OnPropertyChanged(nameof(PageInfoText));
        OnPropertyChanged(nameof(CanGoPreviousPage));
        OnPropertyChanged(nameof(CanGoNextPage));
        OnPropertyChanged(nameof(HasJsonResult));
        OnPropertyChanged(nameof(CanCopyJson));
        InvalidateJsonView();
    }

    partial void OnResultViewModeChanged(ResultViewMode value)
    {
        OnPropertyChanged(nameof(IsTableResultView));
        OnPropertyChanged(nameof(IsJsonResultView));
        if (value == ResultViewMode.Json)
        {
            RefreshJsonViewIfNeeded();
        }
        else
        {
            _jsonGenerationVersion++;
            IsGeneratingJson = false;
            JsonResultText = string.Empty;
            _isJsonDirty = true;
        }
    }

    partial void OnJsonResultTextChanged(string value) => OnPropertyChanged(nameof(CanCopyJson));

    partial void OnIsGeneratingJsonChanged(bool value) => OnPropertyChanged(nameof(CanCopyJson));

    partial void OnSortColumnIndexChanged(int value)
    {
        if (!IsBrowsingTable)
            InvalidateJsonView();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (!IsBrowsingTable)
            InvalidateJsonView();
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanGoPreviousPage));
        OnPropertyChanged(nameof(CanGoNextPage));
        ExecuteStatementCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task ExecuteCurrentAsync()
    {
        if (!string.IsNullOrWhiteSpace(SelectedSqlText))
        {
            await RunSqlAsync(SelectedSqlText, executeAsScript: true);
            return;
        }

        var sqlToRun = SqlStatementSplitter.GetStatementAtCaret(SqlText, CaretOffset);
        if (string.IsNullOrWhiteSpace(sqlToRun))
            sqlToRun = SqlText;

        await RunSqlAsync(sqlToRun, executeAsScript: false);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteStatement))]
    private async Task ExecuteStatementAsync(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return;

        await RunSqlAsync(sql, executeAsScript: false);
    }

    private bool CanExecuteStatement(string? sql) => !IsRunning && !string.IsNullOrWhiteSpace(sql);

    [RelayCommand]
    private async Task ExecuteAllAsync()
    {
        await RunSqlAsync(SqlText, executeAsScript: true);
    }

    [RelayCommand]
    private async Task ExplainAsync() => await RunExplainInternalAsync(analyze: false);

    [RelayCommand]
    private async Task ExplainAnalyzeAsync() => await RunExplainInternalAsync(analyze: true);

    [RelayCommand]
    private void FormatSql()
    {
        if (!string.IsNullOrWhiteSpace(SqlText))
            SqlText = SqlFormatter.Format(SqlText);
    }

    [RelayCommand]
    private void CancelExecution()
    {
        _cts?.Cancel();
        StatusSummary = "Cancelling...";
    }

    [RelayCommand]
    private void ShowTableResultView() => ResultViewMode = ResultViewMode.Table;

    [RelayCommand]
    private void ShowJsonResultView() => ResultViewMode = ResultViewMode.Json;

    [RelayCommand]
    private void ToggleJsonWordWrap() => JsonWordWrap = !JsonWordWrap;

    [RelayCommand]
    private async Task CopyJsonAsync()
    {
        if (!CanCopyJson || _host.CopyTextToClipboardAsync is null)
            return;

        await _host.CopyTextToClipboardAsync(JsonResultText);
        var rowCount = Result?.Rows.Count ?? 0;
        _host.GlobalStatus = $"Copied JSON ({rowCount:N0} rows) to clipboard";
    }

    [RelayCommand]
    private void AddNewRow()
    {
        if (!IsResultEditable || Result is null)
            return;

        var values = new object?[Result.Columns.Count];
        PendingRowInserts.Add(new PendingRowInsert
        {
            TempRowIndex = _nextTempInsertId--,
            Values = values
        });
        NotifyEditsChanged();
        if (ResultViewMode != ResultViewMode.Table)
            ResultViewMode = ResultViewMode.Table;
    }

    [RelayCommand]
    private void DiscardEdits()
    {
        ClearStaging();
        StatusSummary = "Discarded staged edits";
    }

    [RelayCommand]
    private async Task PreviewAndApplyEditsAsync()
    {
        var session = _host.ActiveSession;
        var profile = _host.ActiveProfile;
        if (session is null || profile is null || Result is null || !HasPendingChanges)
            return;

        if (profile.AccessMode == AccessMode.ReadOnly)
        {
            AppendMessage("Blocked: Connection is in Read-Only mode.");
            ResultSubTabIndex = 2;
            return;
        }

        EditStagingSummary summary;
        try
        {
            summary = SqlEditGenerator.GenerateStatements(
                profile.Engine,
                Result,
                [.. PendingCellEdits.Values],
                PendingRowInserts,
                PendingRowDeletes);
        }
        catch (Exception ex)
        {
            AppendMessage($"Cannot generate edit SQL: {ex.Message}");
            ResultSubTabIndex = 2;
            return;
        }

        if (summary.Statements.Count == 0)
        {
            ClearStaging();
            return;
        }

        var previewSb = new StringBuilder();
        previewSb.AppendLine("BEGIN;");
        foreach (var stmt in summary.Statements)
            previewSb.AppendLine(stmt);
        previewSb.AppendLine("COMMIT;");

        var summaryText = $"{summary.UpdatedCellCount} cell update(s), {summary.InsertedRowCount} insert(s), {summary.DeletedRowCount} delete(s)";
        if (_host.ConfirmSqlPreviewAsync is not null)
        {
            var approved = await _host.ConfirmSqlPreviewAsync(summaryText, previewSb.ToString());
            if (!approved)
                return;
        }

        IsRunning = true;
        StatusSummary = "Applying staged edits...";
        var executedSql = Result.ExecutedSql;
        try
        {
            var affected = await session.ExecuteNonQueryBatchAsync(summary.Statements);
            AppendMessage($"Transaction committed: {affected} row(s) affected ({summaryText}).");
            ClearStaging();

            if (IsBrowsingTable && !string.IsNullOrWhiteSpace(BrowseTable))
                await LoadBrowsePageAsync();
            else if (!string.IsNullOrWhiteSpace(executedSql))
                await RunSqlAsync(executedSql, executeAsScript: false);
        }
        catch (Exception ex)
        {
            AppendMessage($"Transaction rolled back: {ex.Message}");
            ResultSubTabIndex = 2;
            StatusSummary = "Edit transaction failed";
        }
        finally
        {
            IsRunning = false;
        }
    }

    public void HandleCellEdit(CellEditCommittedEventArgs args)
    {
        if (!IsResultEditable || Result is null)
            return;

        if (args.ColumnIndex < 0 || args.ColumnIndex >= Result.Columns.Count)
            return;

        var col = Result.Columns[args.ColumnIndex];
        if (col.IsReadOnly)
            return;

        if (args.Row.IsInserted)
        {
            if (args.ColumnIndex < args.Row.Values.Length)
            {
                args.Row.Values[args.ColumnIndex] = args.SetNull
                    ? null
                    : CellValueConverter.ConvertForColumn(args.NewText, col, originalValue: null);
            }
            NotifyEditsChanged();
            return;
        }

        var coord = new CellCoordinate(args.Row.SourceRowIndex, args.ColumnIndex);
        var originalVal = args.ColumnIndex < args.Row.Values.Length ? args.Row.Values[args.ColumnIndex] : null;
        var originalDisplay = originalVal is null || originalVal is DBNull ? null : DataExporter.FormatCellDisplay(originalVal);
        var convertedNewVal = args.SetNull ? null : CellValueConverter.ConvertForColumn(args.NewText, col, originalVal);

        if (args.SetNull && originalVal is null or DBNull)
        {
            PendingCellEdits.Remove(coord);
        }
        else if (!args.SetNull
            && (Equals(convertedNewVal, originalVal) || string.Equals(args.NewText, originalDisplay, StringComparison.Ordinal)))
        {
            PendingCellEdits.Remove(coord);
        }
        else
        {
            PendingCellEdits[coord] = new PendingCellEdit
            {
                RowIndex = args.Row.SourceRowIndex,
                ColumnIndex = args.ColumnIndex,
                OriginalValue = originalVal,
                NewValue = convertedNewVal,
                IsNull = args.SetNull
            };
        }

        NotifyEditsChanged();
    }

    public void HandleToggleDeleteRow(ResultRowItem row)
    {
        if (!IsResultEditable)
            return;

        if (row.IsInserted)
        {
            PendingRowInserts.RemoveAll(r => r.TempRowIndex == row.SourceRowIndex);
        }
        else if (!PendingRowDeletes.Remove(row.SourceRowIndex))
        {
            PendingRowDeletes.Add(row.SourceRowIndex);
        }

        NotifyEditsChanged();
    }

    public async Task BrowseTableAsync(string? schema, string table)
    {
        IsBrowsingTable = true;
        BrowseSchema = schema;
        BrowseTable = table;
        BrowseOffset = 0;
        SortColumn = null;
        SortColumnIndex = -1;
        SortDescending = false;
        WhereFilter = string.Empty;
        Title = table;
        if (!string.IsNullOrWhiteSpace(RelativeFilePath))
            _host.SyncTabFileNameWithTitle(this);
        await LoadBrowsePageAsync();
    }

    public async Task SortBrowseOrResultAsync(int columnIndex, string? columnName, bool descending)
    {
        SortColumn = columnName;
        SortColumnIndex = columnIndex;
        SortDescending = descending;

        if (IsBrowsingTable && !string.IsNullOrWhiteSpace(BrowseTable))
        {
            BrowseOffset = 0;
            await LoadBrowsePageAsync();
        }
    }

    [RelayCommand]
    private async Task ApplyTableFilterAsync()
    {
        if (!IsBrowsingTable)
            return;
        BrowseOffset = 0;
        await LoadBrowsePageAsync();
    }

    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (!CanGoNextPage)
            return;
        BrowseOffset += RowLimit;
        await LoadBrowsePageAsync();
    }

    [RelayCommand]
    private async Task PreviousPageAsync()
    {
        if (!CanGoPreviousPage)
            return;
        BrowseOffset = Math.Max(0, BrowseOffset - RowLimit);
        await LoadBrowsePageAsync();
    }

    public async Task LoadBrowsePageAsync()
    {
        var session = _host.ActiveSession;
        if (session is null || string.IsNullOrWhiteSpace(BrowseTable))
            return;

        var cts = ResetCts();
        IsRunning = true;
        ClearStaging();
        ClearResultSets();
        StatusSummary = $"Loading {BrowseTable}...";

        try
        {
            var res = await session.BrowseTableAsync(
                BrowseSchema,
                BrowseTable,
                RowLimit,
                BrowseOffset,
                SortColumn,
                SortDescending,
                WhereFilter,
                cts.Token);

            SqlText = res.ExecutedSql;
            Result = res;
            if (res.IsSuccess)
            {
                ResultSubTabIndex = 0;
                StatusSummary = $"{res.Rows.Count:N0} rows in {res.Elapsed.TotalMilliseconds:0.#} ms";
                _host.GlobalStatus = $"{BrowseTable}: {PageInfoText} ({res.Elapsed.TotalMilliseconds:0.#} ms)";
            }
            else
            {
                AppendMessage($"Error: {res.ErrorMessage}");
                ResultSubTabIndex = 2;
                StatusSummary = "Query failed";
            }
        }
        catch (OperationCanceledException)
        {
            StatusSummary = "Cancelled";
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void ClearResultSets()
    {
        ResultSets.Clear();
        SelectedResultSet = null;
        OnPropertyChanged(nameof(HasMultipleResultSets));
    }

    private void SelectResultSet(ResultSetOption? option)
    {
        if (option is null)
            return;

        foreach (var item in ResultSets)
            item.IsSelected = ReferenceEquals(item, option);

        SelectedResultSet = option;
        SortColumn = null;
        SortColumnIndex = -1;
        SortDescending = false;
        Result = option.Result;
    }

    private void PopulateResultSets(IReadOnlyList<QueryResult> results)
    {
        ResultSets.Clear();
        for (int i = 0; i < results.Count; i++)
        {
            var rs = results[i];
            var suffix = rs.HasMoreRows ? "+" : string.Empty;
            var noun = rs.Rows.Count == 1 && !rs.HasMoreRows ? "row" : "rows";
            var label = $"Result {i + 1} ({rs.Rows.Count:N0}{suffix} {noun})";
            ResultSetOption? option = null;
            option = new ResultSetOption(i, label, rs, new RelayCommand(() => SelectResultSet(option)));
            ResultSets.Add(option);
        }

        OnPropertyChanged(nameof(HasMultipleResultSets));
        if (ResultSets.Count > 0)
            SelectResultSet(ResultSets[0]);
    }

    private async Task RunSqlAsync(string rawSql, bool executeAsScript)
    {
        _host.FlushDirtyTabs();

        var session = _host.ActiveSession;
        var profile = _host.ActiveProfile;
        if (session is null || profile is null)
        {
            AppendMessage("No active database connection. Connect to a database first.");
            ResultSubTabIndex = 2;
            return;
        }

        string sqlToExecute;
        if (executeAsScript)
        {
            var prepared = SqlScriptPreprocessor.PrepareForServerExecution(rawSql, session.EffectiveEngine);
            if (string.IsNullOrWhiteSpace(SqlDialectHelper.StripLeadingCommentsAndWhitespace(prepared)))
                return;

            sqlToExecute = rawSql;
        }
        else
        {
            var spans = SqlStatementSplitter.Split(rawSql);
            if (spans.Count == 0)
                return;

            sqlToExecute = spans[0].Text;
        }

        var statementsForSafety = SqlStatementSplitter.Split(sqlToExecute).Select(s => s.Text).ToList();
        if (statementsForSafety.Count == 0)
            statementsForSafety.Add(sqlToExecute);

        var safety = SqlSafetyAnalyzer.Evaluate(statementsForSafety, profile.AccessMode);
        if (safety.IsBlocked)
        {
            AppendMessage($"BLOCKED [{profile.AccessMode}]: {safety.Reason}");
            ResultSubTabIndex = 2;
            StatusSummary = "Blocked by Read-Only mode";
            return;
        }

        if (safety.RequiresConfirmation && _host.ConfirmDestructiveSqlAsync is not null)
        {
            var confirmed = await _host.ConfirmDestructiveSqlAsync(
                profile.Environment.ToString().ToUpperInvariant(),
                safety.Reason,
                sqlToExecute);
            if (!confirmed)
            {
                StatusSummary = "Execution cancelled by user";
                return;
            }
        }

        var cts = ResetCts();
        IsRunning = true;
        IsBrowsingTable = false;
        SortColumn = null;
        SortColumnIndex = -1;
        SortDescending = false;
        ClearStaging();
        ClearResultSets();
        StatusSummary = executeAsScript ? "Executing script..." : "Executing query...";

        try
        {
            var res = await session.ExecuteQueryAsync(sqlToExecute, RowLimit, cts.Token);
            _host.RecordHistory(sqlToExecute, res);

            var msgSb = new StringBuilder();
            if (res.IsSuccess)
            {
                if (res.ResultSets.Count > 1)
                {
                    PopulateResultSets(res.ResultSets);
                    long totalRows = 0;
                    msgSb.AppendLine($"OK ({res.Elapsed.TotalMilliseconds:0.#} ms): {res.ResultSets.Count} result set(s)");
                    for (int i = 0; i < res.ResultSets.Count; i++)
                    {
                        var rs = res.ResultSets[i];
                        totalRows += rs.Rows.Count;
                        msgSb.AppendLine($"  Result {i + 1}: {rs.Rows.Count:N0} row(s){(rs.HasMoreRows ? " (limit reached)" : "")}");
                    }
                    if (res.RowsAffected > 0)
                        msgSb.AppendLine($"Total rows affected: {res.RowsAffected:N0}");

                    ResultSubTabIndex = 0;
                    StatusSummary = $"{res.ResultSets.Count} result sets ({totalRows:N0} rows) in {res.Elapsed.TotalMilliseconds:0.#} ms";
                }
                else
                {
                    Result = res;
                    var detail = res.Columns.Count > 0
                        ? $"{res.Rows.Count:N0} row(s){(res.HasMoreRows ? " (limit reached)" : "")}"
                        : $"{res.RowsAffected:N0} row(s) affected";
                    msgSb.AppendLine($"OK ({res.Elapsed.TotalMilliseconds:0.#} ms): {detail}");

                    ResultSubTabIndex = res.Columns.Count > 0 ? 0 : 2;
                    StatusSummary = res.Columns.Count > 0
                        ? $"{res.Rows.Count:N0} rows in {res.Elapsed.TotalMilliseconds:0.#} ms"
                        : $"{res.RowsAffected:N0} rows affected in {res.Elapsed.TotalMilliseconds:0.#} ms";
                }

                MessagesText = msgSb.ToString().TrimEnd();
                _host.GlobalStatus = StatusSummary;

                if (session.SupportsDatabaseSwitching
                    && !string.Equals(session.CurrentDatabase, _host.ActiveDatabase, StringComparison.OrdinalIgnoreCase))
                {
                    await _host.SyncActiveDatabaseFromSessionAsync();
                }
                else if (SqlSafetyAnalyzer.MayModifySchema(sqlToExecute))
                {
                    await _host.RefreshSchemaAsync();
                }
            }
            else
            {
                if (res.ResultSets.Count > 1)
                {
                    PopulateResultSets(res.ResultSets);
                    msgSb.AppendLine($"Partial results returned before error ({res.ResultSets.Count} result set(s)):");
                    for (int i = 0; i < res.ResultSets.Count; i++)
                    {
                        var rs = res.ResultSets[i];
                        msgSb.AppendLine($"  Result {i + 1}: {rs.Rows.Count:N0} row(s){(rs.HasMoreRows ? " (limit reached)" : "")}");
                    }
                }
                else if (res.ResultSets.Count == 1)
                {
                    Result = res.ResultSets[0];
                    msgSb.AppendLine($"Partial result returned before error ({res.ResultSets[0].Rows.Count:N0} row(s)).");
                }
                else
                {
                    Result = res;
                }

                msgSb.AppendLine($"ERROR ({res.Elapsed.TotalMilliseconds:0.#} ms): {res.ErrorMessage}");
                MessagesText = msgSb.ToString().TrimEnd();
                ResultSubTabIndex = 2;
                StatusSummary = "Query error";
                _host.GlobalStatus = res.ErrorMessage ?? "Query error";
            }
        }
        catch (OperationCanceledException)
        {
            AppendMessage("Query execution cancelled.");
            StatusSummary = "Cancelled";
            ResultSubTabIndex = 2;
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task RunExplainInternalAsync(bool analyze)
    {
        var session = _host.ActiveSession;
        var profile = _host.ActiveProfile;
        if (session is null || profile is null)
        {
            AppendMessage("No active database connection.");
            ResultSubTabIndex = 2;
            return;
        }

        var sql = !string.IsNullOrWhiteSpace(SelectedSqlText)
            ? SelectedSqlText
            : SqlStatementSplitter.GetStatementAtCaret(SqlText, CaretOffset);

        if (string.IsNullOrWhiteSpace(sql))
            return;

        if (analyze)
        {
            var safety = SqlSafetyAnalyzer.Evaluate([sql], profile.AccessMode);
            if (safety.IsBlocked)
            {
                AppendMessage($"BLOCKED [{profile.AccessMode}]: EXPLAIN ANALYZE executes the query and {safety.Reason}");
                ResultSubTabIndex = 2;
                return;
            }
        }

        var cts = ResetCts();
        IsRunning = true;
        StatusSummary = analyze ? "Running EXPLAIN ANALYZE..." : "Running EXPLAIN...";

        try
        {
            var plan = await session.ExplainAsync(sql, analyze, cts.Token);
            PlanResult = plan;
            PlanRawText = plan.RawPlanText;
            PlanNodes.Clear();

            if (plan.IsSuccess)
            {
                foreach (var root in plan.Roots)
                    PlanNodes.Add(new ExecutionPlanNodeViewModel(root));
                ResultSubTabIndex = 1;
                StatusSummary = $"Plan generated in {plan.Elapsed.TotalMilliseconds:0.#} ms";
            }
            else
            {
                AppendMessage($"EXPLAIN failed: {plan.ErrorMessage}");
                ResultSubTabIndex = 2;
                StatusSummary = "Explain failed";
            }
        }
        catch (OperationCanceledException)
        {
            StatusSummary = "Cancelled";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync() => await ExportCoreAsync("csv");

    [RelayCommand]
    private async Task ExportJsonAsync() => await ExportCoreAsync("json");

    [RelayCommand]
    private async Task ExportSqlAsync() => await ExportCoreAsync("sql");

    private async Task ExportCoreAsync(string format)
    {
        if (Result is null || Result.Columns.Count == 0 || _host.PickSaveExportPathAsync is null)
            return;

        var defaultName = $"{(string.IsNullOrWhiteSpace(BrowseTable) ? "query_result" : BrowseTable)}.{format}";
        var path = await _host.PickSaveExportPathAsync(defaultName, format);
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            switch (format)
            {
                case "csv":
                {
                    await using var fs = File.Create(path);
                    DataExporter.ExportCsv(Result, fs, _host.CsvExportOptions);
                    break;
                }
                case "json":
                {
                    await using var fs = File.Create(path);
                    DataExporter.ExportJson(Result, fs);
                    break;
                }
                case "sql":
                {
                    var engine = _host.ActiveProfile?.Engine ?? DatabaseEngine.Sqlite;
                    var tableName = string.IsNullOrWhiteSpace(BrowseTable) ? "exported_table" : BrowseTable;
                    await using var sw = new StreamWriter(path, false, Encoding.UTF8);
                    DataExporter.ExportInsertSql(Result, engine, tableName, sw);
                    break;
                }
            }
            _host.GlobalStatus = $"Exported {Result.Rows.Count:N0} rows to {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            AppendMessage($"Export error: {ex.Message}");
            ResultSubTabIndex = 2;
        }
    }

    private void ClearStaging()
    {
        PendingCellEdits.Clear();
        PendingRowInserts.Clear();
        PendingRowDeletes.Clear();
        NotifyEditsChanged();
    }

    private void NotifyEditsChanged()
    {
        EditVersion++;
        OnPropertyChanged(nameof(PendingChangesCount));
        OnPropertyChanged(nameof(HasPendingChanges));
        InvalidateJsonView();
    }

    private void InvalidateJsonView()
    {
        _isJsonDirty = true;
        _jsonGenerationVersion++;

        if (ResultViewMode == ResultViewMode.Json)
        {
            RefreshJsonViewIfNeeded();
        }
        else if (!HasJsonResult)
        {
            JsonResultText = string.Empty;
            IsGeneratingJson = false;
            _isJsonDirty = false;
        }
    }

    private void RefreshJsonViewIfNeeded()
    {
        if (!_isJsonDirty)
            return;

        var result = Result;
        if (result is null || !result.IsSuccess || result.Columns.Count == 0)
        {
            JsonResultText = string.Empty;
            IsGeneratingJson = false;
            _isJsonDirty = false;
            return;
        }

        int[]? sortedIndices = null;
        if (!IsBrowsingTable && SortColumnIndex >= 0 && SortColumnIndex < result.Columns.Count)
        {
            int sortColIdx = SortColumnIndex;
            sortedIndices = ResultRowSorter.GetSortedRowIndices(
                result,
                sortColIdx,
                SortDescending,
                rowIdx => PendingCellEdits.TryGetValue(new CellCoordinate(rowIdx, sortColIdx), out var edit)
                    ? (edit.IsNull ? null : edit.NewValue)
                    : (sortColIdx < result.Rows[rowIdx].Length ? result.Rows[rowIdx][sortColIdx] : null));
        }

        bool hasStaging = PendingCellEdits.Count > 0 || PendingRowDeletes.Count > 0 || PendingRowInserts.Count > 0;
        List<object?[]>? effectiveRows = hasStaging ? BuildEffectiveRowsSnapshot(result, sortedIndices) : null;
        int totalRows = effectiveRows?.Count ?? result.Rows.Count;

        if (totalRows <= AsyncJsonRowThreshold)
        {
            JsonResultText = effectiveRows is not null
                ? DataExporter.FormatJson(result.Columns, effectiveRows)
                : DataExporter.FormatJson(result, sortedIndices);
            IsGeneratingJson = false;
            _isJsonDirty = false;
            return;
        }

        int version = ++_jsonGenerationVersion;
        IsGeneratingJson = true;
        _ = GenerateJsonInBackgroundAsync(version, result, sortedIndices, effectiveRows);
    }

    private async Task GenerateJsonInBackgroundAsync(
        int version,
        QueryResult result,
        int[]? sortedIndices,
        List<object?[]>? effectiveRows)
    {
        try
        {
            var json = await Task.Run(() => effectiveRows is not null
                ? DataExporter.FormatJson(result.Columns, effectiveRows)
                : DataExporter.FormatJson(result, sortedIndices));

            if (version != _jsonGenerationVersion)
                return;

            JsonResultText = json;
            _isJsonDirty = false;
        }
        catch (Exception ex)
        {
            if (version != _jsonGenerationVersion)
                return;

            AppendMessage($"JSON formatting error: {ex.Message}");
            JsonResultText = string.Empty;
        }
        finally
        {
            if (version == _jsonGenerationVersion)
                IsGeneratingJson = false;
        }
    }

    private List<object?[]> BuildEffectiveRowsSnapshot(QueryResult result, int[]? sortedIndices)
    {
        var snapshot = new List<object?[]>(result.Rows.Count + PendingRowInserts.Count);
        int colCount = result.Columns.Count;
        int count = sortedIndices?.Length ?? result.Rows.Count;

        for (int i = 0; i < count; i++)
        {
            int srcIdx = sortedIndices is not null ? sortedIndices[i] : i;
            if (PendingRowDeletes.Contains(srcIdx))
                continue;

            var srcRow = result.Rows[srcIdx];
            var rowCopy = new object?[colCount];
            for (int c = 0; c < colCount; c++)
            {
                if (PendingCellEdits.TryGetValue(new CellCoordinate(srcIdx, c), out var edit))
                    rowCopy[c] = edit.IsNull ? null : edit.NewValue;
                else if (c < srcRow.Length)
                    rowCopy[c] = srcRow[c];
            }
            snapshot.Add(rowCopy);
        }

        foreach (var inserted in PendingRowInserts)
        {
            var rowCopy = new object?[colCount];
            Array.Copy(inserted.Values, rowCopy, Math.Min(inserted.Values.Length, colCount));
            snapshot.Add(rowCopy);
        }

        return snapshot;
    }

    private CancellationTokenSource ResetCts()
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
        }
        _cts = new CancellationTokenSource();
        return _cts;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _jsonGenerationVersion++;
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }

        IsGeneratingJson = false;
        ClearResultSets();
        Result = null;
        PlanResult = null;
        JsonResultText = string.Empty;
        PlanRawText = string.Empty;
        MessagesText = string.Empty;
        PlanNodes.Clear();
        PendingCellEdits.Clear();
        PendingRowInserts.Clear();
        PendingRowDeletes.Clear();
    }

    private void AppendMessage(string msg)
    {
        MessagesText = string.IsNullOrWhiteSpace(MessagesText)
            ? msg
            : $"{MessagesText}\n{msg}";
    }
}
