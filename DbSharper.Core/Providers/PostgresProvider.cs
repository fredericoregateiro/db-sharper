using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Core.Ssh;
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

    [OverloadResolutionPriority(1)]
    public Task TestConnectionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default) =>
        TestConnectionAsync(profile, new ConnectionSecrets(DatabasePassword: passwordOverride), ct);

    public async Task TestConnectionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default)
    {
        await using var tunnel = await SshTunnelManager.OpenIfEnabledAsync(profile, secrets, ct).ConfigureAwait(false);
        var effectiveProfile = tunnel?.CreateTunneledProfile(profile) ?? profile;
        await using var conn = new NpgsqlConnection(BuildConnectionString(effectiveProfile, secrets?.DatabasePassword));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    [OverloadResolutionPriority(1)]
    public Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, string? passwordOverride, CancellationToken ct = default) =>
        OpenSessionAsync(profile, new ConnectionSecrets(DatabasePassword: passwordOverride), ct);

    public async Task<IDatabaseSession> OpenSessionAsync(ConnectionProfile profile, ConnectionSecrets? secrets, CancellationToken ct = default)
    {
        var tunnel = await SshTunnelManager.OpenIfEnabledAsync(profile, secrets, ct).ConfigureAwait(false);
        var effectiveProfile = tunnel?.CreateTunneledProfile(profile) ?? profile;
        var conn = new NpgsqlConnection(BuildConnectionString(effectiveProfile, secrets?.DatabasePassword));
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            return new PostgresSession(profile, effectiveProfile, secrets?.DatabasePassword, conn, tunnel);
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            if (tunnel is not null)
                await tunnel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

internal sealed class PostgresSession : IDatabaseSession
{
    private NpgsqlConnection _connection;
    private readonly ConnectionProfile _effectiveProfile;
    private readonly string? _password;
    private readonly SshTunnelLease? _tunnel;
    private readonly TableMetadataCache _metadataCache = new();
    private string? _cachedCurrentSchema;

    public ConnectionProfile Profile { get; }
    public DatabaseEngine EffectiveEngine => DatabaseEngine.PostgreSql;
    public string CurrentDatabase { get; private set; }
    public bool SupportsDatabaseSwitching => true;

    public PostgresSession(
        ConnectionProfile profile,
        ConnectionProfile effectiveProfile,
        string? password,
        NpgsqlConnection connection,
        SshTunnelLease? tunnel)
    {
        Profile = profile;
        _effectiveProfile = effectiveProfile;
        _password = password;
        _connection = connection;
        _tunnel = tunnel;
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
        var newConn = new NpgsqlConnection(PostgresProvider.BuildConnectionString(_effectiveProfile, _password, target));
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
                    c.relkind = 'm' AS is_matview,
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
                var isMatView = r.GetBoolean(3);
                long? est = r.IsDBNull(4) ? null : r.GetInt64(4);

                var group = GetOrCreateGroup(schemaGroups, sName);
                var tbl = new TableInfo
                {
                    Schema = sName,
                    Name = tName,
                    IsView = isView,
                    IsMaterializedView = isMatView,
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

        // 6. Procedures & Functions
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT
                    n.nspname AS schema_name,
                    p.proname AS routine_name,
                    p.prokind::text AS prokind,
                    pg_catalog.pg_get_function_identity_arguments(p.oid) AS args,
                    CASE WHEN p.prokind = 'p' THEN NULL ELSE pg_catalog.pg_get_function_result(p.oid) END AS return_type,
                    l.lanname AS language_name,
                    p.oid::text AS oid_text
                FROM pg_catalog.pg_proc p
                JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                JOIN pg_catalog.pg_language l ON l.oid = p.prolang
                WHERE p.prokind IN ('f', 'p', 'w')
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg_toast%'
                  AND NOT EXISTS (
                      SELECT 1
                      FROM pg_catalog.pg_depend d
                      WHERE d.objid = p.oid
                        AND d.deptype = 'e'
                  )
                ORDER BY n.nspname, p.proname, args;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var rName = r.GetString(1);
                var prokind = r.IsDBNull(2) ? "f" : r.GetString(2);
                var args = r.IsDBNull(3) ? string.Empty : r.GetString(3);
                var returnType = r.IsDBNull(4) ? null : r.GetString(4);
                var language = r.IsDBNull(5) ? null : r.GetString(5);
                var oidText = r.IsDBNull(6) ? null : r.GetString(6);

                var group = GetOrCreateGroup(schemaGroups, sName);
                bool isProcedure = string.Equals(prokind, "p", StringComparison.OrdinalIgnoreCase);
                var info = new RoutineInfo
                {
                    Schema = sName,
                    Name = rName,
                    Kind = isProcedure ? RoutineKind.Procedure : RoutineKind.Function,
                    Arguments = args,
                    ReturnType = returnType,
                    Language = language,
                    SpecificName = oidText
                };

                if (isProcedure)
                    group.Procedures.Add(info);
                else
                    group.Functions.Add(info);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ignore metadata permission errors on restricted accounts so tables/views still load.
        }

        // 7. Triggers
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT
                    n.nspname AS schema_name,
                    tg.tgname AS trigger_name,
                    c.relname AS table_name,
                    tg.tgtype AS tgtype,
                    tg.oid::text AS oid_text
                FROM pg_catalog.pg_trigger tg
                JOIN pg_catalog.pg_class c ON c.oid = tg.tgrelid
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE NOT tg.tgisinternal
                  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND n.nspname NOT LIKE 'pg_toast%'
                ORDER BY n.nspname, tg.tgname, c.relname;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var tgName = r.GetString(1);
                var tableName = r.GetString(2);
                int tgType = r.GetInt32(3);
                var oidText = r.IsDBNull(4) ? null : r.GetString(4);

                var (timing, ev) = DecodePostgresTriggerType(tgType);
                var group = GetOrCreateGroup(schemaGroups, sName);
                group.Triggers.Add(new TriggerInfo
                {
                    Schema = sName,
                    Name = tgName,
                    TableName = tableName,
                    Timing = timing,
                    Event = ev,
                    SpecificName = oidText
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ignore metadata permission errors on restricted accounts so tables/views still load.
        }

        // 8. Sequences
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT schemaname, sequencename, data_type
                FROM pg_catalog.pg_sequences
                WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
                  AND schemaname NOT LIKE 'pg_toast%'
                ORDER BY schemaname, sequencename;
                """;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var sName = r.GetString(0);
                var seqName = r.GetString(1);
                var dataType = r.IsDBNull(2) ? null : r.GetString(2);

                var group = GetOrCreateGroup(schemaGroups, sName);
                group.Sequences.Add(new SequenceInfo
                {
                    Schema = sName,
                    Name = seqName,
                    DataType = dataType
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ignore metadata permission errors on restricted accounts so tables/views still load.
        }

        var schema = new DatabaseSchema
        {
            DatabaseName = CurrentDatabase,
            Schemas = schemaGroups.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList()
        };
        _metadataCache.PopulateFromSchema(schema);
        return schema;
    }

    private static SchemaGroup GetOrCreateGroup(Dictionary<string, SchemaGroup> map, string schemaName)
    {
        if (!map.TryGetValue(schemaName, out var group))
        {
            group = new SchemaGroup { Name = schemaName };
            map[schemaName] = group;
        }
        return group;
    }

    private static (string Timing, string Event) DecodePostgresTriggerType(int tgType)
    {
        string timing = (tgType & 2) != 0
            ? "BEFORE"
            : (tgType & 64) != 0
                ? "INSTEAD OF"
                : "AFTER";

        var events = new List<string>(4);
        if ((tgType & 4) != 0) events.Add("INSERT");
        if ((tgType & 8) != 0) events.Add("DELETE");
        if ((tgType & 16) != 0) events.Add("UPDATE");
        if ((tgType & 32) != 0) events.Add("TRUNCATE");

        return (timing, string.Join("/", events));
    }

    public async Task<string> GetObjectDdlAsync(SchemaObjectRef target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var effectiveSchema = string.IsNullOrWhiteSpace(target.Schema) ? "public" : target.Schema;
        var qualified = SqlDialectHelper.QualifyTable(DatabaseEngine.PostgreSql, effectiveSchema, target.Name);

        switch (target.Kind)
        {
            case SchemaObjectKind.Table:
            {
                uint? oid = null;
                string? partitionKey = null;

                await using (var cmd = _connection.CreateCommand())
                {
                    cmd.CommandText = """
                        SELECT c.oid, CASE WHEN c.relkind = 'p' THEN pg_catalog.pg_get_partkeydef(c.oid) ELSE NULL END
                        FROM pg_catalog.pg_class c
                        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = @s
                          AND c.relname = @t
                          AND c.relkind IN ('r', 'p')
                        LIMIT 1;
                        """;
                    cmd.Parameters.AddWithValue("s", effectiveSchema);
                    cmd.Parameters.AddWithValue("t", target.Name);
                    await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    if (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        oid = Convert.ToUInt32(r.GetValue(0));
                        partitionKey = r.IsDBNull(1) ? null : r.GetString(1);
                    }
                }

                if (!oid.HasValue)
                    throw new InvalidOperationException($"Table '{effectiveSchema}.{target.Name}' definition not found.");

                var cols = new List<PostgresColumnDdlSpec>();
                await using (var colCmd = _connection.CreateCommand())
                {
                    colCmd.CommandText = """
                        SELECT
                            a.attname,
                            pg_catalog.format_type(a.atttypid, a.atttypmod) AS type_sql,
                            a.attnotnull,
                            pg_catalog.pg_get_expr(ad.adbin, ad.adrelid) AS default_expr,
                            a.attidentity::text,
                            a.attgenerated::text
                        FROM pg_catalog.pg_attribute a
                        LEFT JOIN pg_catalog.pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum
                        WHERE a.attrelid = @oid
                          AND a.attnum > 0
                          AND NOT a.attisdropped
                        ORDER BY a.attnum;
                        """;
                    colCmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid.Value });
                    await using var r = await colCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var identityStr = r.IsDBNull(4) ? string.Empty : r.GetString(4);
                        var generatedStr = r.IsDBNull(5) ? string.Empty : r.GetString(5);
                        cols.Add(new PostgresColumnDdlSpec(
                            r.GetString(0),
                            r.GetString(1),
                            r.GetBoolean(2),
                            r.IsDBNull(3) ? null : r.GetString(3),
                            identityStr.Length > 0 ? identityStr[0] : '\0',
                            generatedStr.Length > 0 ? generatedStr[0] : '\0'));
                    }
                }

                var constraints = new List<string>();
                await using (var conCmd = _connection.CreateCommand())
                {
                    conCmd.CommandText = """
                        SELECT conname, contype::text, pg_catalog.pg_get_constraintdef(oid, true)
                        FROM pg_catalog.pg_constraint
                        WHERE conrelid = @oid
                          AND contype IN ('p', 'u', 'c', 'f')
                        ORDER BY CASE contype WHEN 'p' THEN 1 WHEN 'u' THEN 2 WHEN 'c' THEN 3 ELSE 4 END, conname;
                        """;
                    conCmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid.Value });
                    await using var r = await conCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        var conName = SqlDialectHelper.QuoteIdentifier(DatabaseEngine.PostgreSql, r.GetString(0));
                        var conDef = r.GetString(2);
                        constraints.Add($"CONSTRAINT {conName} {conDef}");
                    }
                }

                var secondaryIndexes = new List<string>();
                await using (var idxCmd = _connection.CreateCommand())
                {
                    idxCmd.CommandText = """
                        SELECT pg_catalog.pg_get_indexdef(ix.indexrelid)
                        FROM pg_catalog.pg_index ix
                        LEFT JOIN pg_catalog.pg_constraint c ON c.conindid = ix.indexrelid
                        WHERE ix.indrelid = @oid
                          AND c.oid IS NULL
                        ORDER BY ix.indexrelid;
                        """;
                    idxCmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid.Value });
                    await using var r = await idxCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (!r.IsDBNull(0))
                            secondaryIndexes.Add(r.GetString(0));
                    }
                }

                return SqlDdlHelper.BuildPostgresCreateTableSql(
                    effectiveSchema,
                    target.Name,
                    cols,
                    constraints,
                    partitionKey,
                    secondaryIndexes);
            }

            case SchemaObjectKind.View:
            {
                await using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT pg_catalog.pg_get_viewdef(c.oid, true)
                    FROM pg_catalog.pg_class c
                    JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = @s
                      AND c.relname = @n
                      AND c.relkind = 'v'
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("s", effectiveSchema);
                cmd.Parameters.AddWithValue("n", target.Name);
                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                var viewDef = (scalar as string)?.TrimEnd(';', ' ', '\r', '\n');
                if (string.IsNullOrWhiteSpace(viewDef))
                    throw new InvalidOperationException($"View '{effectiveSchema}.{target.Name}' definition not found.");

                return $"CREATE OR REPLACE VIEW {qualified} AS\n{viewDef};";
            }

            case SchemaObjectKind.MaterializedView:
            {
                await using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT pg_catalog.pg_get_viewdef(c.oid, true)
                    FROM pg_catalog.pg_class c
                    JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = @s
                      AND c.relname = @n
                      AND c.relkind = 'm'
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("s", effectiveSchema);
                cmd.Parameters.AddWithValue("n", target.Name);
                var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                var viewDef = (scalar as string)?.TrimEnd(';', ' ', '\r', '\n');
                if (string.IsNullOrWhiteSpace(viewDef))
                    throw new InvalidOperationException($"Materialized view '{effectiveSchema}.{target.Name}' definition not found.");

                return $"CREATE MATERIALIZED VIEW IF NOT EXISTS {qualified} AS\n{viewDef};";
            }

            case SchemaObjectKind.Procedure:
            case SchemaObjectKind.Function:
            {
                string? def;
                await using (var cmd = _connection.CreateCommand())
                {
                    if (uint.TryParse(target.SpecificIdentifier, out var oid))
                    {
                        cmd.CommandText = "SELECT pg_catalog.pg_get_functiondef(@oid);";
                        cmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid });
                    }
                    else
                    {
                        cmd.CommandText = """
                            SELECT pg_catalog.pg_get_functiondef(p.oid)
                            FROM pg_catalog.pg_proc p
                            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                            WHERE n.nspname = @s
                              AND p.proname = @n
                            LIMIT 1;
                            """;
                        cmd.Parameters.AddWithValue("s", effectiveSchema);
                        cmd.Parameters.AddWithValue("n", target.Name);
                    }

                    var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    def = scalar as string;
                }

                if (string.IsNullOrWhiteSpace(def))
                    throw new InvalidOperationException($"Definition for {target.Kind.ToString().ToLowerInvariant()} '{effectiveSchema}.{target.Name}' not found.");

                return SqlDdlHelper.EnsureTrailingSemicolon(def);
            }

            case SchemaObjectKind.Trigger:
            {
                string? def;
                await using (var cmd = _connection.CreateCommand())
                {
                    if (uint.TryParse(target.SpecificIdentifier, out var oid))
                    {
                        cmd.CommandText = "SELECT pg_catalog.pg_get_triggerdef(@oid, true);";
                        cmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid });
                    }
                    else
                    {
                        cmd.CommandText = """
                            SELECT pg_catalog.pg_get_triggerdef(tg.oid, true)
                            FROM pg_catalog.pg_trigger tg
                            JOIN pg_catalog.pg_class c ON c.oid = tg.tgrelid
                            JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                            WHERE NOT tg.tgisinternal
                              AND n.nspname = @s
                              AND tg.tgname = @n
                              AND (@t = '' OR c.relname = @t)
                            LIMIT 1;
                            """;
                        cmd.Parameters.AddWithValue("s", effectiveSchema);
                        cmd.Parameters.AddWithValue("n", target.Name);
                        cmd.Parameters.AddWithValue("t", target.ParentTableName ?? string.Empty);
                    }

                    var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    def = scalar as string;
                }

                if (string.IsNullOrWhiteSpace(def))
                    throw new InvalidOperationException($"Trigger '{effectiveSchema}.{target.Name}' definition not found.");

                return SqlDdlHelper.EnsureTrailingSemicolon(def);
            }

            case SchemaObjectKind.Sequence:
            {
                await using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    SELECT data_type, start_value, min_value, max_value, increment_by, cycle, cache_size
                    FROM pg_catalog.pg_sequences
                    WHERE schemaname = @s
                      AND sequencename = @n
                    LIMIT 1;
                    """;
                cmd.Parameters.AddWithValue("s", effectiveSchema);
                cmd.Parameters.AddWithValue("n", target.Name);
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await r.ReadAsync(ct).ConfigureAwait(false))
                    throw new InvalidOperationException($"Sequence '{effectiveSchema}.{target.Name}' definition not found.");

                var dataType = r.GetString(0);
                long startVal = r.GetInt64(1);
                long minVal = r.GetInt64(2);
                long maxVal = r.GetInt64(3);
                long incBy = r.GetInt64(4);
                bool cycle = r.GetBoolean(5);
                long cache = r.GetInt64(6);

                return $"CREATE SEQUENCE IF NOT EXISTS {qualified} AS {dataType} INCREMENT BY {incBy} MINVALUE {minVal} MAXVALUE {maxVal} START WITH {startVal} CACHE {cache} {(cycle ? "CYCLE" : "NO CYCLE")};";
            }

            default:
                throw new NotSupportedException($"PostgreSQL does not support DDL lookup for {target.Kind}.");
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

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        if (_tunnel is not null)
            await _tunnel.DisposeAsync().ConfigureAwait(false);
    }
}
