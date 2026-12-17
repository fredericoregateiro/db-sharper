namespace DbSharper.Controls;

public sealed class ResultGridColumnHeader
{
    public int Ordinal { get; init; }
    public string Name { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public string DisplayDataType { get; init; } = string.Empty;
    public bool IsNumeric { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsReadOnly { get; init; }
    public double Width { get; set; } = 150;
}

public sealed class ResultRowItem
{
    public int DisplayRowIndex { get; set; }
    public int SourceRowIndex { get; init; }
    public bool IsInserted { get; init; }
    public object?[] Values { get; init; } = [];
    public VirtualizedResultGrid Owner { get; init; } = null!;
}

public sealed record CellEditCommittedEventArgs(
    ResultRowItem Row,
    int ColumnIndex,
    string? NewText,
    bool SetNull);

public sealed record ColumnSortRequestedEventArgs(
    int ColumnIndex,
    string? ColumnName,
    bool Descending);
