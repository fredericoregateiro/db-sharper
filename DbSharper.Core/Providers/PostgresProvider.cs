using System.Diagnostics;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Npgsql;

namespace DbSharper.Core.Providers;

public sealed class PostgresProvider : IDatabaseProvider
{
    public DatabaseEngine Engine => DatabaseEngine.PostgreSql;

    internal static string BuildConnectionString(ConnectionProfile profile, string? password, string? databaseOverride = null)
    {
        var db = !string.IsNullOrWhiteSpace(databaseOverride)
            ? databaseOverride.Trim()
            : (!string.IsNullOrWhiteSpace(profile.Database) ? profile.Database.Trim() : "postgres");

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host,
            Port = profile.Port > 0 ? profile.Port : 5432,
            Database = db,
            Username = profile.Username,
            Password = password ?? string.Empty,
            SslMode = profile.UseSsl ? SslMode.Require : SslMode.Prefer,
            Pooling = false,
            Timeout = 15,
            CommandTimeout = 60
        };

        if (!string.IsNullOrWhiteSpace(profile.AdditionalParameters))
            return $"{builder.ConnectionString};{profile.AdditionalParameters.Trim(';')}";

        return builder.ConnectionString;
    }

    public async Task TestConnectionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(BuildConnectionString(profile, passwordOverride));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    public async Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(BuildConnectionString(profile, passwordOverride));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return new PostgresSession(profile, passwordOverride, conn);
    }
}

internal sealed class PostgresSession : IDatabaseSession
{
    private NpgsqlConnection _connection;
    private readonly string? _password;
    private readonly TableMetadataCache _metadataCache = new();
    private string? _cachedCurrentSchema;

    public ConnectionProfile Profile { get; }
    public DatabaseEngine EffectiveEngine => DatabaseEngine.PostgreSql;
    public string CurrentDatabase { get; private set; }
    public bool SupportsDatabaseSwitching => true;

