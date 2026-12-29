using DbSharper.Core.Maintenance;

namespace DbSharper.Core.Models;

public enum SchemaContextNodeKind
{
    Database,
    Schema,
    Table,
    View,
    Procedure,
    Function,
    Trigger,
    Sequence,
    Event,
    Column,
    Index,
    ForeignKey,
    Folder
}

public sealed record ConnectionContextMenuState(
    bool IsConnected,
    bool ShowConnect,
    bool ShowDisconnect,
    bool ShowRefresh,
    bool ShowTestConnection,
    bool IsReadOnly,
    DatabaseEngine MaintenanceEngine,
    string? MaintenanceTargetDatabase,
    IReadOnlyList<MaintenanceOperationDescriptor> MaintenanceOperations)
{
    public bool ShowMaintenance => MaintenanceOperations.Count > 0;
}

public sealed record ConnectionGroupContextMenuState(
    int ConnectionCount,
    bool IsExpanded,
    string ToggleExpandLabel,
    bool CanMoveUp,
    bool CanMoveDown,
    bool CanDelete,
    string? DeleteDisabledTooltip);

public sealed record SchemaContextMenuState(
    bool CancelMenu,
    bool ShowConnectToDatabase,
    bool ShowRefreshSchema,
    bool ShowDatabaseTransferActions,
    bool ShowBrowseData,
    string BrowseDataLabel,
    bool ShowSelectTop100,
    string? CopyNameLabel,
    bool IsReadOnly,
    MaintenanceTargetScope? MaintenanceScope,
    string? MaintenanceTargetDatabase,
    IReadOnlyList<MaintenanceOperationDescriptor> MaintenanceOperations,
    string? ViewSqlLabel = null,
    string? CopySqlLabel = null)
{
    public bool ShowMaintenance => MaintenanceOperations.Count > 0;
}

public static class ContextMenuRules
{
    public static ConnectionContextMenuState BuildConnectionMenuState(
        ConnectionProfile profile,
        bool isConnected,
        DatabaseEngine? activeEffectiveEngine,
        string? activeDatabase)
    {
        var effectiveEngine = isConnected
            ? (activeEffectiveEngine ?? profile.Engine)
            : profile.Engine;

        string? targetDb = effectiveEngine == DatabaseEngine.Sqlite
            ? (string.IsNullOrWhiteSpace(profile.FilePath) ? null : Path.GetFileName(profile.FilePath))
            : (!string.IsNullOrWhiteSpace(isConnected ? activeDatabase : profile.Database)
                ? (isConnected ? activeDatabase : profile.Database)!.Trim()
                : null);

        var ops = effectiveEngine == DatabaseEngine.Sqlite
            ? (!string.IsNullOrWhiteSpace(profile.FilePath)
                ? DatabaseMaintenanceCatalog.GetOperations(effectiveEngine, MaintenanceTargetScope.Database)
                : [])
            : (!string.IsNullOrWhiteSpace(targetDb)
                ? DatabaseMaintenanceCatalog.GetOperations(effectiveEngine, MaintenanceTargetScope.Database)
                : []);

        return new ConnectionContextMenuState(
            IsConnected: isConnected,
            ShowConnect: !isConnected,
            ShowDisconnect: isConnected,
            ShowRefresh: isConnected,
            ShowTestConnection: !isConnected,
            IsReadOnly: profile.AccessMode == AccessMode.ReadOnly,
            MaintenanceEngine: effectiveEngine,
            MaintenanceTargetDatabase: targetDb,
            MaintenanceOperations: ops);
    }

    public static SchemaContextMenuState BuildSchemaNodeMenuState(
        SchemaContextNodeKind nodeKind,
        string? nodeSchemaName,
        string? nodeTableName,
        DatabaseEngine engine,
        string? activeDatabase,
        bool supportsDatabaseSwitching,
        AccessMode accessMode)
    {
        bool isReadOnly = accessMode == AccessMode.ReadOnly;

        switch (nodeKind)
        {
            case SchemaContextNodeKind.Folder:
                return new SchemaContextMenuState(
                    CancelMenu: true,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: []);

            case SchemaContextNodeKind.Database:
            {
                bool hasDbName = !string.IsNullOrWhiteSpace(nodeSchemaName);
                bool isActiveDb = hasDbName
                    && !string.IsNullOrWhiteSpace(activeDatabase)
                    && string.Equals(activeDatabase.Trim(), nodeSchemaName!.Trim(), StringComparison.OrdinalIgnoreCase);

                var ops = hasDbName
                    ? DatabaseMaintenanceCatalog.GetOperations(engine, MaintenanceTargetScope.Database)
                    : [];

                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: supportsDatabaseSwitching && hasDbName && !isActiveDb,
                    ShowRefreshSchema: isActiveDb,
                    ShowDatabaseTransferActions: hasDbName,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: hasDbName ? MaintenanceTargetScope.Database : null,
                    MaintenanceTargetDatabase: hasDbName ? nodeSchemaName!.Trim() : null,
                    MaintenanceOperations: ops);
            }

            case SchemaContextNodeKind.Schema:
            {
                var targetDb = string.IsNullOrWhiteSpace(activeDatabase) ? null : activeDatabase.Trim();
                bool canRunDbMaintenance = engine == DatabaseEngine.Sqlite || !string.IsNullOrWhiteSpace(targetDb);
                var ops = canRunDbMaintenance
                    ? DatabaseMaintenanceCatalog.GetOperations(engine, MaintenanceTargetScope.Database)
                    : [];

                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: true,
                    ShowDatabaseTransferActions: true,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: canRunDbMaintenance ? MaintenanceTargetScope.Database : null,
                    MaintenanceTargetDatabase: targetDb,
                    MaintenanceOperations: ops);
            }

