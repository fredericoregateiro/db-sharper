namespace DbSharper.Core.Sql;

public enum GridNavigationCommand
{
    Left,
    Right,
    Up,
    Down,
    RowStart,
    RowEnd,
    GridStart,
    GridEnd,
    PageUp,
    PageDown
}

public static class ResultGridNavigationHelper
{
    public static (int RowIndex, int ColumnIndex) ComputeNextCell(
        int currentRow,
        int currentCol,
        int rowCount,
        int columnCount,
        GridNavigationCommand command,
        int pageSize = 10)
    {
        if (rowCount <= 0 || columnCount <= 0)
            return (-1, -1);

        int row = currentRow < 0 ? 0 : Math.Clamp(currentRow, 0, rowCount - 1);
        int col = currentCol < 0 ? -1 : Math.Clamp(currentCol, 0, columnCount - 1);
        int step = Math.Max(1, pageSize);

        return command switch
        {
            GridNavigationCommand.Left => (row, col < 0 ? 0 : Math.Max(0, col - 1)),
            GridNavigationCommand.Right => (row, col < 0 ? 0 : Math.Min(columnCount - 1, col + 1)),
            GridNavigationCommand.Up => (Math.Max(0, row - 1), col < 0 ? 0 : col),
            GridNavigationCommand.Down => (Math.Min(rowCount - 1, row + 1), col < 0 ? 0 : col),
            GridNavigationCommand.RowStart => (row, 0),
            GridNavigationCommand.RowEnd => (row, columnCount - 1),
            GridNavigationCommand.GridStart => (0, 0),
            GridNavigationCommand.GridEnd => (rowCount - 1, columnCount - 1),
            GridNavigationCommand.PageUp => (Math.Max(0, row - step), col < 0 ? 0 : col),
            GridNavigationCommand.PageDown => (Math.Min(rowCount - 1, row + step), col < 0 ? 0 : col),
            _ => (row, col < 0 ? 0 : col)
        };
    }
}
