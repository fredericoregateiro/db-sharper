using DbSharper.Core.Models;
using Xunit;

namespace DbSharper.Tests;

public sealed class ConnectionGroupingTests
{
    [Fact]
    public void ValidateGroupName_RejectsEmptyWhitespaceAndDuplicates_AndAllowsRenameToSameName()
    {
        var existing = new List<ConnectionGroup>
        {
            new() { Id = "g1", Name = "MOBILE" },
            new() { Id = "g2", Name = "DESKTOP" }
        };

        var empty = ConnectionGrouping.ValidateGroupName("", existing);
        Assert.False(empty.IsValid);
        Assert.NotNull(empty.ErrorMessage);

        var whitespace = ConnectionGrouping.ValidateGroupName("   \t  ", existing);
        Assert.False(whitespace.IsValid);
        Assert.NotNull(whitespace.ErrorMessage);

        var duplicate = ConnectionGrouping.ValidateGroupName("  mobile  ", existing);
        Assert.False(duplicate.IsValid);
        Assert.NotNull(duplicate.ErrorMessage);

        var selfRename = ConnectionGrouping.ValidateGroupName("  Mobile ", existing, excludeGroupId: "g1");
        Assert.True(selfRename.IsValid);
        Assert.Equal("Mobile", selfRename.NormalizedName);
        Assert.Null(selfRename.ErrorMessage);

        var selfRenameConflict = ConnectionGrouping.ValidateGroupName("desktop", existing, excludeGroupId: "g1");
        Assert.False(selfRenameConflict.IsValid);
        Assert.NotNull(selfRenameConflict.ErrorMessage);

        var validNew = ConnectionGrouping.ValidateGroupName("  STAGING  ", existing);
        Assert.True(validNew.IsValid);
        Assert.Equal("STAGING", validNew.NormalizedName);
        Assert.Null(validNew.ErrorMessage);
    }

    [Fact]
    public void CanDeleteGroup_BlocksWhenConnectionsAreAssociated_AndAllowsWhenEmpty()
    {
        var connections = new List<ConnectionProfile>
        {
            new() { Id = "c1", Name = "POS", GroupId = "g1" },
            new() { Id = "c2", Name = "SOLRIA", GroupId = "G2" },
            new() { Id = "c3", Name = "LOCAL", GroupId = null },
            new() { Id = "c4", Name = "API", GroupId = "g2" }
        };

        Assert.False(ConnectionGrouping.CanDeleteGroup("g1", connections, out int g1Count));
        Assert.Equal(1, g1Count);

        Assert.False(ConnectionGrouping.CanDeleteGroup("g2", connections, out int g2Count));
        Assert.Equal(2, g2Count);

        Assert.True(ConnectionGrouping.CanDeleteGroup("g3", connections, out int g3Count));
        Assert.Equal(0, g3Count);

        var blockedMsgSingle = ConnectionGrouping.GetDeleteBlockedMessage("MOBILE", 1);
        Assert.Contains("MOBILE", blockedMsgSingle);
        Assert.Contains("1 connection is", blockedMsgSingle);

        var blockedMsgMulti = ConnectionGrouping.GetDeleteBlockedMessage("DESKTOP", 2);
        Assert.Contains("DESKTOP", blockedMsgMulti);
        Assert.Contains("2 connections are", blockedMsgMulti);
    }

    [Fact]
    public void SanitizeOrphanedGroupIds_ClearsOnlyInvalidAndWhitespaceIds()
    {
        var groups = new List<ConnectionGroup>
        {
            new() { Id = "g1", Name = "MOBILE" },
            new() { Id = "g2", Name = "DESKTOP" }
        };

        var valid = new ConnectionProfile { Name = "POS", GroupId = "g1" };
        var validCaseInsensitive = new ConnectionProfile { Name = "SOLRIA", GroupId = "G2" };
        var orphan = new ConnectionProfile { Name = "ORPHAN", GroupId = "missing" };
        var blank = new ConnectionProfile { Name = "BLANK", GroupId = "   " };
        var ungrouped = new ConnectionProfile { Name = "ROOT", GroupId = null };

        var all = new List<ConnectionProfile> { valid, validCaseInsensitive, orphan, blank, ungrouped };

        Assert.True(ConnectionGrouping.SanitizeOrphanedGroupIds(groups, all));
        Assert.Equal("g1", valid.GroupId);
        Assert.Equal("G2", validCaseInsensitive.GroupId);
        Assert.Null(orphan.GroupId);
        Assert.Null(blank.GroupId);
        Assert.Null(ungrouped.GroupId);

        // Second pass should report no changes
        Assert.False(ConnectionGrouping.SanitizeOrphanedGroupIds(groups, all));
    }

    [Fact]
    public void CountGroupConnections_ComputesConnectedAndTotalCounts()
    {
        var connections = new List<ConnectionProfile>
        {
            new() { Id = "c1", Name = "POS", GroupId = "g1" },
            new() { Id = "c2", Name = "SOLRIA", GroupId = "g2" },
            new() { Id = "c3", Name = "SOLRIA-BK", GroupId = "g2" },
            new() { Id = "c4", Name = "SOLRIA-RO", GroupId = "g2" }
        };

        Assert.Equal((0, 0), ConnectionGrouping.CountGroupConnections("empty", connections, "c2"));
        Assert.Equal((0, 1), ConnectionGrouping.CountGroupConnections("g1", connections, "c2"));
        Assert.Equal((1, 1), ConnectionGrouping.CountGroupConnections("g1", connections, "c1"));
        Assert.Equal((1, 3), ConnectionGrouping.CountGroupConnections("g2", connections, "C2"));
        Assert.Equal((0, 3), ConnectionGrouping.CountGroupConnections("g2", connections, null));
    }

    [Fact]
    public void Clone_PreservesGroupFields()
    {
        var group = new ConnectionGroup { Id = "grp-1", Name = "MOBILE" };
        var groupClone = group.Clone();
        Assert.Equal(group.Id, groupClone.Id);
        Assert.Equal(group.Name, groupClone.Name);
        Assert.Equal(group.CreatedAtUtc, groupClone.CreatedAtUtc);

        var profile = new ConnectionProfile { Id = "p1", Name = "POS", GroupId = "grp-1" };
        var profileClone = profile.Clone();
        Assert.Equal("grp-1", profileClone.GroupId);
    }
}
