using DbSharper.Core.Maintenance;
using DbSharper.Core.Models;
using Xunit;

namespace DbSharper.Tests;

public sealed class ContextMenuRulesTests
{
    [Fact]
    public void BuildConnectionMenuState_DisconnectedVsConnected_TogglesActionsProperly()
    {
        var profile = new ConnectionProfile
        {
            Name = "Local SQLite",
            Engine = DatabaseEngine.Sqlite,
            FilePath = @"C:\data\demo.sqlite"
        };

        var disconnected = ContextMenuRules.BuildConnectionMenuState(profile, isConnected: false, null, null);
        Assert.True(disconnected.ShowConnect);
        Assert.True(disconnected.ShowTestConnection);
        Assert.False(disconnected.ShowDisconnect);
        Assert.False(disconnected.ShowRefresh);
        Assert.True(disconnected.ShowMaintenance);
        Assert.Contains(disconnected.MaintenanceOperations, o => o.Kind == MaintenanceOperationKind.SqliteVacuum);
        Assert.Contains(disconnected.MaintenanceOperations, o => o.Kind == MaintenanceOperationKind.SqliteIntegrityCheck);

        var connected = ContextMenuRules.BuildConnectionMenuState(profile, isConnected: true, DatabaseEngine.Sqlite, "demo.sqlite");
        Assert.False(connected.ShowConnect);
        Assert.False(connected.ShowTestConnection);
        Assert.True(connected.ShowDisconnect);
        Assert.True(connected.ShowRefresh);
        Assert.True(connected.ShowMaintenance);
    }

    [Fact]
    public void BuildConnectionMenuState_ServerConnection_UsesEffectiveEngineAndTargetDatabase()
    {
        var profileWithoutDb = new ConnectionProfile
        {
            Name = "MySQL Server",
            Engine = DatabaseEngine.MySql,
            Host = "localhost",
            Port = 3306,
            Database = string.Empty
        };

        var disconnectedNoDb = ContextMenuRules.BuildConnectionMenuState(profileWithoutDb, isConnected: false, null, null);
        Assert.False(disconnectedNoDb.ShowMaintenance);
        Assert.Null(disconnectedNoDb.MaintenanceTargetDatabase);

        // Connected session detected MariaDB as effective engine and switched to "analytics"
        var connectedMaria = ContextMenuRules.BuildConnectionMenuState(
            profileWithoutDb,
            isConnected: true,
            activeEffectiveEngine: DatabaseEngine.MariaDb,
            activeDatabase: "analytics");

        Assert.False(connectedMaria.ShowConnect);
        Assert.True(connectedMaria.ShowDisconnect);
        Assert.True(connectedMaria.ShowMaintenance);
        Assert.Equal(DatabaseEngine.MariaDb, connectedMaria.MaintenanceEngine);
        Assert.Equal("analytics", connectedMaria.MaintenanceTargetDatabase);
        Assert.Contains(connectedMaria.MaintenanceOperations, o => o.Kind == MaintenanceOperationKind.MySqlOptimizeTables);
    }

    [Fact]
    public void BuildSchemaNodeMenuState_DatabaseNode_HidesConnectWhenAlreadyActive()
    {
        var inactiveDb = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Database,
            nodeSchemaName: "reporting",
            nodeTableName: null,
            engine: DatabaseEngine.PostgreSql,
            activeDatabase: "app_db",
            supportsDatabaseSwitching: true,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.False(inactiveDb.CancelMenu);
        Assert.True(inactiveDb.ShowConnectToDatabase);
        Assert.False(inactiveDb.ShowRefreshSchema);
        Assert.True(inactiveDb.ShowDatabaseTransferActions);
        Assert.True(inactiveDb.ShowMaintenance);
        Assert.Equal(MaintenanceTargetScope.Database, inactiveDb.MaintenanceScope);
        Assert.Equal("reporting", inactiveDb.MaintenanceTargetDatabase);

        var activeDb = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Database,
            nodeSchemaName: "app_db",
            nodeTableName: null,
            engine: DatabaseEngine.PostgreSql,
            activeDatabase: "APP_DB",
            supportsDatabaseSwitching: true,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.False(activeDb.ShowConnectToDatabase);
        Assert.True(activeDb.ShowRefreshSchema);
        Assert.True(activeDb.ShowDatabaseTransferActions);
        Assert.True(activeDb.ShowMaintenance);
    }

