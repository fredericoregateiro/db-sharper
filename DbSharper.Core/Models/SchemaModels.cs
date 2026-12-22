namespace DbSharper.Core.Models;

public enum RoutineKind
{
    Function,
    Procedure
}

public enum SchemaObjectKind
{
    Table,
    View,
    MaterializedView,
    Procedure,
    Function,
    Trigger,
    Sequence,
    Event
}

public sealed record SchemaObjectRef(
    SchemaObjectKind Kind,
    string? Schema,
    string Name,
    string? ParentTableName = null,
    string? SpecificIdentifier = null);

public sealed class DatabaseSchema
{
    public string DatabaseName { get; init; } = string.Empty;
    public List<SchemaGroup> Schemas { get; init; } = [];
    public DateTimeOffset LoadedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public IEnumerable<TableInfo> AllTables() => Schemas.SelectMany(s => s.Tables);
    public IEnumerable<RoutineInfo> AllProcedures() => Schemas.SelectMany(s => s.Procedures);
    public IEnumerable<RoutineInfo> AllFunctions() => Schemas.SelectMany(s => s.Functions);
    public IEnumerable<TriggerInfo> AllTriggers() => Schemas.SelectMany(s => s.Triggers);
    public IEnumerable<SequenceInfo> AllSequences() => Schemas.SelectMany(s => s.Sequences);
    public IEnumerable<EventInfo> AllEvents() => Schemas.SelectMany(s => s.Events);
}

public sealed class SchemaGroup
{
    public string Name { get; init; } = string.Empty;
    public List<TableInfo> Tables { get; init; } = [];
    public List<RoutineInfo> Procedures { get; init; } = [];
    public List<RoutineInfo> Functions { get; init; } = [];
    public List<TriggerInfo> Triggers { get; init; } = [];
    public List<SequenceInfo> Sequences { get; init; } = [];
    public List<EventInfo> Events { get; init; } = [];
}

public sealed class TableInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsView { get; init; }
    public bool IsMaterializedView { get; init; }
    public long? EstimatedRowCount { get; init; }
    public List<ColumnInfo> Columns { get; init; } = [];
    public List<IndexInfo> Indexes { get; init; } = [];
    public List<ForeignKeyInfo> ForeignKeys { get; init; } = [];

    public string QualifiedDisplayName => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class RoutineInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public RoutineKind Kind { get; init; }
    public string Arguments { get; init; } = string.Empty;
    public string? ReturnType { get; init; }
    public string? Language { get; init; }
    public string? SpecificName { get; init; }

    public string QualifiedDisplayName => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class TriggerInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TableName { get; init; } = string.Empty;
    public string Timing { get; init; } = string.Empty;
    public string Event { get; init; } = string.Empty;
    public string? SpecificName { get; init; }

    public string QualifiedDisplayName => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class SequenceInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? DataType { get; init; }

    public string QualifiedDisplayName => string.IsNullOrEmpty(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class EventInfo
{
    public string Schema { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string? Schedule { get; init; }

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
