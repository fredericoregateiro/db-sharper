namespace DbSharper.Core.Models;

public readonly record struct CellCoordinate(int RowIndex, int ColumnIndex);

public sealed class PendingCellEdit
{
    public int RowIndex { get; init; }
    public int ColumnIndex { get; init; }
    public object? OriginalValue { get; init; }
    public object? NewValue { get; set; }
    public bool IsNull { get; set; }
}

public sealed class PendingRowInsert
{
    public int TempRowIndex { get; init; }
    public object?[] Values { get; init; } = [];
}

public sealed class EditStagingSummary
{
    public int UpdatedCellCount { get; init; }
    public int InsertedRowCount { get; init; }
    public int DeletedRowCount { get; init; }
    public List<string> Statements { get; init; } = [];
}