            case SchemaContextNodeKind.Table:
            {
                bool hasTable = !string.IsNullOrWhiteSpace(nodeTableName);
                var targetDb = string.IsNullOrWhiteSpace(activeDatabase) ? null : activeDatabase.Trim();
                bool canRunTableMaintenance = hasTable && (engine == DatabaseEngine.Sqlite || !string.IsNullOrWhiteSpace(targetDb));
                var ops = canRunTableMaintenance
                    ? DatabaseMaintenanceCatalog.GetOperations(engine, MaintenanceTargetScope.Table)
                    : [];

                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: hasTable,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: hasTable,
                    CopyNameLabel: hasTable ? "Copy Table Name" : null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: canRunTableMaintenance ? MaintenanceTargetScope.Table : null,
                    MaintenanceTargetDatabase: targetDb,
                    MaintenanceOperations: ops,
                    ViewSqlLabel: hasTable ? "View CREATE TABLE SQL" : null,
                    CopySqlLabel: hasTable ? "Copy CREATE TABLE SQL" : null);
            }

            case SchemaContextNodeKind.View:
            {
                bool hasTable = !string.IsNullOrWhiteSpace(nodeTableName);
                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: hasTable,
                    BrowseDataLabel: "Browse View Data",
                    ShowSelectTop100: hasTable,
                    CopyNameLabel: hasTable ? "Copy View Name" : null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: [],
                    ViewSqlLabel: hasTable ? "View CREATE VIEW SQL" : null,
                    CopySqlLabel: hasTable ? "Copy CREATE VIEW SQL" : null);
            }

            case SchemaContextNodeKind.Procedure:
                return BuildDdlObjectMenuState(nodeTableName, "Procedure", isReadOnly);

            case SchemaContextNodeKind.Function:
                return BuildDdlObjectMenuState(nodeTableName, "Function", isReadOnly);

            case SchemaContextNodeKind.Trigger:
                return BuildDdlObjectMenuState(nodeTableName, "Trigger", isReadOnly);

            case SchemaContextNodeKind.Sequence:
                return BuildDdlObjectMenuState(nodeTableName, "Sequence", isReadOnly);

            case SchemaContextNodeKind.Event:
                return BuildDdlObjectMenuState(nodeTableName, "Event", isReadOnly);

            case SchemaContextNodeKind.Column:
            {
                bool hasTable = !string.IsNullOrWhiteSpace(nodeTableName);
                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: hasTable,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: hasTable,
                    CopyNameLabel: "Copy Column Name",
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: []);
            }

            case SchemaContextNodeKind.Index:
                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: "Copy Index Name",
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: []);

            case SchemaContextNodeKind.ForeignKey:
                return new SchemaContextMenuState(
                    CancelMenu: false,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: "Copy Foreign Key Name",
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: []);

            default:
                return new SchemaContextMenuState(
                    CancelMenu: true,
                    ShowConnectToDatabase: false,
                    ShowRefreshSchema: false,
                    ShowDatabaseTransferActions: false,
                    ShowBrowseData: false,
                    BrowseDataLabel: "Browse Table Data",
                    ShowSelectTop100: false,
                    CopyNameLabel: null,
                    IsReadOnly: isReadOnly,
                    MaintenanceScope: null,
                    MaintenanceTargetDatabase: null,
                    MaintenanceOperations: []);
        }
    }

    private static SchemaContextMenuState BuildDdlObjectMenuState(
        string? objectName,
        string typeLabel,
        bool isReadOnly)
    {
        bool hasName = !string.IsNullOrWhiteSpace(objectName);
        return new SchemaContextMenuState(
            CancelMenu: !hasName,
            ShowConnectToDatabase: false,
            ShowRefreshSchema: false,
            ShowDatabaseTransferActions: false,
            ShowBrowseData: false,
            BrowseDataLabel: "Browse Table Data",
            ShowSelectTop100: false,
            CopyNameLabel: hasName ? $"Copy {typeLabel} Name" : null,
            IsReadOnly: isReadOnly,
            MaintenanceScope: null,
            MaintenanceTargetDatabase: null,
            MaintenanceOperations: [],
            ViewSqlLabel: hasName ? $"View {typeLabel} SQL" : null,
            CopySqlLabel: hasName ? $"Copy {typeLabel} SQL" : null);
    }

    public static ConnectionGroupContextMenuState BuildConnectionGroupMenuState(
        string groupName,
        int connectionCount,
        bool isExpanded,
        int groupIndex,
        int totalGroupCount)
    {
        return new ConnectionGroupContextMenuState(
            ConnectionCount: connectionCount,
            IsExpanded: isExpanded,
            ToggleExpandLabel: isExpanded ? "Collapse" : "Expand",
            CanMoveUp: groupIndex > 0,
            CanMoveDown: groupIndex >= 0 && groupIndex < totalGroupCount - 1,
            CanDelete: connectionCount == 0,
            DeleteDisabledTooltip: connectionCount > 0
                ? ConnectionGrouping.GetDeleteBlockedMessage(groupName, connectionCount)
                : null);
    }

    public static bool IsOperationEnabled(MaintenanceOperationDescriptor op, bool isReadOnly) =>
        !isReadOnly || op.Safety == MaintenanceSafety.ReadOnly;
}
