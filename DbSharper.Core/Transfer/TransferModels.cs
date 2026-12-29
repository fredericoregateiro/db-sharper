using DbSharper.Core.Models;

namespace DbSharper.Core.Transfer;

public enum TransferMethod
{
    Auto,
    NativeCli,
    BuiltIn
}

public enum BackupFormat
{
    SqlPlain,
    SqlGzip,
    PostgresCustom,
    SqliteBinary
}

public enum TransferScope
{
    SchemaAndData,
    SchemaOnly,
    DataOnly
}

public enum TargetDatabaseMode
{
    CreateNew,
    UseExisting,
    DropAndRecreate
}

public readonly record struct TableRef(string Schema, string Name)
{
    public string QualifiedDisplayName => string.IsNullOrWhiteSpace(Schema) ? Name : $"{Schema}.{Name}";
}

public sealed class CliToolsConfig
{
    public string? PgDumpPath { get; set; }
    public string? PgRestorePath { get; set; }
    public string? PsqlPath { get; set; }
    public string? MySqlDumpPath { get; set; }
    public string? MySqlClientPath { get; set; }
    public string? SshPath { get; set; }

    public CliToolsConfig Clone() => new()
    {
        PgDumpPath = PgDumpPath,
        PgRestorePath = PgRestorePath,
        PsqlPath = PsqlPath,
        MySqlDumpPath = MySqlDumpPath,
        MySqlClientPath = MySqlClientPath,
        SshPath = SshPath
    };

    public CliToolsConfig Normalize()
    {
        PgDumpPath = NormalizePath(PgDumpPath);
        PgRestorePath = NormalizePath(PgRestorePath);
        PsqlPath = NormalizePath(PsqlPath);
        MySqlDumpPath = NormalizePath(MySqlDumpPath);
        MySqlClientPath = NormalizePath(MySqlClientPath);
        SshPath = NormalizePath(SshPath);
        return this;
    }

    private static string? NormalizePath(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record CliToolStatus(
    string ToolKey,
    string DisplayName,
    bool IsAvailable,
    string? ResolvedPath,
    string? Version,
    bool IsCustomPath);

public sealed class DatabaseBackupRequest
{
    public required ConnectionProfile SourceProfile { get; init; }
    public string? SourcePassword { get; init; }
    public ConnectionSecrets? SourceSecrets { get; init; }
    public required string DatabaseName { get; init; }
    public required string OutputFilePath { get; init; }
    public required BackupFormat Format { get; init; }
    public TransferMethod Method { get; init; } = TransferMethod.Auto;
    public TransferScope Scope { get; init; } = TransferScope.SchemaAndData;
    public IReadOnlyList<TableRef>? SelectedTables { get; init; }
    public bool IncludeDropStatements { get; init; } = true;
    public bool IncludeCreateDatabase { get; init; }
    public bool WrapInTransaction { get; init; } = true;
    public int InsertBatchSize { get; init; } = 250;
    public CliToolsConfig? CliTools { get; init; }

    internal ConnectionSecrets ResolveSourceSecrets() => SourceSecrets is not null
        ? (string.IsNullOrWhiteSpace(SourceSecrets.SshExecutablePath) && !string.IsNullOrWhiteSpace(CliTools?.SshPath)
            ? SourceSecrets with { SshExecutablePath = CliTools.SshPath }
            : SourceSecrets)
        : new ConnectionSecrets(DatabasePassword: SourcePassword, SshExecutablePath: CliTools?.SshPath);
}

public sealed class DatabaseRestoreRequest
{
    public required ConnectionProfile TargetProfile { get; init; }
    public string? TargetPassword { get; init; }
    public ConnectionSecrets? TargetSecrets { get; init; }
    public required string TargetDatabaseName { get; init; }
    public required string InputFilePath { get; init; }
    public BackupFormat? FormatOverride { get; init; }
    public TransferMethod Method { get; init; } = TransferMethod.Auto;
    public TargetDatabaseMode TargetMode { get; init; } = TargetDatabaseMode.CreateNew;
    public bool StopOnError { get; init; } = true;
    public CliToolsConfig? CliTools { get; init; }

    internal ConnectionSecrets ResolveTargetSecrets() => TargetSecrets is not null
        ? (string.IsNullOrWhiteSpace(TargetSecrets.SshExecutablePath) && !string.IsNullOrWhiteSpace(CliTools?.SshPath)
            ? TargetSecrets with { SshExecutablePath = CliTools.SshPath }
            : TargetSecrets)
        : new ConnectionSecrets(DatabasePassword: TargetPassword, SshExecutablePath: CliTools?.SshPath);
}

public sealed class DatabaseCopyRequest
{
    public required ConnectionProfile SourceProfile { get; init; }
    public string? SourcePassword { get; init; }
    public ConnectionSecrets? SourceSecrets { get; init; }
    public required string SourceDatabaseName { get; init; }
    public required ConnectionProfile TargetProfile { get; init; }
    public string? TargetPassword { get; init; }
    public ConnectionSecrets? TargetSecrets { get; init; }
    public required string TargetDatabaseName { get; init; }
    public TransferMethod Method { get; init; } = TransferMethod.Auto;
    public TransferScope Scope { get; init; } = TransferScope.SchemaAndData;
    public TargetDatabaseMode TargetMode { get; init; } = TargetDatabaseMode.CreateNew;
    public IReadOnlyList<TableRef>? SelectedTables { get; init; }
    public bool IncludeDropTableStatements { get; init; } = true;
    public int BatchSize { get; init; } = 500;
    public CliToolsConfig? CliTools { get; init; }
}

public sealed record TransferProgress(
    string Phase,
    string Detail,
    double? Percent = null,
    long? RowsProcessed = null,
    long? BytesProcessed = null,
    string? LogLine = null);

public sealed class TransferResult
{
    public bool Succeeded { get; init; }
    public bool WasCancelled { get; init; }
    public string EngineUsed { get; init; } = string.Empty;
    public TimeSpan Elapsed { get; init; }
    public long TablesProcessed { get; init; }
    public long RowsProcessed { get; init; }
    public long? OutputBytes { get; init; }
    public string? OutputPath { get; init; }
    public string? ErrorMessage { get; init; }
    public List<string> Warnings { get; init; } = [];
}