    [Fact]
    public void BuildSchemaNodeMenuState_SchemaTableViewColumnFolder_ReturnsContextAppropriateItems()
    {
        var schemaNode = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Schema,
            nodeSchemaName: "main",
            nodeTableName: null,
            engine: DatabaseEngine.Sqlite,
            activeDatabase: "demo.sqlite",
            supportsDatabaseSwitching: false,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.False(schemaNode.ShowConnectToDatabase);
        Assert.True(schemaNode.ShowRefreshSchema);
        Assert.True(schemaNode.ShowDatabaseTransferActions);
        Assert.True(schemaNode.ShowMaintenance);
        Assert.Equal(MaintenanceTargetScope.Database, schemaNode.MaintenanceScope);

        var tableNode = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Table,
            nodeSchemaName: "public",
            nodeTableName: "orders",
            engine: DatabaseEngine.PostgreSql,
            activeDatabase: "app_db",
            supportsDatabaseSwitching: true,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.False(tableNode.ShowConnectToDatabase);
        Assert.False(tableNode.ShowDatabaseTransferActions);
        Assert.False(tableNode.ShowRefreshSchema);
        Assert.True(tableNode.ShowBrowseData);
        Assert.Equal("Browse Table Data", tableNode.BrowseDataLabel);
        Assert.True(tableNode.ShowSelectTop100);
        Assert.Equal("View CREATE TABLE SQL", tableNode.ViewSqlLabel);
        Assert.Equal("Copy CREATE TABLE SQL", tableNode.CopySqlLabel);
        Assert.Equal("Copy Table Name", tableNode.CopyNameLabel);
        Assert.True(tableNode.ShowMaintenance);
        Assert.Equal(MaintenanceTargetScope.Table, tableNode.MaintenanceScope);

        var viewNode = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.View,
            nodeSchemaName: "public",
            nodeTableName: "v_order_summary",
            engine: DatabaseEngine.PostgreSql,
            activeDatabase: "app_db",
            supportsDatabaseSwitching: true,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.True(viewNode.ShowBrowseData);
        Assert.Equal("Browse View Data", viewNode.BrowseDataLabel);
        Assert.True(viewNode.ShowSelectTop100);
        Assert.Equal("View CREATE VIEW SQL", viewNode.ViewSqlLabel);
        Assert.Equal("Copy CREATE VIEW SQL", viewNode.CopySqlLabel);
        Assert.Equal("Copy View Name", viewNode.CopyNameLabel);
        Assert.False(viewNode.ShowMaintenance);

        var columnNode = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Column,
            nodeSchemaName: "main",
            nodeTableName: "orders",
            engine: DatabaseEngine.Sqlite,
            activeDatabase: "demo.sqlite",
            supportsDatabaseSwitching: false,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.Equal("Copy Column Name", columnNode.CopyNameLabel);
        Assert.True(columnNode.ShowBrowseData);
        Assert.True(columnNode.ShowSelectTop100);
        Assert.False(columnNode.ShowMaintenance);

        var folderNode = ContextMenuRules.BuildSchemaNodeMenuState(
            SchemaContextNodeKind.Folder,
            nodeSchemaName: null,
            nodeTableName: null,
            engine: DatabaseEngine.Sqlite,
            activeDatabase: "demo.sqlite",
            supportsDatabaseSwitching: false,
            accessMode: AccessMode.ReadWriteSafe);

        Assert.True(folderNode.CancelMenu);
    }

