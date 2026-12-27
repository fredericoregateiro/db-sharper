namespace DbSharper.Core.Sql;

public readonly record struct GridSelectionRange(int StartRow, int EndRow, int StartColumn, int EndColumn)
{
    public int RowCount => EndRow - StartRow + 1;
    public int ColumnCount => EndColumn - StartColumn + 1;
    public long CellCount => (long)RowCount * ColumnCount;

    public bool Contains(int row, int col) =>
        row >= StartRow && row <= EndRow && col >= StartColumn && col <= EndColumn;

    public bool Intersects(GridSelectionRange other) =>
        StartRow <= other.EndRow
        && EndRow >= other.StartRow
        && StartColumn <= other.EndColumn
        && EndColumn >= other.StartColumn;

    public static GridSelectionRange FromPoints(int r1, int c1, int r2, int c2) =>
        new(Math.Min(r1, r2), Math.Max(r1, r2), Math.Min(c1, c2), Math.Max(c1, c2));

    public static void Subtract(GridSelectionRange source, GridSelectionRange cut, List<GridSelectionRange> output)
    {
        if (!source.Intersects(cut))
        {
            output.Add(source);
            return;
        }

        int or1 = Math.Max(source.StartRow, cut.StartRow);
        int or2 = Math.Min(source.EndRow, cut.EndRow);
        int oc1 = Math.Max(source.StartColumn, cut.StartColumn);
        int oc2 = Math.Min(source.EndColumn, cut.EndColumn);

        // Top strip
        if (source.StartRow < or1)
            output.Add(new GridSelectionRange(source.StartRow, or1 - 1, source.StartColumn, source.EndColumn));

        // Bottom strip
        if (or2 < source.EndRow)
            output.Add(new GridSelectionRange(or2 + 1, source.EndRow, source.StartColumn, source.EndColumn));

        // Left strip
        if (source.StartColumn < oc1)
            output.Add(new GridSelectionRange(or1, or2, source.StartColumn, oc1 - 1));

        // Right strip
        if (oc2 < source.EndColumn)
            output.Add(new GridSelectionRange(or1, or2, oc2 + 1, source.EndColumn));
    }
}

public sealed class ResultGridSelectionModel
{
    private readonly List<GridSelectionRange> _committedRanges = [];
    private GridSelectionRange? _activeRange;

    public int AnchorRow { get; private set; } = -1;
    public int AnchorColumn { get; private set; } = -1;
    public int ActiveRow { get; private set; } = -1;
    public int ActiveColumn { get; private set; } = -1;

    public bool IsEmpty => _activeRange is null && _committedRanges.Count == 0;
    public bool HasSelection => !IsEmpty;

    public long SelectedCellCount
    {
        get
        {
            if (_committedRanges.Count == 0)
                return _activeRange?.CellCount ?? 0;

            if (_activeRange is null)
            {
                long sum = 0;
                for (int i = 0; i < _committedRanges.Count; i++)
                    sum += _committedRanges[i].CellCount;
                return sum;
            }

            var ranges = BuildEffectiveDisjointRanges();
            long total = 0;
            for (int i = 0; i < ranges.Count; i++)
                total += ranges[i].CellCount;
            return total;
        }
    }

    public bool IsCellSelected(int row, int col)
    {
        if (row < 0 || col < 0)
            return false;

        if (_activeRange is { } active && active.Contains(row, col))
            return true;

        for (int i = 0; i < _committedRanges.Count; i++)
        {
            if (_committedRanges[i].Contains(row, col))
                return true;
        }

        return false;
    }

    public bool HasSelectedCellInRow(int row)
    {
        if (row < 0)
            return false;

        if (_activeRange is { } active && row >= active.StartRow && row <= active.EndRow)
            return true;

        for (int i = 0; i < _committedRanges.Count; i++)
        {
            var r = _committedRanges[i];
            if (row >= r.StartRow && row <= r.EndRow)
                return true;
        }

        return false;
    }

