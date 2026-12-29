namespace DbSharper.Core.Models;

public static class ConnectionGrouping
{
    public static string? NormalizeGroupName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        return name.Trim();
    }

    public static (bool IsValid, string? NormalizedName, string? ErrorMessage) ValidateGroupName(
        string? candidate,
        IEnumerable<ConnectionGroup> existingGroups,
        string? excludeGroupId = null)
    {
        var normalized = NormalizeGroupName(candidate);
        if (normalized is null)
            return (false, null, "Group name cannot be empty.");

        foreach (var group in existingGroups)
        {
            if (excludeGroupId is not null
                && string.Equals(group.Id, excludeGroupId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(group.Name.Trim(), normalized, StringComparison.OrdinalIgnoreCase))
                return (false, null, "A group with this name already exists.");
        }

        return (true, normalized, null);
    }

    public static bool CanDeleteGroup(
        string groupId,
        IEnumerable<ConnectionProfile> connections,
        out int associatedCount)
    {
        associatedCount = 0;
        if (string.IsNullOrWhiteSpace(groupId))
            return true;

        foreach (var conn in connections)
        {
            if (string.Equals(conn.GroupId, groupId, StringComparison.OrdinalIgnoreCase))
                associatedCount++;
        }

        return associatedCount == 0;
    }

    public static string GetDeleteBlockedMessage(string groupName, int associatedCount)
    {
        var noun = associatedCount == 1 ? "connection is" : "connections are";
        var pronoun = associatedCount == 1 ? "it" : "them";
        return $"Cannot delete group '{groupName}' while {associatedCount} {noun} assigned to it. Move or delete {pronoun} first.";
    }

    public static bool SanitizeOrphanedGroupIds(
        IEnumerable<ConnectionGroup> groups,
        IEnumerable<ConnectionProfile> connections)
    {
        var validIds = new HashSet<string>(
            groups.Select(g => g.Id).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);

        bool modified = false;
        foreach (var conn in connections)
        {
            if (!string.IsNullOrWhiteSpace(conn.GroupId) && !validIds.Contains(conn.GroupId))
            {
                conn.GroupId = null;
                modified = true;
            }
            else if (conn.GroupId is not null && string.IsNullOrWhiteSpace(conn.GroupId))
            {
                conn.GroupId = null;
                modified = true;
            }
        }

        return modified;
    }

    public static (int ConnectedCount, int TotalCount) CountGroupConnections(
        string groupId,
        IEnumerable<ConnectionProfile> connections,
        string? activeConnectionId)
    {
        int connected = 0;
        int total = 0;

        if (string.IsNullOrWhiteSpace(groupId))
            return (0, 0);

        foreach (var conn in connections)
        {
            if (!string.Equals(conn.GroupId, groupId, StringComparison.OrdinalIgnoreCase))
                continue;

            total++;
            if (!string.IsNullOrWhiteSpace(activeConnectionId)
                && string.Equals(conn.Id, activeConnectionId, StringComparison.OrdinalIgnoreCase))
            {
                connected++;
            }
        }

        return (connected, total);
    }
}
