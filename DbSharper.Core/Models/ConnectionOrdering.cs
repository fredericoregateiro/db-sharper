namespace DbSharper.Core.Models;

public static class ConnectionOrdering
{
    public static bool TryComputeMoveIndex(int count, int sourceIndex, int targetIndex, out int destinationIndex)
    {
        destinationIndex = -1;
        if (count <= 1 || sourceIndex < 0 || sourceIndex >= count)
            return false;

        var clamped = Math.Clamp(targetIndex, 0, count - 1);
        if (clamped == sourceIndex)
            return false;

        destinationIndex = clamped;
        return true;
    }

    public static bool TryComputeDropTargetIndex(
        int count,
        int sourceIndex,
        int targetIndex,
        bool insertAfter,
        out int destinationIndex)
    {
        destinationIndex = -1;
        if (count <= 1
            || sourceIndex < 0 || sourceIndex >= count
            || targetIndex < 0 || targetIndex >= count
            || sourceIndex == targetIndex)
        {
            return false;
        }

        int rawSlot = targetIndex + (insertAfter ? 1 : 0);
        int adjusted = sourceIndex < rawSlot ? rawSlot - 1 : rawSlot;
        adjusted = Math.Clamp(adjusted, 0, count - 1);

        if (adjusted == sourceIndex)
            return false;

        destinationIndex = adjusted;
        return true;
    }

    public static bool Move<T>(IList<T> items, int sourceIndex, int targetIndex)
    {
        if (!TryComputeMoveIndex(items.Count, sourceIndex, targetIndex, out var destinationIndex))
            return false;

        var item = items[sourceIndex];
        items.RemoveAt(sourceIndex);
        items.Insert(destinationIndex, item);
        return true;
    }
}
