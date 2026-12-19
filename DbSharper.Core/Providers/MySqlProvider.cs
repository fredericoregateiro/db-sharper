using System.Data;
using System.Diagnostics;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using MySqlConnector;

namespace DbSharper.Core.Providers;

public sealed class MySqlProvider(DatabaseEngine engine = DatabaseEngine.MySql) : IDatabaseProvider
{
    public DatabaseEngine Engine { get; } = engine;

    internal static string BuildConnectionString(ConnectionProfile profile, string? password, string? databaseOverride = null)
    {
        var db = (databaseOverride ?? profile.Database)?.Trim() ?? string.Empty;
        var builder = new MySqlConnectionStringBuilder
        {
            Server = string.IsNullOrWhiteSpace(profile.Host) ? "localhost" : profile.Host,
            Port = (uint)(profile.Port > 0 ? profile.Port : 3306),
            Database = db,
            UserID = profile.Username,
            Password = password ?? string.Empty,
            SslMode = profile.UseSsl ? MySqlSslMode.Required : MySqlSslMode.Preferred,
            AllowPublicKeyRetrieval = true,
            Pooling = false,
            ConnectionTimeout = 15,
            DefaultCommandTimeout = 60,
            GuidFormat = MySqlGuidFormat.None,
            AllowZeroDateTime = true
        };

        if (!string.IsNullOrWhiteSpace(profile.AdditionalParameters))
            return $"{builder.ConnectionString};{profile.AdditionalParameters.Trim(';')}";

        return builder.ConnectionString;
    }

    public static IReadOnlyList<string> OrderAndFilterDatabases(IEnumerable<string> rawDatabases, string? currentDatabase)
    {
        var current = currentDatabase?.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userDbs = new List<string>();
        var systemDbs = new List<string>();

        void AddCandidate(string? rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return;

            var name = rawName.Trim();
            if (!seen.Add(name))
                return;

            bool isCurrent = !string.IsNullOrWhiteSpace(current)
                && name.Equals(current, StringComparison.OrdinalIgnoreCase);

            if (!isCurrent && (name.Equals("information_schema", StringComparison.OrdinalIgnoreCase)
                || name.Equals("performance_schema", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            if (name.Equals("mysql", StringComparison.OrdinalIgnoreCase)
                || name.Equals("sys", StringComparison.OrdinalIgnoreCase))
            {
                systemDbs.Add(name);
            }
            else
            {
                userDbs.Add(name);
            }
        }

        foreach (var db in rawDatabases)
            AddCandidate(db);

        if (!string.IsNullOrWhiteSpace(current))
            AddCandidate(current);

        userDbs.Sort(StringComparer.OrdinalIgnoreCase);
        systemDbs.Sort(StringComparer.OrdinalIgnoreCase);

        userDbs.AddRange(systemDbs);
        return userDbs;
    }

    public async Task TestConnectionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        await using var conn = new MySqlConnection(BuildConnectionString(profile, passwordOverride));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    public async Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default)
    {
        var conn = new MySqlConnection(BuildConnectionString(profile, passwordOverride));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return new MySqlSession(profile, passwordOverride, conn);
    }
}

internal sealed class MySqlSession : IDatabaseSession
{
    private MySqlConnection _connection;
    private readonly string? _password;
    private readonly TableMetadataCache _metadataCache = new();

    public ConnectionProfile Profile { get; }
    public string CurrentDatabase { get; private set; }
    public DatabaseEngine EffectiveEngine =>
        Profile.Engine == DatabaseEngine.MariaDb
        || _connection.ServerVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
            ? DatabaseEngine.MariaDb
            : DatabaseEngine.MySql;
    public bool SupportsDatabaseSwitching => true;

    public MySqlSession(ConnectionProfile profile, string? password, MySqlConnection connection)
    {
        Profile = profile;
        _password = password;
        _connection = connection;
        CurrentDatabase = !string.IsNullOrWhiteSpace(connection.Database)
            ? connection.Database
            : profile.Database.Trim();
    }

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (_connection.State == ConnectionState.Open)
            return;

        await _connection.DisposeAsync().ConfigureAwait(false);
        var conn = new MySqlConnection(MySqlProvider.BuildConnectionString(Profile, _password, CurrentDatabase));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        _connection = conn;
    }

    public async Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken ct = default)
    {
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        var names = new List<string>();
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SHOW DATABASES;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
                names.Add(reader.GetString(0));
        }

