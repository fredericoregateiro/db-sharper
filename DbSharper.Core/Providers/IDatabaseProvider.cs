using System.Runtime.CompilerServices;
using DbSharper.Core.Models;

namespace DbSharper.Core.Providers;

public interface IDatabaseProvider
{
    DatabaseEngine Engine { get; }

    [OverloadResolutionPriority(1)]
    Task TestConnectionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default);

    [OverloadResolutionPriority(1)]
    Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default);

    Task TestConnectionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default) =>
        TestConnectionAsync(profile, secrets?.DatabasePassword, ct);

    Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default) =>
        OpenSessionAsync(profile, secrets?.DatabasePassword, ct);
}

public interface IDatabaseSession : IAsyncDisposable
{
    ConnectionProfile Profile { get; }
    DatabaseEngine EffectiveEngine { get; }
    string CurrentDatabase { get; }
    bool SupportsDatabaseSwitching { get; }
    Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken ct = default);
    Task SwitchDatabaseAsync(string database, CancellationToken ct = default);
    Task<DatabaseSchema> LoadSchemaAsync(CancellationToken ct = default);
    Task<string> GetObjectDdlAsync(SchemaObjectRef target, CancellationToken ct = default);

    Task<QueryResult> ExecuteQueryAsync(
        string sql,
        int maxRows = 500,
        CancellationToken ct = default);

    Task<QueryResult> BrowseTableAsync(
        string? schema,
        string table,
        int limit,
        int offset,
        string? sortColumn = null,
        bool sortDescending = false,
        string? whereFilter = null,
        CancellationToken ct = default);

    Task<int> ExecuteNonQueryBatchAsync(
        IReadOnlyList<string> statements,
        CancellationToken ct = default);

    Task<ExecutionPlanResult> ExplainAsync(
        string sql,
        bool analyze = false,
        CancellationToken ct = default);
}