    public PostgresSession(ConnectionProfile profile, string? password, NpgsqlConnection connection)
    {
        Profile = profile;
        _password = password;
        _connection = connection;
        CurrentDatabase = !string.IsNullOrWhiteSpace(connection.Database)
            ? connection.Database
            : (!string.IsNullOrWhiteSpace(profile.Database) ? profile.Database.Trim() : "postgres");
    }

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken ct = default)
    {
        var names = new List<string>();
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT datname
            FROM pg_database
            WHERE datistemplate = false
              AND datallowconn = true
            ORDER BY datname;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
                names.Add(reader.GetString(0));
        }

        return names;
    }

    public async Task SwitchDatabaseAsync(string database, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(database))
            throw new ArgumentException("Database name cannot be empty.", nameof(database));

        var target = database.Trim();
        var newConn = new NpgsqlConnection(PostgresProvider.BuildConnectionString(Profile, _password, target));
        await newConn.OpenAsync(ct).ConfigureAwait(false);

        var oldConn = _connection;
        _connection = newConn;
        CurrentDatabase = !string.IsNullOrWhiteSpace(newConn.Database) ? newConn.Database : target;
        _metadataCache.Clear();
        _cachedCurrentSchema = null;
        await oldConn.DisposeAsync().ConfigureAwait(false);
    }

    public async Task<DatabaseSchema> LoadSchemaAsync(CancellationToken ct = default)
    {
        _metadataCache.Clear();
        _cachedCurrentSchema = null;
        var schemaGroups = new Dictionary<string, SchemaGroup>(StringComparer.OrdinalIgnoreCase);
        var tableLookup = new Dictionary<(string Schema, string Table), TableInfo>();

        // 1. Tables & views with estimated row count from pg_class
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    n.nspname AS schema_name,
                    c.relname AS table_name,
                    c.relkind = 'v' OR c.relkind = 'm' AS is_view,
                    CASE WHEN c.reltuples >= 0 THEN c.reltuples::bigint ELSE NULL END AS est_rows
                FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p', 'v', 'm')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg_toast%'
                ORDER BY n.nspname, c.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var tName = r.GetString(1);
                var isView = r.GetBoolean(2);
                long? est = r.IsDBNull(3) ? null : r.GetInt64(3);

                if (!schemaGroups.TryGetValue(sName, out var group))
                {
                    group = new SchemaGroup { Name = sName };
                    schemaGroups[sName] = group;
                }

                var tbl = new TableInfo
                {
                    Schema = sName,
                    Name = tName,
                    IsView = isView,
                    EstimatedRowCount = est
                };
                group.Tables.Add(tbl);
                tableLookup[(sName, tName)] = tbl;
            }
        }

        // 2. Primary keys
        var pkColumns = new HashSet<(string Schema, string Table, string Column)>();
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT kcu.table_schema, kcu.table_name, kcu.column_name
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON tc.constraint_name = kcu.constraint_name
                 AND tc.table_schema = kcu.table_schema
                WHERE tc.constraint_type = 'PRIMARY KEY'
                  AND tc.table_schema NOT IN ('pg_catalog', 'information_schema');
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                pkColumns.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        }

        // 3. Columns
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT table_schema, table_name, column_name, data_type, is_nullable, column_default, ordinal_position
                FROM information_schema.columns
                WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
                ORDER BY table_schema, table_name, ordinal_position;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var s = r.GetString(0);
                var t = r.GetString(1);
                if (!tableLookup.TryGetValue((s, t), out var tbl))
                    continue;

                var cName = r.GetString(2);
                tbl.Columns.Add(new ColumnInfo
                {
                    Name = cName,
                    DataType = r.GetString(3),
                    IsNullable = r.GetString(4).Equals("YES", StringComparison.OrdinalIgnoreCase),
                    DefaultValue = r.IsDBNull(5) ? null : r.GetString(5),
                    OrdinalPosition = r.GetInt32(6),
                    IsPrimaryKey = pkColumns.Contains((s, t, cName))
                });
            }
        }

        // 4. Foreign keys
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    tc.table_schema,
                    tc.table_name,
                    tc.constraint_name,
                    kcu.column_name,
                    ccu.table_schema AS ref_schema,
                    ccu.table_name AS ref_table,
                    ccu.column_name AS ref_column
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON tc.constraint_name = kcu.constraint_name
                 AND tc.table_schema = kcu.table_schema
                JOIN information_schema.constraint_column_usage ccu
                  ON ccu.constraint_name = tc.constraint_name
                 AND ccu.constraint_schema = tc.constraint_schema
                WHERE tc.constraint_type = 'FOREIGN KEY'
                  AND tc.table_schema NOT IN ('pg_catalog', 'information_schema');
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!tableLookup.TryGetValue((r.GetString(0), r.GetString(1)), out var tbl))
                    continue;

                tbl.ForeignKeys.Add(new ForeignKeyInfo
                {
                    Name = r.GetString(2),
                    Column = r.GetString(3),
                    ReferencedSchema = r.GetString(4),
                    ReferencedTable = r.GetString(5),
                    ReferencedColumn = r.GetString(6)
                });
            }
        }

        // 5. Indexes
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    ns.nspname AS schema_name,
                    t.relname AS table_name,
                    i.relname AS index_name,
                    ix.indisunique,
                    ix.indisprimary,
                    array_to_string(array_agg(a.attname ORDER BY x.ord), ',') AS cols
                FROM pg_index ix
                JOIN pg_class t ON t.oid = ix.indrelid
                JOIN pg_class i ON i.oid = ix.indexrelid
                JOIN pg_namespace ns ON ns.oid = t.relnamespace
                JOIN unnest(ix.indkey) WITH ORDINALITY AS x(attnum, ord) ON true
                JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = x.attnum
                WHERE ns.nspname NOT IN ('pg_catalog', 'information_schema')
                GROUP BY ns.nspname, t.relname, i.relname, ix.indisunique, ix.indisprimary
                ORDER BY ns.nspname, t.relname, i.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!tableLookup.TryGetValue((r.GetString(0), r.GetString(1)), out var tbl))
                    continue;

                var cols = r.IsDBNull(5)
                    ? []
                    : r.GetString(5).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

                tbl.Indexes.Add(new IndexInfo
                {
                    Name = r.GetString(2),
                    IsUnique = r.GetBoolean(3),
                    IsPrimary = r.GetBoolean(4),
                    Columns = cols
                });
            }
        }

        var schema = new DatabaseSchema
        {
            DatabaseName = CurrentDatabase,
            Schemas = schemaGroups.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList()
        };
        _metadataCache.PopulateFromSchema(schema);
        return schema;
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
        {
            _metadataCache.Clear();
            _cachedCurrentSchema = null;
        }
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
        var effectiveSchema = string.IsNullOrWhiteSpace(schema) ? "public" : schema;
        var tableRef = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, effectiveSchema, table);
        var metadata = await ResolveEditableMetadataAsync(effectiveSchema, table, analysis: null, ct).ConfigureAwait(false);

        var whereClause = string.IsNullOrWhiteSpace(whereFilter) ? string.Empty : $" WHERE {whereFilter}";
        var orderClause = string.IsNullOrWhiteSpace(sortColumn)
            ? string.Empty
            : $" ORDER BY {SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, sortColumn)} {(sortDescending ? "DESC" : "ASC")}";

        long? totalCount = null;
        try
        {
            await using var countCmd = _connection.CreateCommand();
            countCmd.CommandText = $"SELECT COUNT(*) FROM {tableRef}{whereClause};";
            var scalar = await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (scalar is not null && scalar != DBNull.Value)
                totalCount = Convert.ToInt64(scalar);
        }
        catch { }

        var sql = $"SELECT * FROM {tableRef}{whereClause}{orderClause} LIMIT {limit} OFFSET {offset};";
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;

        return await DbReaderHelper.ReadResultAsync(
            cmd, sql, limit, ct,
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
        try
        {
            var effectiveSchema = schema;
            if (string.IsNullOrWhiteSpace(effectiveSchema))
            {
                if (!string.IsNullOrWhiteSpace(_cachedCurrentSchema))
                {
                    effectiveSchema = _cachedCurrentSchema;
                }
                else
                {
                    await using var schemaCmd = _connection.CreateCommand();
                    schemaCmd.CommandText = "SELECT current_schema();";
                    var scalar = await schemaCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    effectiveSchema = scalar as string;
                    if (string.IsNullOrWhiteSpace(effectiveSchema))
                        effectiveSchema = "public";
                    _cachedCurrentSchema = effectiveSchema;
                }
            }

            if (_metadataCache.TryGet(effectiveSchema, table, out var cached) && cached is not null)
                return cached.ToEditableMetadata(analysis);

            string? canonicalSchema = null;
            string? canonicalTable = null;
            string? tableType = null;

            await using (var tblCmd = _connection.CreateCommand())
            {
                tblCmd.CommandText = """
                    SELECT table_schema, table_name, table_type
                    FROM information_schema.tables
                    WHERE lower(table_schema) = lower(@s)
                      AND lower(table_name) = lower(@t)
                    ORDER BY CASE WHEN table_schema = @s AND table_name = @t THEN 0 ELSE 1 END
                    LIMIT 1;
                    """;
                tblCmd.Parameters.AddWithValue("s", effectiveSchema);
                tblCmd.Parameters.AddWithValue("t", table);
                await using var r = await tblCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    canonicalSchema = r.GetString(0);
                    canonicalTable = r.GetString(1);
                    tableType = r.GetString(2);
                }
            }

            if (string.IsNullOrWhiteSpace(canonicalSchema) || string.IsNullOrWhiteSpace(canonicalTable))
            {
                return new EditableTableMetadata
                {
                    Analysis = analysis,
                    ReadOnlyReason = $"Table '{table}' not found in schema '{effectiveSchema}'."
                };
            }

            if (!string.Equals(tableType, "BASE TABLE", StringComparison.OrdinalIgnoreCase))
            {
                var viewMeta = new CachedTableMeta
                {
                    CanonicalSchema = canonicalSchema,
                    CanonicalTable = canonicalTable,
                    IsView = true
                };
                _metadataCache.Set(effectiveSchema, table, viewMeta);
                return viewMeta.ToEditableMetadata(analysis);
            }

            var tableCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var colCmd = _connection.CreateCommand())
            {
                colCmd.CommandText = """
                    SELECT column_name
                    FROM information_schema.columns
                    WHERE table_schema = @s
                      AND table_name = @t;
                    """;
                colCmd.Parameters.AddWithValue("s", canonicalSchema);
                colCmd.Parameters.AddWithValue("t", canonicalTable);
                await using var r = await colCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    tableCols.Add(r.GetString(0));
            }

            var pkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var pkCmd = _connection.CreateCommand())
            {
                pkCmd.CommandText = """
                    SELECT kcu.column_name
                    FROM information_schema.table_constraints tc
                    JOIN information_schema.key_column_usage kcu
                      ON tc.constraint_name = kcu.constraint_name
                     AND tc.table_schema = kcu.table_schema
                    WHERE tc.constraint_type = 'PRIMARY KEY'
                      AND tc.table_schema = @s
                      AND tc.table_name = @t;
                    """;
                pkCmd.Parameters.AddWithValue("s", canonicalSchema);
                pkCmd.Parameters.AddWithValue("t", canonicalTable);
                await using var r = await pkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    pkNames.Add(r.GetString(0));
            }

            var cachedMeta = new CachedTableMeta
            {
                CanonicalSchema = canonicalSchema,
                CanonicalTable = canonicalTable,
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
                cmd.Transaction = tx;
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
        var explainSql = analyze
            ? $"EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) {sql}"
            : $"EXPLAIN (FORMAT JSON) {sql}";

        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = explainSql;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var sb = new StringBuilder();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                sb.AppendLine(reader.GetString(0));

            var rawJson = sb.ToString();
            var roots = ExecutionPlanJsonParser.ParsePostgresJson(rawJson);
            sw.Stop();
            return new ExecutionPlanResult
            {
                IsAnalyzed = analyze,
                Elapsed = sw.Elapsed,
                ExecutedSql = explainSql,
                RawPlanText = rawJson,
                Roots = roots
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new ExecutionPlanResult
            {
                IsAnalyzed = analyze,
                Elapsed = sw.Elapsed,
                ExecutedSql = explainSql,
                ErrorMessage = ex.Message
            };
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
