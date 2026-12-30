using System.Data.Common;
using System.Diagnostics;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;

namespace DbSharper.Core.Providers;

internal sealed class EditableTableMetadata
{
    public string? SourceSchema { get; init; }
    public string? SourceTable { get; init; }
    public IReadOnlySet<string>? PrimaryKeyColumnNames { get; init; }
    public IReadOnlySet<string>? TableColumnNames { get; init; }
    public EditableTargetAnalysis? Analysis { get; init; }
    public string? ReadOnlyReason { get; init; }
}

internal sealed class CachedTableMeta
{
    public required string CanonicalSchema { get; init; }
    public required string CanonicalTable { get; init; }
    public bool IsView { get; init; }
    public IReadOnlySet<string>? TableColumnNames { get; init; }
    public IReadOnlySet<string>? PrimaryKeyColumnNames { get; init; }

    public EditableTableMetadata ToEditableMetadata(EditableTargetAnalysis? analysis)
    {
        if (IsView)
        {
            return new EditableTableMetadata
            {
                SourceSchema = CanonicalSchema,
                SourceTable = CanonicalTable,
                Analysis = analysis,
                ReadOnlyReason = $"View '{CanonicalTable}' cannot be edited directly."
            };
        }

        return new EditableTableMetadata
        {
            SourceSchema = CanonicalSchema,
            SourceTable = CanonicalTable,
            TableColumnNames = TableColumnNames,
            PrimaryKeyColumnNames = PrimaryKeyColumnNames,
            Analysis = analysis
        };
    }
}

internal sealed class TableMetadataCache
{
    private readonly Dictionary<(string Schema, string Table), CachedTableMeta> _entries = new(SchemaTableKeyComparer.Instance);

    public bool TryGet(string schema, string table, out CachedTableMeta? meta) =>
        _entries.TryGetValue((schema, table), out meta);

    public void Set(string schema, string table, CachedTableMeta meta)
    {
        _entries[(schema, table)] = meta;
        _entries[(meta.CanonicalSchema, meta.CanonicalTable)] = meta;
    }

    public void PopulateFromSchema(DatabaseSchema schema)
    {
        _entries.Clear();
        foreach (var group in schema.Schemas)
        {
            foreach (var tbl in group.Tables)
            {
                var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var pks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in tbl.Columns)
                {
                    cols.Add(c.Name);
                    if (c.IsPrimaryKey)
                        pks.Add(c.Name);
                }

                _entries[(group.Name, tbl.Name)] = new CachedTableMeta
                {
                    CanonicalSchema = group.Name,
                    CanonicalTable = tbl.Name,
                    IsView = tbl.IsView,
                    TableColumnNames = cols,
                    PrimaryKeyColumnNames = pks
                };
            }
        }
    }

    public void Clear() => _entries.Clear();

    private sealed class SchemaTableKeyComparer : IEqualityComparer<(string Schema, string Table)>
    {
        public static readonly SchemaTableKeyComparer Instance = new();

        public bool Equals((string Schema, string Table) x, (string Schema, string Table) y) =>
            string.Equals(x.Schema, y.Schema, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Schema, string Table) obj)
        {
            var h = new HashCode();
            h.Add(obj.Schema, StringComparer.OrdinalIgnoreCase);
            h.Add(obj.Table, StringComparer.OrdinalIgnoreCase);
            return h.ToHashCode();
        }
    }
}

internal static class DbReaderHelper
{
    public static Task<QueryResult> ReadResultAsync(
        DbCommand cmd,
        string executedSql,
        int maxRows,
        CancellationToken ct,
        string? sourceSchema = null,
        string? sourceTable = null,
        IReadOnlySet<string>? primaryKeyColumnNames = null,
        long? totalRowCount = null,
        int limit = 0,
        int offset = 0)
    {
        var metadata = new EditableTableMetadata
        {
            SourceSchema = sourceSchema,
            SourceTable = sourceTable,
            PrimaryKeyColumnNames = primaryKeyColumnNames
        };

        return ReadResultAsync(cmd, executedSql, maxRows, ct, metadata, totalRowCount, limit, offset);
    }