        return MySqlProvider.OrderAndFilterDatabases(names, CurrentDatabase);
    }

    public async Task SwitchDatabaseAsync(string database, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(database))
            throw new ArgumentException("Database name cannot be empty.", nameof(database));

        var target = database.Trim();
        if (_connection.State == ConnectionState.Open)
        {
            await _connection.ChangeDatabaseAsync(target, ct).ConfigureAwait(false);
        }
        else
        {
            var newConn = new MySqlConnection(MySqlProvider.BuildConnectionString(Profile, _password, target));
            await newConn.OpenAsync(ct).ConfigureAwait(false);
            var oldConn = _connection;
            _connection = newConn;
            await oldConn.DisposeAsync().ConfigureAwait(false);
        }

        CurrentDatabase = !string.IsNullOrWhiteSpace(_connection.Database) ? _connection.Database : target;
        _metadataCache.Clear();
    }

    public async Task<DatabaseSchema> LoadSchemaAsync(CancellationToken ct = default)
    {
        _metadataCache.Clear();
        if (string.IsNullOrWhiteSpace(CurrentDatabase))
        {
            return new DatabaseSchema
            {
                DatabaseName = string.Empty,
                Schemas = []
            };
        }

        await EnsureOpenAsync(ct).ConfigureAwait(false);

        var schemaGroups = new Dictionary<string, SchemaGroup>(StringComparer.OrdinalIgnoreCase);
        var tableLookup = new Dictionary<(string Schema, string Table), TableInfo>();
        const string dbFilter = "TABLE_SCHEMA = @db";

        // 1. Tables & views
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE, TABLE_ROWS
                FROM information_schema.TABLES
                WHERE {dbFilter}
                ORDER BY TABLE_SCHEMA, TABLE_NAME;
                """;
            cmd.Parameters.AddWithValue("@db", CurrentDatabase);

            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.IsDBNull(0) ? CurrentDatabase : r.GetString(0);
                var tName = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                if (string.IsNullOrEmpty(tName))
                    continue;

                var tableType = r.IsDBNull(2) ? string.Empty : r.GetString(2);
                var isView = tableType.Contains("VIEW", StringComparison.OrdinalIgnoreCase);
                long? rows = r.IsDBNull(3) ? null : Convert.ToInt64(r.GetValue(3));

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
                    EstimatedRowCount = rows
                };
                group.Tables.Add(tbl);
                tableLookup[(sName, tName)] = tbl;
            }
        }

        // 2. Columns
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, ORDINAL_POSITION, COLUMN_KEY
                FROM information_schema.COLUMNS
                WHERE {dbFilter}
                ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION;
                """;
            cmd.Parameters.AddWithValue("@db", CurrentDatabase);

            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var s = r.IsDBNull(0) ? CurrentDatabase : r.GetString(0);
                var t = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                if (!tableLookup.TryGetValue((s, t), out var tbl) || r.IsDBNull(2))
                    continue;

                tbl.Columns.Add(new ColumnInfo
                {
                    Name = r.GetString(2),
                    DataType = r.IsDBNull(3) ? string.Empty : r.GetString(3),
                    IsNullable = !r.IsDBNull(4) && r.GetString(4).Equals("YES", StringComparison.OrdinalIgnoreCase),
                    DefaultValue = r.IsDBNull(5) ? null : r.GetValue(5)?.ToString(),
                    OrdinalPosition = r.IsDBNull(6) ? 0 : Convert.ToInt32(r.GetValue(6)),
                    IsPrimaryKey = !r.IsDBNull(7) && r.GetString(7).Equals("PRI", StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        // 3. Foreign keys
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT TABLE_SCHEMA, TABLE_NAME, CONSTRAINT_NAME, COLUMN_NAME, REFERENCED_TABLE_SCHEMA, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME
                FROM information_schema.KEY_COLUMN_USAGE
                WHERE {dbFilter}
                  AND REFERENCED_TABLE_NAME IS NOT NULL
                ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION;
                """;
            cmd.Parameters.AddWithValue("@db", CurrentDatabase);

            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var s = r.IsDBNull(0) ? CurrentDatabase : r.GetString(0);
                var t = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                if (!tableLookup.TryGetValue((s, t), out var tbl) || r.IsDBNull(3) || r.IsDBNull(5))
                    continue;

                tbl.ForeignKeys.Add(new ForeignKeyInfo
                {
                    Name = r.IsDBNull(2) ? string.Empty : r.GetString(2),
                    Column = r.GetString(3),
                    ReferencedSchema = r.IsDBNull(4) ? string.Empty : r.GetString(4),
                    ReferencedTable = r.GetString(5),
                    ReferencedColumn = r.IsDBNull(6) ? string.Empty : r.GetString(6)
                });
            }
        }

        // 4. Indexes
        await using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, NON_UNIQUE, COLUMN_NAME
                FROM information_schema.STATISTICS
                WHERE {dbFilter}
                ORDER BY TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX;
                """;
            cmd.Parameters.AddWithValue("@db", CurrentDatabase);

            var indexMap = new Dictionary<(string Schema, string Table, string Index), IndexInfo>();
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var s = r.IsDBNull(0) ? CurrentDatabase : r.GetString(0);
                var t = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                if (!tableLookup.TryGetValue((s, t), out var tbl) || r.IsDBNull(2))
                    continue;

                var idxName = r.GetString(2);
                if (!indexMap.TryGetValue((s, t, idxName), out var idx))
                {
                    idx = new IndexInfo
                    {
                        Name = idxName,
                        IsUnique = !r.IsDBNull(3) && Convert.ToInt32(r.GetValue(3)) == 0,
                        IsPrimary = idxName.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase)
                    };
                    indexMap[(s, t, idxName)] = idx;
                    tbl.Indexes.Add(idx);
                }

                if (!r.IsDBNull(4))
                    idx.Columns.Add(r.GetString(4));
            }
        }

        if (schemaGroups.Count == 0)
            schemaGroups[CurrentDatabase] = new SchemaGroup { Name = CurrentDatabase };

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
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        var analysis = SqlEditableTargetAnalyzer.Analyze(sql);
        EditableTableMetadata metadata = analysis.IsCandidate && !string.IsNullOrWhiteSpace(analysis.Table)
            ? await ResolveEditableMetadataAsync(analysis.Schema, analysis.Table, analysis, ct).ConfigureAwait(false)
            : new EditableTableMetadata { ReadOnlyReason = analysis.ReadOnlyReason };

        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        var result = await DbReaderHelper.ReadResultAsync(cmd, sql, maxRows, ct, metadata).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(_connection.Database)
            && !string.Equals(_connection.Database, CurrentDatabase, StringComparison.OrdinalIgnoreCase))
        {
            CurrentDatabase = _connection.Database;
            _metadataCache.Clear();
        }
        else if (result.IsSuccess && SqlSafetyAnalyzer.Classify(sql) == SqlDangerLevel.Destructive)
        {
            _metadataCache.Clear();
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
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        var effectiveSchema = string.IsNullOrWhiteSpace(schema) ? CurrentDatabase : schema;
        var engine = EffectiveEngine;
        var tableRef = SqlDialectHelper.QualifyTable(engine, effectiveSchema, table);
        var metadata = await ResolveEditableMetadataAsync(effectiveSchema, table, analysis: null, ct).ConfigureAwait(false);

        var whereClause = string.IsNullOrWhiteSpace(whereFilter) ? string.Empty : $" WHERE {whereFilter}";
        var orderClause = string.IsNullOrWhiteSpace(sortColumn)
            ? string.Empty
            : $" ORDER BY {SqlDialectHelper.QuoteIdentifier(engine, sortColumn)} {(sortDescending ? "DESC" : "ASC")}";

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
        var effectiveSchema = string.IsNullOrWhiteSpace(schema) ? CurrentDatabase : schema;
        if (string.IsNullOrWhiteSpace(effectiveSchema))
        {
            return new EditableTableMetadata
            {
                Analysis = analysis,
                ReadOnlyReason = "No active database selected."
            };
        }

        if (_metadataCache.TryGet(effectiveSchema, table, out var cached) && cached is not null)
            return cached.ToEditableMetadata(analysis);

        try
        {
            string? canonicalSchema = null;
            string? canonicalTable = null;
            string? tableType = null;

            await using (var tblCmd = _connection.CreateCommand())
            {
                tblCmd.CommandText = """
                    SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE
                    FROM information_schema.TABLES
                    WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @t
                    LIMIT 1;
                    """;
                tblCmd.Parameters.AddWithValue("@s", effectiveSchema);
                tblCmd.Parameters.AddWithValue("@t", table);
                await using var r = await tblCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    canonicalSchema = r.IsDBNull(0) ? effectiveSchema : r.GetString(0);
                    canonicalTable = r.IsDBNull(1) ? table : r.GetString(1);
                    tableType = r.IsDBNull(2) ? string.Empty : r.GetString(2);
                }
            }

            if (string.IsNullOrWhiteSpace(canonicalSchema) || string.IsNullOrWhiteSpace(canonicalTable))
            {
                return new EditableTableMetadata
                {
                    Analysis = analysis,
                    ReadOnlyReason = $"Table '{table}' not found in database '{effectiveSchema}'."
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
            var pkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using (var colCmd = _connection.CreateCommand())
            {
                colCmd.CommandText = """
                    SELECT COLUMN_NAME, COLUMN_KEY
                    FROM information_schema.COLUMNS
                    WHERE TABLE_SCHEMA = @s AND TABLE_NAME = @t;
                    """;
                colCmd.Parameters.AddWithValue("@s", canonicalSchema);
                colCmd.Parameters.AddWithValue("@t", canonicalTable);
                await using var r = await colCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    if (r.IsDBNull(0))
                        continue;

                    var colName = r.GetString(0);
                    tableCols.Add(colName);

                    if (!r.IsDBNull(1) && r.GetString(1).Equals("PRI", StringComparison.OrdinalIgnoreCase))
                        pkNames.Add(colName);
                }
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
            ? (EffectiveEngine == DatabaseEngine.MariaDb ? $"ANALYZE {sql}" : $"EXPLAIN ANALYZE {sql}")
            : $"EXPLAIN FORMAT=JSON {sql}";
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = explainSql;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var sb = new StringBuilder();
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                sb.AppendLine(reader.GetValue(0)?.ToString());

            var raw = sb.ToString();
            List<ExecutionPlanNode> roots = analyze
                ? [new ExecutionPlanNode { NodeType = "EXPLAIN ANALYZE", Detail = raw.Trim() }]
                : ExecutionPlanJsonParser.ParseMySqlJson(raw);

            sw.Stop();
            return new ExecutionPlanResult
            {
                IsAnalyzed = analyze,
                Elapsed = sw.Elapsed,
                ExecutedSql = explainSql,
                RawPlanText = raw,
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
