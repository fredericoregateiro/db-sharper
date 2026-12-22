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

public sealed record IndexedSchemaObject(
    SchemaObjectKind Kind,
    string SchemaName,
    string Name,
    string QualifiedName,
    string Subtitle,
    string IconGlyph,
    string? ParentTableName,
    string? SpecificIdentifier,
    string SearchDetail);

public sealed record IndexedSchema(
    string Name,
    string ObjectsSubtitle,
    IndexedTable[] Tables,
    IndexedSchemaObject[] Procedures,
    IndexedSchemaObject[] Functions,
    IndexedSchemaObject[] Triggers,
    IndexedSchemaObject[] Sequences,
    IndexedSchemaObject[] Events)
{
    public int TotalObjectCount =>
        Tables.Length + Procedures.Length + Functions.Length + Triggers.Length + Sequences.Length + Events.Length;
}

public sealed record TableSearchMatch(
    IndexedTable Table,
    bool MatchedByTableName,
    int Score,
    IReadOnlyList<IndexedColumn> MatchingColumns);

public sealed record ObjectSearchMatch(
    IndexedSchemaObject Object,
    int Score);

public sealed record SchemaSearchGroup(
    IndexedSchema Schema,
    IReadOnlyList<TableSearchMatch> Matches,
    IReadOnlyList<ObjectSearchMatch> ProcedureMatches,
    IReadOnlyList<ObjectSearchMatch> FunctionMatches,
    IReadOnlyList<ObjectSearchMatch> TriggerMatches,
    IReadOnlyList<ObjectSearchMatch> SequenceMatches,
    IReadOnlyList<ObjectSearchMatch> EventMatches)
{
    public int TotalMatchCount =>
        Matches.Count + ProcedureMatches.Count + FunctionMatches.Count + TriggerMatches.Count + SequenceMatches.Count + EventMatches.Count;
}

public sealed record SchemaSearchResult(
    bool IsFiltered,
    int TotalMatchedTables,
    int TotalMatchedObjects,
    IReadOnlyList<SchemaSearchGroup> Groups);

/// <summary>
/// Pre-computed, contiguous-array in-memory index for instant Schema Explorer filtering and ranking.
/// Zero LINQ and zero regex on the search hot path.
/// </summary>
public sealed class SchemaSearchIndex
{
    private static readonly IReadOnlyList<IndexedColumn> EmptyColumns = [];
    private static readonly IReadOnlyList<TableSearchMatch> EmptyTableMatches = [];
    private static readonly IReadOnlyList<ObjectSearchMatch> EmptyObjectMatches = [];
    private static readonly IndexedSchemaObject[] EmptyIndexedObjects = [];
    private static readonly Comparison<TableSearchMatch> MatchComparison = CompareMatches;
    private static readonly Comparison<ObjectSearchMatch> ObjectMatchComparison = CompareObjectMatches;

    private readonly IndexedSchema[] _schemas;
    private readonly SchemaSearchResult _unfilteredResult;

    public int TotalTableCount { get; }
    public int TotalColumnCount { get; }
    public int TotalObjectCount { get; }

    private SchemaSearchIndex(IndexedSchema[] schemas, int totalTables, int totalColumns, int totalObjects)
    {
        _schemas = schemas;
        TotalTableCount = totalTables;
        TotalColumnCount = totalColumns;
        TotalObjectCount = totalObjects;

        var groups = new SchemaSearchGroup[schemas.Length];
        for (int s = 0; s < schemas.Length; s++)
        {
            var schema = schemas[s];
            var tables = schema.Tables;
            var matches = tables.Length == 0 ? EmptyTableMatches : BuildUnfilteredTableMatches(tables);
            groups[s] = new SchemaSearchGroup(
                schema,
                matches,
                BuildUnfilteredObjectMatches(schema.Procedures),
                BuildUnfilteredObjectMatches(schema.Functions),
                BuildUnfilteredObjectMatches(schema.Triggers),
                BuildUnfilteredObjectMatches(schema.Sequences),
                BuildUnfilteredObjectMatches(schema.Events));
        }

        _unfilteredResult = new SchemaSearchResult(
            IsFiltered: false,
            TotalMatchedTables: totalTables,
            TotalMatchedObjects: totalObjects,
            Groups: groups);
    }

