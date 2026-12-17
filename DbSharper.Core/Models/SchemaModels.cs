namespace DbSharper.Core.Models;

public sealed class DatabaseSchema
{
    public string DatabaseName { get; init; } = string.Empty;
    public List<SchemaGroup> Schemas { get; init; } = [];
    public DateTimeOffset LoadedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public IEnumerable<TableInfo> AllTables() => Schemas.SelectMany(s => s.Tables);
}

public sealed class SchemaGroup
{
    public string Name { get; init; } = string.Empty;
    public List<TableInfo> Tables { get; init; } = [];
}

public sealed class TableInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsView { get; init; }
    public long? EstimatedRowCount { get; init; }
    public List<ColumnInfo> Columns { get; init; } = [];
    public List<IndexInfo> Indexes { get; init; } = [];
    public List<ForeignKeyInfo> ForeignKeys { get; init; } = [];

    public string QualifiedDisplayName => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class ColumnInfo
{
    public string Name { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public bool IsNullable { get; init; }
    public bool IsPrimaryKey { get; init; }
    public string? DefaultValue { get; init; }
    public int OrdinalPosition { get; init; }
}

public sealed class IndexInfo
{
    public string Name { get; init; } = string.Empty;
    public bool IsUnique { get; init; }
    public bool IsPrimary { get; init; }
    public List<string> Columns { get; init; } = [];
}

public sealed class ForeignKeyInfo
{
    public string Name { get; init; } = string.Empty;
    public string Column { get; init; } = string.Empty;
    public string ReferencedSchema { get; init; } = string.Empty;
    public string ReferencedTable { get; init; } = string.Empty;
    public string ReferencedColumn { get; init; } = string.Empty;
}
