namespace DbSharper.Core.Models;

public sealed class QueryColumn
{
    public string Name { get; init; } = string.Empty;
    public string? BaseColumnName { get; init; }
    public string DataTypeName { get; init; } = string.Empty;
    public int Ordinal { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsNullable { get; init; } = true;
    public bool IsReadOnly { get; init; }
}

public sealed class QueryResult
{
    public List<QueryColumn> Columns { get; init; } = [];
    public List<object?[]> Rows { get; init; } = [];
    public int RowsAffected { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string ExecutedSql { get; init; } = string.Empty;
    public bool HasMoreRows { get; init; }
    public string? SourceSchema { get; init; }
    public string? SourceTable { get; init; }
    public int[] PrimaryKeyColumnIndices { get; init; } = [];
    public long? TotalRowCount { get; init; }
    public int Limit { get; init; }
    public int Offset { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ReadOnlyReason { get; init; }
    public List<QueryResult> ResultSets { get; init; } = [];

    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);
    public bool IsEditable =>
        IsSuccess
        && !string.IsNullOrEmpty(SourceTable)
        && PrimaryKeyColumnIndices.Length > 0
        && Columns.Count > 0;
}

public sealed class ExecutionPlanResult
{
    public bool IsAnalyzed { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string ExecutedSql { get; init; } = string.Empty;
    public string RawPlanText { get; init; } = string.Empty;
    public List<ExecutionPlanNode> Roots { get; init; } = [];
    public string? ErrorMessage { get; init; }
    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);
}

public sealed class ExecutionPlanNode
{
    public string NodeType { get; init; } = string.Empty;
    public string? RelationName { get; init; }
    public string? Alias { get; init; }
    public double? StartupCost { get; init; }
    public double? TotalCost { get; init; }
    public double? EstimatedRows { get; init; }
    public double? ActualRows { get; init; }
    public double? ActualTimeMs { get; init; }
    public string? Filter { get; init; }
    public string? IndexName { get; init; }
    public string? Detail { get; init; }
    public List<ExecutionPlanNode> Children { get; init; } = [];

    public bool HasMisestimate
    {
        get
        {
            if (EstimatedRows is not > 0 || ActualRows is null)
                return false;
            var est = EstimatedRows.Value;
            var act = Math.Max(ActualRows.Value, 1.0);
            return (act / est >= 10.0) || (est / act >= 10.0);
        }
    }

    public string SummaryLabel
    {
        get
        {
            var target = string.IsNullOrWhiteSpace(RelationName) ? "" : $" on {RelationName}";
            var cost = TotalCost.HasValue ? $" [cost: {TotalCost.Value:0.##}]" : "";
            var rows = (EstimatedRows, ActualRows) switch
            {
                ({ } est, { } act) => $" [est: {est:0.#}, act: {act:0.#}]",
                ({ } est, null) => $" [est: {est:0.#}]",
                (null, { } act) => $" [act: {act:0.#}]",
                _ => ""
            };
            var time = ActualTimeMs.HasValue ? $" ({ActualTimeMs.Value:0.###} ms)" : "";
            var warn = HasMisestimate ? " [MISESTIMATE]" : "";
            return $"{NodeType}{target}{cost}{rows}{time}{warn}";
        }
    }
}
