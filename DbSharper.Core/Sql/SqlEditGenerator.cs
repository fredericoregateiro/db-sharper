using System.Text;
using DbSharper.Core.Models;

namespace DbSharper.Core.Sql;

public static class SqlEditGenerator
{
    public static EditStagingSummary GenerateStatements(
        DatabaseEngine engine,
        QueryResult sourceResult,
        IReadOnlyCollection<PendingCellEdit> cellEdits,
        IReadOnlyCollection<PendingRowInsert> rowInserts,
        IReadOnlyCollection<int> deletedRowIndices)
    {
        if (string.IsNullOrWhiteSpace(sourceResult.SourceTable))
            throw new InvalidOperationException("Query result is not bound to a single editable table.");

        if (sourceResult.PrimaryKeyColumnIndices.Length == 0)
            throw new InvalidOperationException("Table has no primary key column in the result set; cannot generate safe UPDATE/DELETE statements.");

        var tableRef = SqlDialectHelper.QualifyTable(engine, sourceResult.SourceSchema, sourceResult.SourceTable);
        var statements = new List<string>();
        var deletedSet = deletedRowIndices.ToHashSet();

        // 1. Updates grouped by row (skip rows marked for deletion)
        var editsByRow = cellEdits
            .Where(e => !deletedSet.Contains(e.RowIndex) && e.RowIndex >= 0 && e.RowIndex < sourceResult.Rows.Count)
            .GroupBy(e => e.RowIndex)
            .OrderBy(g => g.Key);

        int updatedCellCount = 0;
        foreach (var group in editsByRow)
        {
            var originalRow = sourceResult.Rows[group.Key];
            var setClauses = new List<string>();

            foreach (var edit in group.OrderBy(x => x.ColumnIndex))
            {
                if (edit.ColumnIndex < 0 || edit.ColumnIndex >= sourceResult.Columns.Count)
                    continue;

                var col = sourceResult.Columns[edit.ColumnIndex];
                if (col.IsReadOnly)
                    continue;

                var colQuoted = SqlDialectHelper.QuoteIdentifier(engine, GetPhysicalColumnName(col));
                var valLiteral = edit.IsNull
                    ? "NULL"
                    : SqlDialectHelper.FormatLiteral(engine, edit.NewValue);
                setClauses.Add($"{colQuoted} = {valLiteral}");
                updatedCellCount++;
            }

            if (setClauses.Count == 0)
                continue;

            var whereClause = BuildPrimaryKeyWhere(engine, sourceResult.Columns, sourceResult.PrimaryKeyColumnIndices, originalRow);
            statements.Add($"UPDATE {tableRef} SET {string.Join(", ", setClauses)} WHERE {whereClause};");
        }

        // 2. Inserts
        int insertedRowCount = 0;
        foreach (var insert in rowInserts.OrderBy(i => i.TempRowIndex))
        {
            var cols = new List<string>();
            var vals = new List<string>();

            for (int c = 0; c < sourceResult.Columns.Count && c < insert.Values.Length; c++)
            {
                var col = sourceResult.Columns[c];
                if (col.IsReadOnly)
                    continue;

                var val = insert.Values[c];
                // Skip null PK columns on insert so auto-increment / identity / serial defaults work cleanly
                if (val is null && col.IsPrimaryKey)
                    continue;

                cols.Add(SqlDialectHelper.QuoteIdentifier(engine, GetPhysicalColumnName(col)));
                vals.Add(SqlDialectHelper.FormatLiteral(engine, val));
            }

            if (cols.Count > 0)
            {
                statements.Add($"INSERT INTO {tableRef} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", vals)});");
                insertedRowCount++;
            }
        }

        // 3. Deletes
        int deletedRowCount = 0;
        foreach (var rowIdx in deletedSet.OrderBy(i => i))
        {
            if (rowIdx < 0 || rowIdx >= sourceResult.Rows.Count)
                continue;

            var originalRow = sourceResult.Rows[rowIdx];
            var whereClause = BuildPrimaryKeyWhere(engine, sourceResult.Columns, sourceResult.PrimaryKeyColumnIndices, originalRow);
            statements.Add($"DELETE FROM {tableRef} WHERE {whereClause};");
            deletedRowCount++;
        }

        return new EditStagingSummary
        {
            UpdatedCellCount = updatedCellCount,
            InsertedRowCount = insertedRowCount,
            DeletedRowCount = deletedRowCount,
            Statements = statements
        };
    }

    private static string GetPhysicalColumnName(QueryColumn column) =>
        string.IsNullOrWhiteSpace(column.BaseColumnName) ? column.Name : column.BaseColumnName;

    private static string BuildPrimaryKeyWhere(
        DatabaseEngine engine,
        IReadOnlyList<QueryColumn> columns,
        int[] pkIndices,
        object?[] row)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pkIndices.Length; i++)
        {
            if (i > 0) sb.Append(" AND ");
            int pkColIdx = pkIndices[i];
            var colName = SqlDialectHelper.QuoteIdentifier(engine, GetPhysicalColumnName(columns[pkColIdx]));
            var pkVal = row[pkColIdx];
            if (pkVal is null || pkVal is DBNull)
                sb.Append($"{colName} IS NULL");
            else
                sb.Append($"{colName} = {SqlDialectHelper.FormatLiteral(engine, pkVal)}");
        }
        return sb.ToString();
    }
}
