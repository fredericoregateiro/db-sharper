using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Microsoft.Data.Sqlite;

namespace DbSharper.Core.Providers;

public sealed class SqliteProvider : IDatabaseProvider
{
    public DatabaseEngine Engine => DatabaseEngine.Sqlite;

    private static string BuildConnectionString(ConnectionProfile profile)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = profile.FilePath,
            Pooling = false,
            Mode = profile.AccessMode == AccessMode.ReadOnly
                ? SqliteOpenMode.ReadOnly
                : SqliteOpenMode.ReadWriteCreate
        };
        return builder.ConnectionString;
    }

    public Task TestConnectionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default) =>
        TestConnectionAsync(profile, secrets?.DatabasePassword, ct);

    [OverloadResolutionPriority(1)]
    public async Task TestConnectionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile.FilePath))
            throw new InvalidOperationException("SQLite database file path is required.");

        await using var conn = new SqliteConnection(BuildConnectionString(profile));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    public Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default) =>
        OpenSessionAsync(profile, secrets?.DatabasePassword, ct);

    [OverloadResolutionPriority(1)]
    public async Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile.FilePath))
            throw new InvalidOperationException("SQLite database file path is required.");

        var conn = new SqliteConnection(BuildConnectionString(profile));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return new SqliteSession(profile, conn);
    }
}

internal sealed class SqliteSession : IDatabaseSession
{
    private readonly SqliteConnection _connection;
    private readonly TableMetadataCache _metadataCache = new();

    public ConnectionProfile Profile { get; }
    public DatabaseEngine EffectiveEngine => DatabaseEngine.Sqlite;
    public string CurrentDatabase => Path.GetFileName(Profile.FilePath);
    public bool SupportsDatabaseSwitching => false;

    public SqliteSession(ConnectionProfile profile, SqliteConnection connection)
    {
        Profile = profile;
        _connection = connection;
    }

    public Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([CurrentDatabase]);

    public Task SwitchDatabaseAsync(string database, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(database) && string.Equals(database.Trim(), CurrentDatabase, StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        throw new NotSupportedException("SQLite connections are bound to a single database file.");
    }

    public async Task<DatabaseSchema> LoadSchemaAsync(CancellationToken ct = default)
    {
        _metadataCache.Clear();
        var tables = new List<TableInfo>();

        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT name, type
                FROM sqlite_master
                WHERE type IN ('table', 'view')
                  AND name NOT LIKE 'sqlite_%'
                ORDER BY type, name;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                var type = reader.GetString(1);
                tables.Add(new TableInfo
                {
                    Schema = "main",
                    Name = name,
                    IsView = type.Equals("view", StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        foreach (var table in tables)
        {
            var quotedTable = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, table.Name);

            // Columns
            await using (var colCmd = _connection.CreateCommand())
            {
                colCmd.CommandText = $"PRAGMA table_info({quotedTable});";
                await using var r = await colCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    table.Columns.Add(new ColumnInfo
                    {
                        OrdinalPosition = r.GetInt32(0),
                        Name = r.GetString(1),
                        DataType = r.IsDBNull(2) ? "ANY" : r.GetString(2),
                        IsNullable = r.GetInt32(3) == 0,
                        DefaultValue = r.IsDBNull(4) ? null : r.GetValue(4)?.ToString(),
                        IsPrimaryKey = r.GetInt32(5) > 0
                    });
                }
            }

            if (!table.IsView)
            {
                // Indexes
                var indexNames = new List<(string Name, bool IsUnique, string Origin)>();
                await using (var idxCmd = _connection.CreateCommand())
                {
                    idxCmd.CommandText = $"PRAGMA index_list({quotedTable});";
                    await using var r = await idxCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        indexNames.Add((
                            r.GetString(1),
                            r.GetInt32(2) != 0,
                            r.IsDBNull(3) ? "" : r.GetString(3)));
                    }
                }

                foreach (var idx in indexNames)
                {
                    var cols = new List<string>();
                    await using var idxInfoCmd = _connection.CreateCommand();
                    idxInfoCmd.CommandText = $"PRAGMA index_info({SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, idx.Name)});";
                    await using var r = await idxInfoCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (!r.IsDBNull(2))
                            cols.Add(r.GetString(2));
                    }

                    table.Indexes.Add(new IndexInfo
                    {
                        Name = idx.Name,
                        IsUnique = idx.IsUnique,
                        IsPrimary = idx.Origin.Equals("pk", StringComparison.OrdinalIgnoreCase),
                        Columns = cols
                    });
                }

                // Foreign Keys
                await using (var fkCmd = _connection.CreateCommand())
                {
                    fkCmd.CommandText = $"PRAGMA foreign_key_list({quotedTable});";
                    await using var r = await fkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var id = r.GetInt32(0);
                        var refTable = r.GetString(2);
                        var fromCol = r.GetString(3);
                        var toCol = r.IsDBNull(4) ? string.Empty : r.GetString(4);
                        table.ForeignKeys.Add(new ForeignKeyInfo
                        {
                            Name = $"fk_{table.Name}_{id}_{fromCol}",
                            Column = fromCol,
                            ReferencedSchema = "main",
                            ReferencedTable = refTable,
                            ReferencedColumn = toCol
                        });
                    }
                }
            }
        }

