namespace DbSharper.Core.Models;

public sealed record IndexedColumn(
    ColumnInfo Column,
    string Name,
    string Subtitle,
    string IconGlyph,
    bool IsPrimaryKey);

public sealed record IndexedTable(
    TableInfo Table,
    string SchemaName,
    string Name,
    string QualifiedName,
    string Subtitle,
    string IconGlyph,
    bool IsView,
    bool HasDetails,
    IndexedColumn[] Columns);

public sealed record IndexedSchema(
    string Name,
    string ObjectsSubtitle,
    IndexedTable[] Tables);

public sealed record TableSearchMatch(
    IndexedTable Table,
    bool MatchedByTableName,
    int Score,
    IReadOnlyList<IndexedColumn> MatchingColumns);

public sealed record SchemaSearchGroup(
    IndexedSchema Schema,
    IReadOnlyList<TableSearchMatch> Matches);

public sealed record SchemaSearchResult(
    bool IsFiltered,
    int TotalMatchedTables,
    IReadOnlyList<SchemaSearchGroup> Groups);

/// <summary>
/// Pre-computed, contiguous-array in-memory index for instant Schema Explorer filtering and ranking.
/// Zero LINQ and zero regex on the search hot path.
/// </summary>
public sealed class SchemaSearchIndex
{
    private static readonly IReadOnlyList<IndexedColumn> EmptyColumns = [];
    private static readonly Comparison<TableSearchMatch> MatchComparison = CompareMatches;

    private readonly IndexedSchema[] _schemas;
    private readonly SchemaSearchResult _unfilteredResult;

    public int TotalTableCount { get; }
    public int TotalColumnCount { get; }

    private SchemaSearchIndex(IndexedSchema[] schemas, int totalTables, int totalColumns)
    {
        _schemas = schemas;
        TotalTableCount = totalTables;
        TotalColumnCount = totalColumns;

        var groups = new SchemaSearchGroup[schemas.Length];
        for (int s = 0; s < schemas.Length; s++)
        {
            var schema = schemas[s];
            var tables = schema.Tables;
            var matches = new TableSearchMatch[tables.Length];
            for (int t = 0; t < tables.Length; t++)
                matches[t] = new TableSearchMatch(tables[t], MatchedByTableName: true, Score: 0, EmptyColumns);

            groups[s] = new SchemaSearchGroup(schema, matches);
        }

        _unfilteredResult = new SchemaSearchResult(
            IsFiltered: false,
            TotalMatchedTables: totalTables,
            Groups: groups);
    }

    public static SchemaSearchIndex Build(DatabaseSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var sourceSchemas = schema.Schemas;
        var indexedSchemas = new IndexedSchema[sourceSchemas.Count];
        int totalTables = 0;
        int totalColumns = 0;

        for (int s = 0; s < sourceSchemas.Count; s++)
        {
            var srcSchema = sourceSchemas[s];
            var srcTables = srcSchema.Tables;
            var indexedTables = new IndexedTable[srcTables.Count];
            totalTables += srcTables.Count;

            for (int t = 0; t < srcTables.Count; t++)
            {
                var tbl = srcTables[t];
                var srcCols = tbl.Columns;
                var indexedCols = srcCols.Count == 0 ? [] : new IndexedColumn[srcCols.Count];
                totalColumns += srcCols.Count;

                for (int c = 0; c < srcCols.Count; c++)
                {
                    var col = srcCols[c];
                    indexedCols[c] = new IndexedColumn(
                        Column: col,
                        Name: col.Name,
                        Subtitle: $"{col.DataType}{(col.IsPrimaryKey ? " [PK]" : "")}{(col.IsNullable ? "" : " NOT NULL")}",
                        IconGlyph: col.IsPrimaryKey ? "🔑" : "•",
                        IsPrimaryKey: col.IsPrimaryKey);
                }

                string qualifiedName = string.IsNullOrEmpty(srcSchema.Name)
                    ? tbl.Name
                    : $"{srcSchema.Name}.{tbl.Name}";

                string subtitle = tbl.EstimatedRowCount.HasValue
                    ? $"~{tbl.EstimatedRowCount.Value:N0} rows"
                    : (tbl.IsView ? "view" : $"{srcCols.Count} cols");

                bool hasDetails = srcCols.Count > 0 || tbl.Indexes.Count > 0 || tbl.ForeignKeys.Count > 0;

                indexedTables[t] = new IndexedTable(
                    Table: tbl,
                    SchemaName: srcSchema.Name,
                    Name: tbl.Name,
                    QualifiedName: qualifiedName,
                    Subtitle: subtitle,
                    IconGlyph: tbl.IsView ? "👁" : "▦",
                    IsView: tbl.IsView,
                    HasDetails: hasDetails,
                    Columns: indexedCols);
            }

            indexedSchemas[s] = new IndexedSchema(
                Name: srcSchema.Name,
                ObjectsSubtitle: $"{srcTables.Count} objects",
                Tables: indexedTables);
        }

        return new SchemaSearchIndex(indexedSchemas, totalTables, totalColumns);
    }