    public static async Task<QueryResult> ReadResultAsync(
        DbCommand cmd,
        string executedSql,
        int maxRows,
        CancellationToken ct,
        EditableTableMetadata? editableMetadata,
        long? totalRowCount = null,
        int limit = 0,
        int offset = 0)
    {
        var sw = Stopwatch.StartNew();
        var tabularResults = new List<QueryResult>();
        bool sawNonQuery = false;
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            int effectiveLimit = maxRows <= 0 ? int.MaxValue : maxRows;

            do
            {
                if (reader.FieldCount > 0)
                {
                    var currentMetadata = !sawNonQuery && tabularResults.Count == 0
                        ? editableMetadata
                        : null;

                    var resultSet = await ReadCurrentResultSetAsync(
                        reader,
                        executedSql,
                        effectiveLimit,
                        ct,
                        currentMetadata,
                        totalRowCount,
                        limit,
                        offset).ConfigureAwait(false);

                    tabularResults.Add(resultSet);
                }
                else
                {
                    sawNonQuery = true;
                }
            }
            while (await reader.NextResultAsync(ct).ConfigureAwait(false));

            int batchRecordsAffected = reader.RecordsAffected;
            sw.Stop();

            if (tabularResults.Count == 0)
            {
                return new QueryResult
                {
                    RowsAffected = Math.Max(0, batchRecordsAffected),
                    Elapsed = sw.Elapsed,
                    ExecutedSql = executedSql
                };
            }

            if (tabularResults.Count == 1)
            {
                var single = tabularResults[0];
                return new QueryResult
                {
                    Columns = single.Columns,
                    Rows = single.Rows,
                    RowsAffected = batchRecordsAffected >= 0 ? batchRecordsAffected : single.Rows.Count,
                    Elapsed = sw.Elapsed,
                    ExecutedSql = executedSql,
                    HasMoreRows = single.HasMoreRows,
                    SourceSchema = single.SourceSchema,
                    SourceTable = single.SourceTable,
                    PrimaryKeyColumnIndices = single.PrimaryKeyColumnIndices,
                    TotalRowCount = single.TotalRowCount,
                    Limit = single.Limit,
                    Offset = single.Offset,
                    ReadOnlyReason = single.ReadOnlyReason
                };
            }

            const string multiResultReason = "Multi-result scripts are read-only.";
            var readOnlyResults = tabularResults
                .Select(r => CreateReadOnlyResultCopy(r, multiResultReason, sw.Elapsed))
                .ToList();

            var first = readOnlyResults[0];
            return new QueryResult
            {
                Columns = first.Columns,
                Rows = first.Rows,
                RowsAffected = Math.Max(0, batchRecordsAffected),
                Elapsed = sw.Elapsed,
                ExecutedSql = executedSql,
                HasMoreRows = first.HasMoreRows,
                ReadOnlyReason = multiResultReason,
                ResultSets = readOnlyResults
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            var partialResults = tabularResults.Count > 0
                ? tabularResults
                    .Select(r => CreateReadOnlyResultCopy(r, "Partial results from a failed script are read-only.", sw.Elapsed))
                    .ToList()
                : [];

            return new QueryResult
            {
                Elapsed = sw.Elapsed,
                ExecutedSql = executedSql,
                ErrorMessage = ex.Message,
                ResultSets = partialResults
            };
        }
    }

