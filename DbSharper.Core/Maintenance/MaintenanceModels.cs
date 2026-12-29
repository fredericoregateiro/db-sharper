using DbSharper.Core.Models;

namespace DbSharper.Core.Maintenance;

public enum MaintenanceTargetScope
{
    Database,
    Table
}

public enum MaintenanceSafety
{
    ReadOnly,
    Write,
    HeavyConfirmation
}

public enum MaintenanceOutcome
{
    Healthy,
    Warning,
    IssuesFound,
    Failed,
    Cancelled
}

public enum MaintenanceOperationKind
{
    SqliteIntegrityCheck,
    SqliteQuickCheck,
    SqliteForeignKeyCheck,
    SqliteVacuum,
    SqliteAnalyze,
    SqliteReindex,

    PostgresHealthCheck,
    PostgresVacuum,
    PostgresVacuumAnalyze,
    PostgresVacuumFull,
    PostgresAnalyze,
    PostgresReindex,

    MySqlCheckTables,
    MySqlAnalyzeTables,
    MySqlOptimizeTables,
    MySqlRepairTable
}

public sealed record MaintenanceOperationDescriptor(
    MaintenanceOperationKind Kind,
    DatabaseEngine Engine,
    MaintenanceTargetScope Scope,
    string DisplayName,
    string Description,
    MaintenanceSafety Safety,
    bool StartsNewGroup = false);

public sealed class DatabaseMaintenanceRequest
{
    public required ConnectionProfile Profile { get; init; }
    public DatabaseEngine EffectiveEngine { get; init; }
    public string? Password { get; init; }
    public ConnectionSecrets? Secrets { get; init; }
    public string? DatabaseName { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public required MaintenanceOperationDescriptor Operation { get; init; }

    public ConnectionSecrets ResolveSecrets() =>
        Secrets ?? new ConnectionSecrets(DatabasePassword: Password);

    public DatabaseEngine ResolvedEngine =>
        Operation.Engine != default || EffectiveEngine != default
            ? (EffectiveEngine != default ? EffectiveEngine : Operation.Engine)
            : Profile.Engine;
}

public sealed record MaintenanceProgress(
    string Stage,
    string Detail,
    double Percent = 0,
    bool IsIndeterminate = true,
    string? LogLine = null);

public sealed class DatabaseMaintenanceResult
{
    public MaintenanceOutcome Outcome { get; init; }
    public string Summary { get; init; } = string.Empty;
    public string ExecutedSql { get; init; } = string.Empty;
    public TimeSpan Elapsed { get; init; }
    public long? SizeBeforeBytes { get; init; }
    public long? SizeAfterBytes { get; init; }
    public IReadOnlyList<string> Columns { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
    public IReadOnlyList<string> LogLines { get; init; } = [];
    public string? ErrorMessage { get; init; }
    public bool ShouldRefreshSchema { get; init; }
}