    public SchemaSearchResult Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return _unfilteredResult;

        string trimmed = query.Trim();
        if (!ContainsWhitespace(trimmed))
            return SearchSingleToken(trimmed);

        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 1)
            return SearchSingleToken(tokens[0]);

        return SearchMultiToken(tokens);
    }

    private SchemaSearchResult SearchSingleToken(string token)
    {
        List<SchemaSearchGroup>? groups = null;
        int totalMatchedTables = 0;

        for (int s = 0; s < _schemas.Length; s++)
        {
            var schema = _schemas[s];
            var tables = schema.Tables;
            List<TableSearchMatch>? matches = null;

            for (int t = 0; t < tables.Length; t++)
            {
                var tbl = tables[t];
                int tableScore = ScoreNameMatch(tbl.Name, tbl.QualifiedName, token);

                List<IndexedColumn>? matchingCols = null;
                var cols = tbl.Columns;
                for (int c = 0; c < cols.Length; c++)
                {
                    var col = cols[c];
                    if (col.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        matchingCols ??= new List<IndexedColumn>(4);
                        matchingCols.Add(col);
                    }
                }

                if (tableScore > 0 || matchingCols is not null)
                {
                    bool matchedByTable = tableScore > 0;
                    int score = matchedByTable ? tableScore : 10;
                    matches ??= new List<TableSearchMatch>(16);
                    matches.Add(new TableSearchMatch(
                        Table: tbl,
                        MatchedByTableName: matchedByTable,
                        Score: score,
                        MatchingColumns: matchingCols is null ? EmptyColumns : matchingCols));
                }
            }

            if (matches is not null)
            {
                matches.Sort(MatchComparison);
                groups ??= new List<SchemaSearchGroup>(_schemas.Length);
                groups.Add(new SchemaSearchGroup(schema, matches));
                totalMatchedTables += matches.Count;
            }
        }

        return new SchemaSearchResult(
            IsFiltered: true,
            TotalMatchedTables: totalMatchedTables,
            Groups: groups is null ? [] : groups);
    }

    private SchemaSearchResult SearchMultiToken(string[] tokens)
    {
        List<SchemaSearchGroup>? groups = null;
        int totalMatchedTables = 0;
        var tableTokenMatched = new bool[tokens.Length];

        for (int s = 0; s < _schemas.Length; s++)
        {
            var schema = _schemas[s];
            var tables = schema.Tables;
            List<TableSearchMatch>? matches = null;

            for (int t = 0; t < tables.Length; t++)
            {
                var tbl = tables[t];
                int unmatchedCount = 0;
                int bestTableScore = 0;

                for (int k = 0; k < tokens.Length; k++)
                {
                    int tokenScore = ScoreNameMatch(tbl.Name, tbl.QualifiedName, tokens[k]);
                    if (tokenScore > 0)
                    {
                        tableTokenMatched[k] = true;
                        if (tokenScore > bestTableScore)
                            bestTableScore = tokenScore;
                    }
                    else
                    {
                        tableTokenMatched[k] = false;
                        unmatchedCount++;
                    }
                }

                bool allTokensMatchedTable = unmatchedCount == 0;
                List<IndexedColumn>? matchingCols = null;
                var cols = tbl.Columns;

                for (int c = 0; c < cols.Length; c++)
                {
                    var col = cols[c];
                    bool colMatches = true;

                    if (allTokensMatchedTable)
                    {
                        for (int k = 0; k < tokens.Length; k++)
                        {
                            if (!col.Name.Contains(tokens[k], StringComparison.OrdinalIgnoreCase))
                            {
                                colMatches = false;
                                break;
                            }
                        }
                    }
                    else
                    {
                        for (int k = 0; k < tokens.Length; k++)
                        {
                            if (!tableTokenMatched[k] && !col.Name.Contains(tokens[k], StringComparison.OrdinalIgnoreCase))
                            {
                                colMatches = false;
                                break;
                            }
                        }
                    }

                    if (colMatches)
                    {
                        matchingCols ??= new List<IndexedColumn>(4);
                        matchingCols.Add(col);
                    }
                }

                if (allTokensMatchedTable || matchingCols is not null)
                {
                    int score = allTokensMatchedTable
                        ? bestTableScore
                        : (bestTableScore > 0 ? bestTableScore : 10);

                    matches ??= new List<TableSearchMatch>(16);
                    matches.Add(new TableSearchMatch(
                        Table: tbl,
                        MatchedByTableName: allTokensMatchedTable,
                        Score: score,
                        MatchingColumns: matchingCols is null ? EmptyColumns : matchingCols));
                }
            }

            if (matches is not null)
            {
                matches.Sort(MatchComparison);
                groups ??= new List<SchemaSearchGroup>(_schemas.Length);
                groups.Add(new SchemaSearchGroup(schema, matches));
                totalMatchedTables += matches.Count;
            }
        }

        return new SchemaSearchResult(
            IsFiltered: true,
            TotalMatchedTables: totalMatchedTables,
            Groups: groups is null ? [] : groups);
    }

    private static int ScoreNameMatch(string name, string qualifiedName, string token)
    {
        if (name.Equals(token, StringComparison.OrdinalIgnoreCase)
            || qualifiedName.Equals(token, StringComparison.OrdinalIgnoreCase))
        {
            return 400;
        }

        if (name.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            return 300;

        int nameIdx = name.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (nameIdx >= 0)
        {
            if (nameIdx > 0)
            {
                char prev = name[nameIdx - 1];
                if (prev is '_' or '.' or '-')
                    return 200;

                // Check subsequent occurrences in case a later one starts on a word boundary
                int nextIdx = name.IndexOf(token, nameIdx + 1, StringComparison.OrdinalIgnoreCase);
                while (nextIdx > 0)
                {
                    char prevNext = name[nextIdx - 1];
                    if (prevNext is '_' or '.' or '-')
                        return 200;

                    nextIdx = name.IndexOf(token, nextIdx + 1, StringComparison.OrdinalIgnoreCase);
                }
            }

            return 100;
        }

        if (qualifiedName.Contains(token, StringComparison.OrdinalIgnoreCase))
            return 80;

        return 0;
    }

    private static bool ContainsWhitespace(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]))
                return true;
        }

        return false;
    }

    private static int CompareMatches(TableSearchMatch a, TableSearchMatch b)
    {
        int scoreCmp = b.Score.CompareTo(a.Score);
        if (scoreCmp != 0)
            return scoreCmp;

        int colCmp = b.MatchingColumns.Count.CompareTo(a.MatchingColumns.Count);
        if (colCmp != 0)
            return colCmp;

        return string.Compare(a.Table.Name, b.Table.Name, StringComparison.OrdinalIgnoreCase);
    }
}