    private static TableSearchMatch[] BuildUnfilteredTableMatches(IndexedTable[] tables)
    {
        var matches = new TableSearchMatch[tables.Length];
        for (int t = 0; t < tables.Length; t++)
            matches[t] = new TableSearchMatch(tables[t], MatchedByTableName: true, Score: 0, EmptyColumns);
        return matches;
    }

    private static IReadOnlyList<ObjectSearchMatch> BuildUnfilteredObjectMatches(IndexedSchemaObject[] objects)
    {
        if (objects.Length == 0)
            return EmptyObjectMatches;

        var matches = new ObjectSearchMatch[objects.Length];
        for (int i = 0; i < objects.Length; i++)
            matches[i] = new ObjectSearchMatch(objects[i], Score: 0);
        return matches;
    }

    public static SchemaSearchIndex Build(DatabaseSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var sourceSchemas = schema.Schemas;
        var indexedSchemas = new IndexedSchema[sourceSchemas.Count];
        int totalTables = 0;
        int totalColumns = 0;
        int totalObjects = 0;

        for (int s = 0; s < sourceSchemas.Count; s++)
        {
            var srcSchema = sourceSchemas[s];
            var srcTables = srcSchema.Tables;
            var indexedTables = srcTables.Count == 0 ? [] : new IndexedTable[srcTables.Count];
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
                    : (tbl.IsMaterializedView ? "mat. view" : (tbl.IsView ? "view" : $"{srcCols.Count} cols"));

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

            var indexedProcs = IndexRoutines(srcSchema.Name, srcSchema.Procedures, SchemaObjectKind.Procedure, "⚙");
            var indexedFuncs = IndexRoutines(srcSchema.Name, srcSchema.Functions, SchemaObjectKind.Function, "ƒ");
            var indexedTriggers = IndexTriggers(srcSchema.Name, srcSchema.Triggers);
            var indexedSeqs = IndexSequences(srcSchema.Name, srcSchema.Sequences);
            var indexedEvents = IndexEvents(srcSchema.Name, srcSchema.Events);

            int schemaObjectCount = indexedTables.Length
                + indexedProcs.Length
                + indexedFuncs.Length
                + indexedTriggers.Length
                + indexedSeqs.Length
                + indexedEvents.Length;
            totalObjects += schemaObjectCount;

            indexedSchemas[s] = new IndexedSchema(
                Name: srcSchema.Name,
                ObjectsSubtitle: $"{schemaObjectCount} objects",
                Tables: indexedTables,
                Procedures: indexedProcs,
                Functions: indexedFuncs,
                Triggers: indexedTriggers,
                Sequences: indexedSeqs,
                Events: indexedEvents);
        }

        return new SchemaSearchIndex(indexedSchemas, totalTables, totalColumns, totalObjects);
    }

    private static IndexedSchemaObject[] IndexRoutines(
        string schemaName,
        List<RoutineInfo> routines,
        SchemaObjectKind kind,
        string glyph)
    {
        if (routines.Count == 0)
            return EmptyIndexedObjects;

        var result = new IndexedSchemaObject[routines.Count];
        for (int i = 0; i < routines.Count; i++)
        {
            var r = routines[i];
            var qualified = string.IsNullOrEmpty(schemaName) ? r.Name : $"{schemaName}.{r.Name}";
            string subtitle;
            if (kind == SchemaObjectKind.Function && !string.IsNullOrWhiteSpace(r.ReturnType))
            {
                subtitle = string.IsNullOrWhiteSpace(r.Arguments)
                    ? $"→ {r.ReturnType}"
                    : $"({r.Arguments}) → {r.ReturnType}";
            }
            else
            {
                subtitle = string.IsNullOrWhiteSpace(r.Arguments) ? string.Empty : $"({r.Arguments})";
            }

            string detail = string.Join(' ', r.Arguments, r.ReturnType ?? string.Empty, r.Language ?? string.Empty);

            result[i] = new IndexedSchemaObject(
                Kind: kind,
                SchemaName: schemaName,
                Name: r.Name,
                QualifiedName: qualified,
                Subtitle: subtitle,
                IconGlyph: glyph,
                ParentTableName: null,
                SpecificIdentifier: r.SpecificName,
                SearchDetail: detail);
        }

        return result;
    }