    private static async Task<QueryResult> ReadCurrentResultSetAsync(
        DbDataReader reader,
        string executedSql,
        int effectiveLimit,
        CancellationToken ct,
        EditableTableMetadata? editableMetadata,
        long? totalRowCount,
        int limit,
        int offset)
    {
        var columns = new List<QueryColumn>();
        var pkIndices = new List<int>();
        var matchedPkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var sourceSchema = editableMetadata?.SourceSchema;
        var sourceTable = editableMetadata?.SourceTable;
        var pkSet = editableMetadata?.PrimaryKeyColumnNames;
        var tableCols = editableMetadata?.TableColumnNames;
        var analysis = editableMetadata?.Analysis;
        bool hasTargetTable = !string.IsNullOrWhiteSpace(sourceTable) && string.IsNullOrWhiteSpace(editableMetadata?.ReadOnlyReason);

        int fieldCount = reader.FieldCount;
        var colNames = new string[fieldCount];
        var baseColNames = new string?[fieldCount];
        var isReadOnlyFlags = new bool[fieldCount];
        var isPkFlags = new bool[fieldCount];
        var resolvedDataTypes = new string[fieldCount];
        var fieldTypes = new Type?[fieldCount];
        var refinedFromRow = new bool[fieldCount];

        for (int i = 0; i < fieldCount; i++)
        {
            var colName = reader.GetName(i);
            colNames[i] = colName;

            ResolveColumnMapping(
                i,
                colName,
                hasTargetTable,
                analysis,
                tableCols,
                out var baseColName,
                out var isReadOnly);

            baseColNames[i] = baseColName;
            isReadOnlyFlags[i] = isReadOnly;

            var isPk = !isReadOnly
                && !string.IsNullOrWhiteSpace(baseColName)
                && pkSet is not null
                && pkSet.Contains(baseColName);

            isPkFlags[i] = isPk;
            if (isPk)
            {
                pkIndices.Add(i);
                matchedPkNames.Add(baseColName!);
            }

            resolvedDataTypes[i] = SafeGetDataTypeName(reader, i);
            fieldTypes[i] = SafeGetFieldType(reader, i);
        }

        string? readOnlyReason;
        if (!string.IsNullOrWhiteSpace(editableMetadata?.ReadOnlyReason))
        {
            pkIndices.Clear();
            readOnlyReason = editableMetadata.ReadOnlyReason;
        }
        else if (string.IsNullOrWhiteSpace(sourceTable))
        {
            pkIndices.Clear();
            readOnlyReason = "Result is not bound to a single editable table.";
        }
        else if (pkSet is null || pkSet.Count == 0)
        {
            pkIndices.Clear();
            readOnlyReason = $"Table '{sourceTable}' has no primary key.";
        }
        else if (matchedPkNames.Count < pkSet.Count)
        {
            var missing = pkSet
                .Where(pk => !matchedPkNames.Contains(pk))
                .OrderBy(pk => pk, StringComparer.OrdinalIgnoreCase);
            pkIndices.Clear();
            readOnlyReason = $"Primary key column(s) missing from SELECT: {string.Join(", ", missing)}.";
        }
        else
        {
            readOnlyReason = null;
        }

        var rows = new List<object?[]>();
        bool hasMore = false;

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (rows.Count >= effectiveLimit)
            {
                hasMore = true;
                break;
            }

            var row = new object?[fieldCount];
            for (int i = 0; i < fieldCount; i++)
            {
                var val = reader.IsDBNull(i)
                    ? null
                    : reader.GetValue(i);
                row[i] = val;

                if (!refinedFromRow[i] && val is not null && ColumnTypeHelper.IsGenericOrEmptyTypeName(resolvedDataTypes[i]))
                {
                    var rowTypeName = SafeGetDataTypeName(reader, i);
                    if (!ColumnTypeHelper.IsGenericOrEmptyTypeName(rowTypeName))
                    {
                        resolvedDataTypes[i] = rowTypeName;
                    }
                    else
                    {
                        var inferred = ColumnTypeHelper.InferTypeNameFromValue(val);
                        if (!string.IsNullOrEmpty(inferred))
                            resolvedDataTypes[i] = inferred;
                    }
                    refinedFromRow[i] = true;
                }
            }
            rows.Add(row);
        }

        for (int i = 0; i < fieldCount; i++)
        {
            var dataTypeName = resolvedDataTypes[i];
            if (ColumnTypeHelper.IsGenericOrEmptyTypeName(dataTypeName))
                dataTypeName = ColumnTypeHelper.InferTypeNameFromClrType(fieldTypes[i]);

            columns.Add(new QueryColumn
            {
                Name = colNames[i],
                BaseColumnName = baseColNames[i],
                DataTypeName = dataTypeName,
                Ordinal = i,
                IsPrimaryKey = isPkFlags[i],
                IsNullable = true,
                IsReadOnly = isReadOnlyFlags[i]
            });
        }