    public bool HasSelectedCellInColumn(int col)
    {
        if (col < 0)
            return false;

        if (_activeRange is { } active && col >= active.StartColumn && col <= active.EndColumn)
            return true;

        for (int i = 0; i < _committedRanges.Count; i++)
        {
            var r = _committedRanges[i];
            if (col >= r.StartColumn && col <= r.EndColumn)
                return true;
        }

        return false;
    }

    public bool IsRowFullySelected(int row, int totalColumns)
    {
        if (row < 0 || totalColumns <= 0)
            return false;

        int lastCol = totalColumns - 1;
        if (_activeRange is { } active
            && row >= active.StartRow && row <= active.EndRow
            && active.StartColumn <= 0 && active.EndColumn >= lastCol)
        {
            return true;
        }

        var ranges = GetEffectiveDisjointRangesReadOnly();
        long coveredCols = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var r = ranges[i];
            if (row < r.StartRow || row > r.EndRow)
                continue;

            int c1 = Math.Max(0, r.StartColumn);
            int c2 = Math.Min(lastCol, r.EndColumn);
            if (c1 <= c2)
                coveredCols += c2 - c1 + 1;
        }

        return coveredCols >= totalColumns;
    }

    public bool IsColumnFullySelected(int col, int totalRows)
    {
        if (col < 0 || totalRows <= 0)
            return false;

        int lastRow = totalRows - 1;
        if (_activeRange is { } active
            && col >= active.StartColumn && col <= active.EndColumn
            && active.StartRow <= 0 && active.EndRow >= lastRow)
        {
            return true;
        }

        var ranges = GetEffectiveDisjointRangesReadOnly();
        long coveredRows = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var r = ranges[i];
            if (col < r.StartColumn || col > r.EndColumn)
                continue;

            int r1 = Math.Max(0, r.StartRow);
            int r2 = Math.Min(lastRow, r.EndRow);
            if (r1 <= r2)
                coveredRows += r2 - r1 + 1;
        }

        return coveredRows >= totalRows;
    }

    public int GetSelectedColumnCount(int totalRows, int totalColumns)
    {
        if (totalRows <= 0 || totalColumns <= 0 || IsEmpty)
            return 0;

        var intervals = CollectClampedColumnIntervals(totalRows, totalColumns);
        return CountMergedIntervals(intervals);
    }

    public void Clear()
    {
        _committedRanges.Clear();
        _activeRange = null;
        AnchorRow = -1;
        AnchorColumn = -1;
        ActiveRow = -1;
        ActiveColumn = -1;
    }

    public void SelectSingleCell(int row, int col)
    {
        if (row < 0 || col < 0)
        {
            Clear();
            return;
        }

        _committedRanges.Clear();
        AnchorRow = row;
        AnchorColumn = col;
        ActiveRow = row;
        ActiveColumn = col;
        _activeRange = new GridSelectionRange(row, row, col, col);
    }

    public void ExtendCellRangeTo(int row, int col)
    {
        if (row < 0 || col < 0)
            return;

        if (AnchorRow < 0 || AnchorColumn < 0)
        {
            SelectSingleCell(row, col);
            return;
        }

        ActiveRow = row;
        ActiveColumn = col;
        _activeRange = GridSelectionRange.FromPoints(AnchorRow, AnchorColumn, row, col);
    }

    public bool ToggleOrAddCell(int row, int col)
    {
        if (row < 0 || col < 0)
            return false;

        CommitActiveRange();
        var cellRange = new GridSelectionRange(row, row, col, col);

        if (IsCellSelected(row, col))
        {
            SubtractFromCommitted(cellRange);
            UpdateFocusAfterRemoval(row, col);
            return false;
        }

        AnchorRow = row;
        AnchorColumn = col;
        ActiveRow = row;
        ActiveColumn = col;
        _activeRange = cellRange;
        return true;
    }

    public void SelectRow(int row, int totalColumns)
    {
        if (row < 0 || totalColumns <= 0)
        {
            Clear();
            return;
        }

        _committedRanges.Clear();
        AnchorRow = row;
        AnchorColumn = 0;
        ActiveRow = row;
        ActiveColumn = 0;
        _activeRange = new GridSelectionRange(row, row, 0, totalColumns - 1);
    }

    public void ExtendRowRangeTo(int row, int totalColumns)
    {
        if (row < 0 || totalColumns <= 0)
            return;

        if (AnchorRow < 0)
        {
            SelectRow(row, totalColumns);
            return;
        }

        ActiveRow = row;
        if (ActiveColumn < 0 || ActiveColumn >= totalColumns)
            ActiveColumn = 0;

        int r1 = Math.Min(AnchorRow, row);
        int r2 = Math.Max(AnchorRow, row);
        _activeRange = new GridSelectionRange(r1, r2, 0, totalColumns - 1);
    }

    public bool ToggleOrAddRow(int row, int totalColumns)
    {
        if (row < 0 || totalColumns <= 0)
            return false;

        CommitActiveRange();
        var rowRange = new GridSelectionRange(row, row, 0, totalColumns - 1);

        if (IsRowFullySelected(row, totalColumns))
        {
            SubtractFromCommitted(rowRange);
            UpdateFocusAfterRemoval(row, 0);
            return false;
        }

        AnchorRow = row;
        AnchorColumn = 0;
        ActiveRow = row;
        ActiveColumn = 0;
        _activeRange = rowRange;
        return true;
    }

    public void SelectColumn(int col, int totalRows)
    {
        if (col < 0 || totalRows <= 0)
        {
            Clear();
            return;
        }

        _committedRanges.Clear();
        AnchorRow = 0;
        AnchorColumn = col;
        ActiveRow = 0;
        ActiveColumn = col;
        _activeRange = new GridSelectionRange(0, totalRows - 1, col, col);
    }

    public void ExtendColumnRangeTo(int col, int totalRows)
    {
        if (col < 0 || totalRows <= 0)
            return;

        if (AnchorColumn < 0)
        {
            SelectColumn(col, totalRows);
            return;
        }

        if (ActiveRow < 0 || ActiveRow >= totalRows)
            ActiveRow = 0;
        ActiveColumn = col;

        int c1 = Math.Min(AnchorColumn, col);
        int c2 = Math.Max(AnchorColumn, col);
        _activeRange = new GridSelectionRange(0, totalRows - 1, c1, c2);
    }

    public bool ToggleOrAddColumn(int col, int totalRows)
    {
        if (col < 0 || totalRows <= 0)
            return false;

        CommitActiveRange();
        var colRange = new GridSelectionRange(0, totalRows - 1, col, col);

        if (IsColumnFullySelected(col, totalRows))
        {
            SubtractFromCommitted(colRange);
            UpdateFocusAfterRemoval(0, col);
            return false;
        }

        AnchorRow = 0;
        AnchorColumn = col;
        ActiveRow = 0;
        ActiveColumn = col;
        _activeRange = colRange;
        return true;
    }

    public void SelectAll(int totalRows, int totalColumns)
    {
        if (totalRows <= 0 || totalColumns <= 0)
        {
            Clear();
            return;
        }

        _committedRanges.Clear();
        int focusRow = ActiveRow >= 0 && ActiveRow < totalRows ? ActiveRow : 0;
        int focusCol = ActiveColumn >= 0 && ActiveColumn < totalColumns ? ActiveColumn : 0;
        AnchorRow = 0;
        AnchorColumn = 0;
        ActiveRow = focusRow;
        ActiveColumn = focusCol;
        _activeRange = new GridSelectionRange(0, totalRows - 1, 0, totalColumns - 1);
    }

    public void CollapseToActiveCell()
    {
        if (ActiveRow < 0 || ActiveColumn < 0)
        {
            Clear();
            return;
        }

        SelectSingleCell(ActiveRow, ActiveColumn);
    }

    public void ClampToBounds(int totalRows, int totalColumns)
    {
        if (totalRows <= 0 || totalColumns <= 0)
        {
            Clear();
            return;
        }

        int maxRow = totalRows - 1;
        int maxCol = totalColumns - 1;

        for (int i = _committedRanges.Count - 1; i >= 0; i--)
        {
            if (TryClampRange(_committedRanges[i], maxRow, maxCol, out var clamped))
                _committedRanges[i] = clamped;
            else
                _committedRanges.RemoveAt(i);
        }

        if (_activeRange is { } active)
        {
            if (TryClampRange(active, maxRow, maxCol, out var clampedActive))
                _activeRange = clampedActive;
            else
                _activeRange = null;
        }

        if (IsEmpty)
        {
            Clear();
            return;
        }

        if (ActiveRow < 0 || ActiveColumn < 0 || !IsCellSelected(Math.Clamp(ActiveRow, 0, maxRow), Math.Clamp(ActiveColumn, 0, maxCol)))
        {
            var fallback = _activeRange ?? _committedRanges[^1];
            ActiveRow = fallback.StartRow;
            ActiveColumn = fallback.StartColumn;
        }
        else
        {
            ActiveRow = Math.Clamp(ActiveRow, 0, maxRow);
            ActiveColumn = Math.Clamp(ActiveColumn, 0, maxCol);
        }

        AnchorRow = AnchorRow < 0 ? ActiveRow : Math.Clamp(AnchorRow, 0, maxRow);
        AnchorColumn = AnchorColumn < 0 ? ActiveColumn : Math.Clamp(AnchorColumn, 0, maxCol);
    }

    public (int[] Rows, int[] Columns, bool IsUniformRectangle) GetSelectedRowAndColumnIndices(int totalRows, int totalColumns)
    {
        if (totalRows <= 0 || totalColumns <= 0 || IsEmpty)
            return ([], [], true);

        int maxRow = totalRows - 1;
        int maxCol = totalColumns - 1;

        if (_committedRanges.Count == 0 && _activeRange is { } single)
        {
            if (!TryClampRange(single, maxRow, maxCol, out var clamped))
                return ([], [], true);

            return (BuildContiguousRange(clamped.StartRow, clamped.EndRow), BuildContiguousRange(clamped.StartColumn, clamped.EndColumn), true);
        }

        var rowIntervals = new List<(int Start, int End)>(_committedRanges.Count + 1);
        var colIntervals = new List<(int Start, int End)>(_committedRanges.Count + 1);
        var disjoint = GetEffectiveDisjointRangesReadOnly();
        long cellCount = 0;

        for (int i = 0; i < disjoint.Count; i++)
        {
            if (!TryClampRange(disjoint[i], maxRow, maxCol, out var clamped))
                continue;

            rowIntervals.Add((clamped.StartRow, clamped.EndRow));
            colIntervals.Add((clamped.StartColumn, clamped.EndColumn));
            cellCount += clamped.CellCount;
        }

        if (cellCount == 0)
            return ([], [], true);

        var rows = ExpandMergedIntervals(rowIntervals);
        var cols = ExpandMergedIntervals(colIntervals);
        bool isUniform = cellCount == (long)rows.Length * cols.Length;
        return (rows, cols, isUniform);
    }

    private void CommitActiveRange()
    {
        if (_activeRange is not { } active)
            return;

        SubtractFromCommitted(active);
        _committedRanges.Add(active);
        _activeRange = null;
    }

    private void SubtractFromCommitted(GridSelectionRange cut)
    {
        if (_committedRanges.Count == 0)
            return;

        var next = new List<GridSelectionRange>(_committedRanges.Count + 4);
        for (int i = 0; i < _committedRanges.Count; i++)
            GridSelectionRange.Subtract(_committedRanges[i], cut, next);

        _committedRanges.Clear();
        _committedRanges.AddRange(next);
    }

    private void UpdateFocusAfterRemoval(int removedRow, int removedCol)
    {
        if (_committedRanges.Count == 0)
        {
            Clear();
            return;
        }

        if (ActiveRow == removedRow && ActiveColumn == removedCol || !IsCellSelected(ActiveRow, ActiveColumn))
        {
            var last = _committedRanges[^1];
            AnchorRow = last.StartRow;
            AnchorColumn = last.StartColumn;
            ActiveRow = last.StartRow;
            ActiveColumn = last.StartColumn;
        }
    }

    private List<GridSelectionRange> GetEffectiveDisjointRangesReadOnly()
    {
        if (_activeRange is null)
            return _committedRanges;

        if (_committedRanges.Count == 0)
            return [_activeRange.Value];

        return BuildEffectiveDisjointRanges();
    }

    private List<GridSelectionRange> BuildEffectiveDisjointRanges()
    {
        var result = new List<GridSelectionRange>(_committedRanges.Count + 4);
        if (_activeRange is not { } active)
        {
            result.AddRange(_committedRanges);
            return result;
        }

        for (int i = 0; i < _committedRanges.Count; i++)
            GridSelectionRange.Subtract(_committedRanges[i], active, result);

        result.Add(active);
        return result;
    }

    private List<(int Start, int End)> CollectClampedColumnIntervals(int totalRows, int totalColumns)
    {
        int maxRow = totalRows - 1;
        int maxCol = totalColumns - 1;
        var colIntervals = new List<(int Start, int End)>(_committedRanges.Count + 1);

        if (_activeRange is { } active && TryClampRange(active, maxRow, maxCol, out var clampedActive))
            colIntervals.Add((clampedActive.StartColumn, clampedActive.EndColumn));

        for (int i = 0; i < _committedRanges.Count; i++)
        {
            if (TryClampRange(_committedRanges[i], maxRow, maxCol, out var clamped))
                colIntervals.Add((clamped.StartColumn, clamped.EndColumn));
        }

        return colIntervals;
    }

    private static bool TryClampRange(GridSelectionRange range, int maxRow, int maxCol, out GridSelectionRange clamped)
    {
        int r1 = Math.Max(0, range.StartRow);
        int r2 = Math.Min(maxRow, range.EndRow);
        int c1 = Math.Max(0, range.StartColumn);
        int c2 = Math.Min(maxCol, range.EndColumn);

        if (r1 > r2 || c1 > c2)
        {
            clamped = default;
            return false;
        }

        clamped = new GridSelectionRange(r1, r2, c1, c2);
        return true;
    }

    private static int[] BuildContiguousRange(int start, int end)
    {
        int len = end - start + 1;
        var result = new int[len];
        for (int i = 0; i < len; i++)
            result[i] = start + i;
        return result;
    }

    private static List<(int Start, int End)> MergeIntervals(List<(int Start, int End)> intervals)
    {
        if (intervals.Count <= 1)
            return intervals;

        intervals.Sort(static (a, b) =>
        {
            int cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : a.End.CompareTo(b.End);
        });

        var merged = new List<(int Start, int End)>(intervals.Count);
        var current = intervals[0];
        for (int i = 1; i < intervals.Count; i++)
        {
            var next = intervals[i];
            if (next.Start <= current.End + 1)
            {
                if (next.End > current.End)
                    current = (current.Start, next.End);
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }
        merged.Add(current);
        return merged;
    }

    private static int CountMergedIntervals(List<(int Start, int End)> intervals)
    {
        if (intervals.Count == 0)
            return 0;

        var merged = MergeIntervals(intervals);
        int total = 0;
        for (int i = 0; i < merged.Count; i++)
            total += merged[i].End - merged[i].Start + 1;
        return total;
    }

    private static int[] ExpandMergedIntervals(List<(int Start, int End)> intervals)
    {
        if (intervals.Count == 0)
            return [];

        var merged = MergeIntervals(intervals);
        int total = 0;
        for (int i = 0; i < merged.Count; i++)
            total += merged[i].End - merged[i].Start + 1;

        var result = new int[total];
        int offset = 0;
        for (int i = 0; i < merged.Count; i++)
        {
            var (start, end) = merged[i];
            for (int v = start; v <= end; v++)
                result[offset++] = v;
        }
        return result;
    }
}