    private static IndexedSchemaObject[] IndexTriggers(string schemaName, List<TriggerInfo> triggers)
    {
        if (triggers.Count == 0)
            return EmptyIndexedObjects;

        var result = new IndexedSchemaObject[triggers.Count];
        for (int i = 0; i < triggers.Count; i++)
        {
            var tg = triggers[i];
            var qualified = string.IsNullOrEmpty(schemaName) ? tg.Name : $"{schemaName}.{tg.Name}";
            var timingEvent = string.IsNullOrWhiteSpace(tg.Timing) && string.IsNullOrWhiteSpace(tg.Event)
                ? string.Empty
                : $"{tg.Timing} {tg.Event}".Trim();
            var subtitle = string.IsNullOrWhiteSpace(tg.TableName)
                ? timingEvent
                : (string.IsNullOrEmpty(timingEvent) ? $"ON {tg.TableName}" : $"{timingEvent} ON {tg.TableName}");
            var detail = string.Join(' ', tg.TableName, tg.Timing, tg.Event);

            result[i] = new IndexedSchemaObject(
                Kind: SchemaObjectKind.Trigger,
                SchemaName: schemaName,
                Name: tg.Name,
                QualifiedName: qualified,
                Subtitle: subtitle,
                IconGlyph: "⚡",
                ParentTableName: string.IsNullOrWhiteSpace(tg.TableName) ? null : tg.TableName,
                SpecificIdentifier: tg.SpecificName,
                SearchDetail: detail);
        }

        return result;
    }

    private static IndexedSchemaObject[] IndexSequences(string schemaName, List<SequenceInfo> sequences)
    {
        if (sequences.Count == 0)
            return EmptyIndexedObjects;

        var result = new IndexedSchemaObject[sequences.Count];
        for (int i = 0; i < sequences.Count; i++)
        {
            var seq = sequences[i];
            var qualified = string.IsNullOrEmpty(schemaName) ? seq.Name : $"{schemaName}.{seq.Name}";
            var subtitle = string.IsNullOrWhiteSpace(seq.DataType) ? "sequence" : seq.DataType;

            result[i] = new IndexedSchemaObject(
                Kind: SchemaObjectKind.Sequence,
                SchemaName: schemaName,
                Name: seq.Name,
                QualifiedName: qualified,
                Subtitle: subtitle,
                IconGlyph: "#",
                ParentTableName: null,
                SpecificIdentifier: null,
                SearchDetail: seq.DataType ?? string.Empty);
        }

        return result;
    }

    private static IndexedSchemaObject[] IndexEvents(string schemaName, List<EventInfo> events)
    {
        if (events.Count == 0)
            return EmptyIndexedObjects;

        var result = new IndexedSchemaObject[events.Count];
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            var qualified = string.IsNullOrEmpty(schemaName) ? ev.Name : $"{schemaName}.{ev.Name}";
            var subtitle = string.IsNullOrWhiteSpace(ev.Schedule)
                ? ev.Status
                : (string.IsNullOrWhiteSpace(ev.Status) ? ev.Schedule : $"{ev.Status} • {ev.Schedule}");
            var detail = string.Join(' ', ev.Status, ev.Schedule ?? string.Empty);

            result[i] = new IndexedSchemaObject(
                Kind: SchemaObjectKind.Event,
                SchemaName: schemaName,
                Name: ev.Name,
                QualifiedName: qualified,
                Subtitle: subtitle,
                IconGlyph: "🕒",
                ParentTableName: null,
                SpecificIdentifier: null,
                SearchDetail: detail);
        }

        return result;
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
        int totalMatchedObjects = 0;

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
                matches.Sort(MatchComparison);

            var procMatches = SearchObjectsSingleToken(schema.Procedures, token);
            var funcMatches = SearchObjectsSingleToken(schema.Functions, token);
            var triggerMatches = SearchObjectsSingleToken(schema.Triggers, token);
            var seqMatches = SearchObjectsSingleToken(schema.Sequences, token);
            var eventMatches = SearchObjectsSingleToken(schema.Events, token);

            int groupMatchCount = (matches?.Count ?? 0)
                + procMatches.Count
                + funcMatches.Count
                + triggerMatches.Count
                + seqMatches.Count
                + eventMatches.Count;