    [Theory]
    [InlineData(SchemaContextNodeKind.Procedure, "Procedure")]
    [InlineData(SchemaContextNodeKind.Function, "Function")]
    [InlineData(SchemaContextNodeKind.Trigger, "Trigger")]
    [InlineData(SchemaContextNodeKind.Sequence, "Sequence")]
    [InlineData(SchemaContextNodeKind.Event, "Event")]
    public void BuildSchemaNodeMenuState_NonTableObjects_ExposeViewCopySqlAndCopyName(
        SchemaContextNodeKind kind,
        string expectedLabel)
    {
        var state = ContextMenuRules.BuildSchemaNodeMenuState(
            kind,
            nodeSchemaName: "public",
            nodeTableName: "my_object",
            engine: DatabaseEngine.PostgreSql,
            activeDatabase: "app_db",
            supportsDatabaseSwitching: true,
            accessMode: AccessMode.ReadOnly);

        Assert.False(state.CancelMenu);
        Assert.False(state.ShowBrowseData);
        Assert.False(state.ShowSelectTop100);
        Assert.False(state.ShowMaintenance);
        Assert.Equal($"View {expectedLabel} SQL", state.ViewSqlLabel);
        Assert.Equal($"Copy {expectedLabel} SQL", state.CopySqlLabel);
        Assert.Equal($"Copy {expectedLabel} Name", state.CopyNameLabel);
    }

    [Fact]
    public void IsOperationEnabled_RespectsReadOnlyAccessMode()
    {
        var ops = DatabaseMaintenanceCatalog.GetOperations(DatabaseEngine.Sqlite, MaintenanceTargetScope.Database);
        var integrityCheck = ops.Single(o => o.Kind == MaintenanceOperationKind.SqliteIntegrityCheck);
        var vacuum = ops.Single(o => o.Kind == MaintenanceOperationKind.SqliteVacuum);

        Assert.True(ContextMenuRules.IsOperationEnabled(integrityCheck, isReadOnly: true));
        Assert.False(ContextMenuRules.IsOperationEnabled(vacuum, isReadOnly: true));
        Assert.True(ContextMenuRules.IsOperationEnabled(vacuum, isReadOnly: false));
    }

    [Fact]
    public void BuildConnectionGroupMenuState_BlocksDeleteWhenNonEmpty_AndSetsExpandAndReorderFlags()
    {
        var nonEmptyFirst = ContextMenuRules.BuildConnectionGroupMenuState(
            groupName: "MOBILE",
            connectionCount: 1,
            isExpanded: true,
            groupIndex: 0,
            totalGroupCount: 2);

        Assert.Equal(1, nonEmptyFirst.ConnectionCount);
        Assert.Equal("Collapse", nonEmptyFirst.ToggleExpandLabel);
        Assert.False(nonEmptyFirst.CanMoveUp);
        Assert.True(nonEmptyFirst.CanMoveDown);
        Assert.False(nonEmptyFirst.CanDelete);
        Assert.False(string.IsNullOrWhiteSpace(nonEmptyFirst.DeleteDisabledTooltip));
        Assert.Contains("MOBILE", nonEmptyFirst.DeleteDisabledTooltip);

        var emptyLast = ContextMenuRules.BuildConnectionGroupMenuState(
            groupName: "ARCHIVE",
            connectionCount: 0,
            isExpanded: false,
            groupIndex: 1,
            totalGroupCount: 2);

        Assert.Equal(0, emptyLast.ConnectionCount);
        Assert.Equal("Expand", emptyLast.ToggleExpandLabel);
        Assert.True(emptyLast.CanMoveUp);
        Assert.False(emptyLast.CanMoveDown);
        Assert.True(emptyLast.CanDelete);
        Assert.Null(emptyLast.DeleteDisabledTooltip);
    }
}