        return new QueryResult
        {
            Columns = columns,
            Rows = rows,
            RowsAffected = rows.Count,
            ExecutedSql = executedSql,
            HasMoreRows = hasMore,
            SourceSchema = sourceSchema,
            SourceTable = sourceTable,
            PrimaryKeyColumnIndices = pkIndices.ToArray(),
            TotalRowCount = totalRowCount,
            Limit = limit,
            Offset = offset,
            ReadOnlyReason = readOnlyReason
        };
    }

    private static QueryResult CreateReadOnlyResultCopy(QueryResult source, string readOnlyReason, TimeSpan elapsed)
    {
        var readOnlyColumns = source.Columns
            .Select(c => new QueryColumn
            {
                Name = c.Name,
                BaseColumnName = null,
                DataTypeName = c.DataTypeName,
                Ordinal = c.Ordinal,
                IsPrimaryKey = false,
                IsNullable = c.IsNullable,
                IsReadOnly = true
            })
            .ToList();

        return new QueryResult
        {
            Columns = readOnlyColumns,
            Rows = source.Rows,
            RowsAffected = source.Rows.Count,
            Elapsed = elapsed,
            ExecutedSql = source.ExecutedSql,
            HasMoreRows = source.HasMoreRows,
            SourceSchema = null,
            SourceTable = null,
            PrimaryKeyColumnIndices = [],
            ReadOnlyReason = readOnlyReason
        };
    }

    private static void ResolveColumnMapping(
        int ordinal,
        string colName,
        bool hasTargetTable,
        EditableTargetAnalysis? analysis,
        IReadOnlySet<string>? tableCols,
        out string? baseColumnName,
        out bool isReadOnly)
    {
        if (!hasTargetTable)
        {
            baseColumnName = null;
            isReadOnly = true;
            return;
        }

        if (analysis is { IsCandidate: true })
        {
            if (!analysis.HasWildcard && ordinal < analysis.Projections.Count)
            {
                var proj = analysis.Projections[ordinal];
                if (proj.IsReadOnly || string.IsNullOrWhiteSpace(proj.BaseColumnName))
                {
                    baseColumnName = null;
                    isReadOnly = true;
                    return;
                }

                if (tableCols is not null && !tableCols.Contains(proj.BaseColumnName))
                {
                    baseColumnName = null;
                    isReadOnly = true;
                    return;
                }

                baseColumnName = proj.BaseColumnName;
                isReadOnly = false;
                return;
            }

            // Wildcard present (e.g., SELECT * or SELECT *, expr AS alias)
            var explicitMatch = analysis.Projections.FirstOrDefault(p =>
                !p.IsWildcard && string.Equals(p.OutputAlias, colName, StringComparison.OrdinalIgnoreCase));

            if (explicitMatch is not null)
            {
                if (explicitMatch.IsReadOnly || string.IsNullOrWhiteSpace(explicitMatch.BaseColumnName)
                    || (tableCols is not null && !tableCols.Contains(explicitMatch.BaseColumnName)))
                {
                    baseColumnName = null;
                    isReadOnly = true;
                    return;
                }

                baseColumnName = explicitMatch.BaseColumnName;
                isReadOnly = false;
                return;
            }

            if (tableCols is null || tableCols.Contains(colName))
            {
                baseColumnName = colName;
                isReadOnly = false;
                return;
            }

            baseColumnName = null;
            isReadOnly = true;
            return;
        }

        // BrowseTable (no explicit SQL projection analysis)
        if (tableCols is not null && !tableCols.Contains(colName))
        {
            baseColumnName = null;
            isReadOnly = true;
            return;
        }

        baseColumnName = colName;
        isReadOnly = false;
    }

    private static string SafeGetDataTypeName(DbDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetDataTypeName(ordinal) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static Type? SafeGetFieldType(DbDataReader reader, int ordinal)
    {
        try
        {
            return reader.GetFieldType(ordinal);
        }
        catch
        {
            return null;
        }
    }
}