            if (groupMatchCount > 0)
            {
                groups ??= new List<SchemaSearchGroup>(_schemas.Length);
                groups.Add(new SchemaSearchGroup(
                    schema,
                    matches is null ? EmptyTableMatches : matches,
                    procMatches,
                    funcMatches,
                    triggerMatches,
                    seqMatches,
                    eventMatches));
                totalMatchedTables += matches?.Count ?? 0;
                totalMatchedObjects += groupMatchCount;
            }
        }

        return new SchemaSearchResult(
            IsFiltered: true,
            TotalMatchedTables: totalMatchedTables,
            TotalMatchedObjects: totalMatchedObjects,
            Groups: groups is null ? [] : groups);
    }

    private SchemaSearchResult SearchMultiToken(string[] tokens)
    {
        List<SchemaSearchGroup>? groups = null;
        int totalMatchedTables = 0;
        int totalMatchedObjects = 0;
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
                matches.Sort(MatchComparison);

            var procMatches = SearchObjectsMultiToken(schema.Procedures, tokens);
            var funcMatches = SearchObjectsMultiToken(schema.Functions, tokens);
            var triggerMatches = SearchObjectsMultiToken(schema.Triggers, tokens);
            var seqMatches = SearchObjectsMultiToken(schema.Sequences, tokens);
            var eventMatches = SearchObjectsMultiToken(schema.Events, tokens);

            int groupMatchCount = (matches?.Count ?? 0)
                + procMatches.Count
                + funcMatches.Count
                + triggerMatches.Count
                + seqMatches.Count
                + eventMatches.Count;

            if (groupMatchCount > 0)
            {
                groups ??= new List<SchemaSearchGroup>(_schemas.Length);
                groups.Add(new SchemaSearchGroup(
                    schema,
                    matches is null ? EmptyTableMatches : matches,
                    procMatches,
                    funcMatches,
                    triggerMatches,
                    seqMatches,
                    eventMatches));
                totalMatchedTables += matches?.Count ?? 0;
                totalMatchedObjects += groupMatchCount;
            }
        }

        return new SchemaSearchResult(
            IsFiltered: true,
            TotalMatchedTables: totalMatchedTables,
            TotalMatchedObjects: totalMatchedObjects,
            Groups: groups is null ? [] : groups);
    }

    private static IReadOnlyList<ObjectSearchMatch> SearchObjectsSingleToken(
        IndexedSchemaObject[] objects,
        string token)
    {
        if (objects.Length == 0)
            return EmptyObjectMatches;

        List<ObjectSearchMatch>? matches = null;
        for (int i = 0; i < objects.Length; i++)
        {
            var obj = objects[i];
            int score = ScoreNameMatch(obj.Name, obj.QualifiedName, token);
            if (score == 0
                && obj.SearchDetail.Length > 0
                && obj.SearchDetail.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score = 50;
            }

            if (score > 0)
            {
                matches ??= new List<ObjectSearchMatch>(8);
                matches.Add(new ObjectSearchMatch(obj, score));
            }
        }

        if (matches is null)
            return EmptyObjectMatches;

        matches.Sort(ObjectMatchComparison);
        return matches;
    }

    private static IReadOnlyList<ObjectSearchMatch> SearchObjectsMultiToken(
        IndexedSchemaObject[] objects,
        string[] tokens)
    {
        if (objects.Length == 0)
            return EmptyObjectMatches;

        List<ObjectSearchMatch>? matches = null;
        for (int i = 0; i < objects.Length; i++)
        {
            var obj = objects[i];
            int bestScore = 0;
            bool allMatched = true;

            for (int k = 0; k < tokens.Length; k++)
            {
                var tok = tokens[k];
                int score = ScoreNameMatch(obj.Name, obj.QualifiedName, tok);
                if (score == 0
                    && obj.SearchDetail.Length > 0
                    && obj.SearchDetail.Contains(tok, StringComparison.OrdinalIgnoreCase))
                {
                    score = 50;
                }

                if (score == 0)
                {
                    allMatched = false;
                    break;
                }

                if (score > bestScore)
                    bestScore = score;
            }

            if (allMatched)
            {
                matches ??= new List<ObjectSearchMatch>(8);
                matches.Add(new ObjectSearchMatch(obj, bestScore));
            }
        }

        if (matches is null)
            return EmptyObjectMatches;

        matches.Sort(ObjectMatchComparison);
        return matches;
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

    private static int CompareObjectMatches(ObjectSearchMatch a, ObjectSearchMatch b)
    {
        int scoreCmp = b.Score.CompareTo(a.Score);
        if (scoreCmp != 0)
            return scoreCmp;

        return string.Compare(a.Object.Name, b.Object.Name, StringComparison.OrdinalIgnoreCase);
    }
}