        var triggers = new List<TriggerInfo>();
        await using (var trigCmd = _connection.CreateCommand())
        {
            trigCmd.CommandText = """
                SELECT name, tbl_name, sql
                FROM sqlite_master
                WHERE type = 'trigger'
                  AND name NOT LIKE 'sqlite_%'
                ORDER BY name;
                """;
            await using var r = await trigCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var trigName = r.GetString(0);
                var tableName = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                var trigSql = r.IsDBNull(2) ? null : r.GetString(2);
                var (timing, ev) = SqlDdlHelper.ParseSqliteTriggerSummary(trigSql);
                triggers.Add(new TriggerInfo
                {
                    Schema = "main",
                    Name = trigName,
                    TableName = tableName,
                    Timing = timing,
                    Event = ev
                });
            }
        }

        var schema = new DatabaseSchema
        {
            DatabaseName = Path.GetFileName(Profile.FilePath),
            Schemas =
            [
                new SchemaGroup
                {
                    Name = "main",
                    Tables = tables,
                    Triggers = triggers
                }
            ]
        };
        _metadataCache.PopulateFromSchema(schema);
        return schema;
    }

    public async Task<string> GetObjectDdlAsync(SchemaObjectRef target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        switch (target.Kind)
        {
            case SchemaObjectKind.Table:
            {
                string? tableSql = null;
                await using (var cmd = _connection.CreateCommand())
                {
                    cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
                    cmd.Parameters.AddWithValue("$name", target.Name);
                    var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    tableSql = scalar as string;
                }

                if (string.IsNullOrWhiteSpace(tableSql))
                    throw new InvalidOperationException($"Table '{target.Name}' definition not found.");

                var indexSqls = new List<string>();
                await using (var idxCmd = _connection.CreateCommand())
                {
                    idxCmd.CommandText = """
                        SELECT sql
                        FROM sqlite_master
                        WHERE type = 'index'
                          AND tbl_name = $name
                          AND sql IS NOT NULL
                        ORDER BY name;
                        """;
                    idxCmd.Parameters.AddWithValue("$name", target.Name);
                    await using var r = await idxCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (!r.IsDBNull(0))
                            indexSqls.Add(r.GetString(0));
                    }
                }

                return SqlDdlHelper.CombineTableDdlWithIndexes(tableSql, indexSqls);
            }

            case SchemaObjectKind.View:
            {
                await using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'view' AND name = $name LIMIT 1;";
                cmd.Parameters.AddWithValue("$name", target.Name);
                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                var viewSql = scalar as string;
                if (string.IsNullOrWhiteSpace(viewSql))
                    throw new InvalidOperationException($"View '{target.Name}' definition not found.");

                return SqlDdlHelper.EnsureTrailingSemicolon(viewSql);
            }

            case SchemaObjectKind.Trigger:
            {
                await using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = $name LIMIT 1;";
                cmd.Parameters.AddWithValue("$name", target.Name);
                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                var trigSql = scalar as string;
                if (string.IsNullOrWhiteSpace(trigSql))
                    throw new InvalidOperationException($"Trigger '{target.Name}' definition not found.");

                return SqlDdlHelper.EnsureTrailingSemicolon(trigSql);
            }

            default:
                throw new NotSupportedException($"SQLite does not support DDL lookup for {target.Kind}.");
        }
    }

    public async Task<QueryResult> ExecuteQueryAsync(string sql, int maxRows = 500, CancellationToken ct = default)
    {
        var analysis = SqlEditableTargetAnalyzer.Analyze(sql);
        EditableTableMetadata metadata = analysis.IsCandidate && !string.IsNullOrWhiteSpace(analysis.Table)
            ? await ResolveEditableMetadataAsync(analysis.Schema, analysis.Table, analysis, ct).ConfigureAwait(false)
            : new EditableTableMetadata { ReadOnlyReason = analysis.ReadOnlyReason };

        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        var result = await DbReaderHelper.ReadResultAsync(cmd, sql, maxRows, ct, metadata).ConfigureAwait(false);
        if (result.IsSuccess && SqlSafetyAnalyzer.Classify(sql) == SqlDangerLevel.Destructive)
            _metadataCache.Clear();
        return result;
    }

    public async Task<QueryResult> BrowseTableAsync(
        string? schema,
        string table,
        int limit,
        int offset,
        string? sortColumn = null,
        bool sortDescending = false,
        string? whereFilter = null,
        CancellationToken ct = default)
    {
        var quotedTable = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, table);
        var metadata = await ResolveEditableMetadataAsync(schema, table, analysis: null, ct).ConfigureAwait(false);

        var whereClause = string.IsNullOrWhiteSpace(whereFilter) ? string.Empty : $" WHERE {whereFilter}";
        var orderClause = string.IsNullOrWhiteSpace(sortColumn)
            ? string.Empty
            : $" ORDER BY {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, sortColumn)} {(sortDescending ? "DESC" : "ASC")}";

        long? totalCount = null;
        try
        {
            await using var countCmd = _connection.CreateCommand();
            countCmd.CommandText = $"SELECT COUNT(*) FROM {quotedTable}{whereClause};";
            var scalar = await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (scalar is not null && scalar != DBNull.Value)
                totalCount = Convert.ToInt64(scalar);
        }
        catch
        {
            // Ignore count failures if filter has syntax issues; main query will report it
        }

        var sql = $"SELECT * FROM {quotedTable}{whereClause}{orderClause} LIMIT {limit} OFFSET {offset};";
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;

        return await DbReaderHelper.ReadResultAsync(
            cmd,
            sql,
            limit,
            ct,
            metadata,
            totalRowCount: totalCount,
            limit: limit,
            offset: offset).ConfigureAwait(false);
    }

    private async Task<EditableTableMetadata> ResolveEditableMetadataAsync(
        string? schema,
        string table,
        EditableTargetAnalysis? analysis,
        CancellationToken ct)
    {
        var effectiveSchema = string.IsNullOrWhiteSpace(schema) ? "main" : schema;
        if (_metadataCache.TryGet(effectiveSchema, table, out var cached) && cached is not null)
            return cached.ToEditableMetadata(analysis);

        try
        {
            string? objectType = null;
            string? canonicalName = null;

            await using (var objCmd = _connection.CreateCommand())
            {
                objCmd.CommandText = """
                    SELECT type, name
                    FROM sqlite_master
                    WHERE lower(name) = lower($name)
                      AND type IN ('table', 'view')
                    LIMIT 1;
                    """;
                objCmd.Parameters.AddWithValue("$name", table);
                await using var r = await objCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    objectType = r.GetString(0);
                    canonicalName = r.GetString(1);
                }
            }

            if (string.IsNullOrWhiteSpace(canonicalName))
            {
                return new EditableTableMetadata
                {
                    Analysis = analysis,
                    ReadOnlyReason = $"Table '{table}' not found."
                };
            }

            if (string.Equals(objectType, "view", StringComparison.OrdinalIgnoreCase))
            {
                var viewMeta = new CachedTableMeta
                {
                    CanonicalSchema = effectiveSchema,
                    CanonicalTable = canonicalName,
                    IsView = true
                };
                _metadataCache.Set(effectiveSchema, table, viewMeta);
                return viewMeta.ToEditableMetadata(analysis);
            }

            var tableCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var quotedTable = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.Sqlite, canonicalName);

            await using (var infoCmd = _connection.CreateCommand())
            {
                infoCmd.CommandText = $"PRAGMA table_info({quotedTable});";
                await using var r = await infoCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    var colName = r.GetString(1);
                    tableCols.Add(colName);
                    if (r.GetInt32(5) > 0)
                        pkNames.Add(colName);
                }
            }

            var cachedMeta = new CachedTableMeta
            {
                CanonicalSchema = effectiveSchema,
                CanonicalTable = canonicalName,
                IsView = false,
                TableColumnNames = tableCols,
                PrimaryKeyColumnNames = pkNames
            };
            _metadataCache.Set(effectiveSchema, table, cachedMeta);
            return cachedMeta.ToEditableMetadata(analysis);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new EditableTableMetadata
            {
                Analysis = analysis,
                ReadOnlyReason = $"Unable to resolve table metadata: {ex.Message}"
            };
        }
    }

    public async Task<int> ExecuteNonQueryBatchAsync(IReadOnlyList<string> statements, CancellationToken ct = default)
    {
        await using var tx = await _connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            int totalAffected = 0;
            foreach (var stmt in statements)
            {
                await using var cmd = _connection.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = stmt;
                var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (affected > 0)
                    totalAffected += affected;
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
            _metadataCache.Clear();
            return totalAffected;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ExecutionPlanResult> ExplainAsync(string sql, bool analyze = false, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var explainSql = $"EXPLAIN QUERY PLAN {sql}";
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = explainSql;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

            var nodesById = new Dictionary<int, ExecutionPlanNode>();
            var roots = new List<ExecutionPlanNode>();
            var raw = new StringBuilder();

            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                int id = reader.GetInt32(0);
                int parent = reader.GetInt32(1);
                string detail = reader.GetString(3);
                raw.AppendLine($"{id}|{parent}|{detail}");

                var node = new ExecutionPlanNode
                {
                    NodeType = ClassifySqlitePlanDetail(detail),
                    Detail = detail
                };
                nodesById[id] = node;

                if (parent != 0 && nodesById.TryGetValue(parent, out var parentNode))
                    parentNode.Children.Add(node);
                else
                    roots.Add(node);
            }

            sw.Stop();
            return new ExecutionPlanResult
            {
                IsAnalyzed = false, // SQLite EXPLAIN QUERY PLAN does not execute rows
                Elapsed = sw.Elapsed,
                ExecutedSql = explainSql,
                RawPlanText = raw.ToString(),
                Roots = roots
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new ExecutionPlanResult
            {
                Elapsed = sw.Elapsed,
                ExecutedSql = explainSql,
                ErrorMessage = ex.Message
            };
        }
    }

    private static string ClassifySqlitePlanDetail(string detail)
    {
        if (detail.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase)) return "SCAN";
        if (detail.StartsWith("SEARCH ", StringComparison.OrdinalIgnoreCase)) return "INDEX SEARCH";
        if (detail.Contains("USE TEMP B-TREE", StringComparison.OrdinalIgnoreCase)) return "TEMP B-TREE";
        return detail;
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
