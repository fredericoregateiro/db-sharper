using System.Text;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;
using Xunit;

namespace DbSharper.Tests;

public sealed class ScriptWorkspaceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_scripts_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void DatabaseScopeKey_NormalizesAndIsolatesConnectionsAndDatabases()
    {
        var disconnected = DatabaseScopeKey.Disconnected;
        Assert.True(disconnected.IsDisconnected);
        Assert.Equal("__disconnected__", disconnected.ToStorageKey());

        var conn1DbA = DatabaseScopeKey.ForConnection("conn1", "AppDb");
        var conn1DbALower = DatabaseScopeKey.ForConnection("CONN1", "appdb");
        var conn2DbA = DatabaseScopeKey.ForConnection("conn2", "AppDb");
        var conn1Server = DatabaseScopeKey.ForConnection("conn1", null);

        Assert.Equal(conn1DbA, conn1DbALower);
        Assert.Equal(conn1DbA.GetHashCode(), conn1DbALower.GetHashCode());
        Assert.NotEqual(conn1DbA, conn2DbA);
        Assert.NotEqual(conn1DbA, conn1Server);
        Assert.Equal("conn1::appdb", conn1DbA.ToStorageKey());
        Assert.Equal("conn1::__server__", conn1Server.ToStorageKey());

        Assert.True(DatabaseScopeKey.TryParse("__disconnected__", out var parsedDisconnected));
        Assert.Equal(disconnected, parsedDisconnected);

        Assert.True(DatabaseScopeKey.TryParse("conn1::appdb", out var parsedDb));
        Assert.Equal(conn1DbA, parsedDb);

        Assert.True(DatabaseScopeKey.TryParse("conn1::__server__", out var parsedServer));
        Assert.Equal(conn1Server, parsedServer);
    }

    [Fact]
    public void ScriptFileStore_WritesUtf8WithoutBom_ReadsExternalChanges_AndRejectsTraversal()
    {
        var store = new ScriptFileStore();
        var scriptsRoot = Path.Combine(_tempDir, "scripts");
        var relPath = "Local PG/analytics/daily_orders.sql";

        store.WriteScript(scriptsRoot, relPath, "SELECT * FROM orders; -- Ação");

        var fullPath = store.ResolveFullPath(scriptsRoot, relPath);
        var bytes = File.ReadAllBytes(fullPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("SELECT * FROM orders; -- Ação", Encoding.UTF8.GetString(bytes));

        // Simulate external edit outside the app
        File.WriteAllText(fullPath, "SELECT count(*) FROM orders;", new UTF8Encoding(false));
        Assert.True(store.TryReadScript(scriptsRoot, relPath, out var updatedSql));
        Assert.Equal("SELECT count(*) FROM orders;", updatedSql);

        // Reject path traversal
        Assert.Throws<InvalidOperationException>(() => store.ResolveFullPath(scriptsRoot, "../escape.sql"));
        Assert.False(store.TryReadScript(scriptsRoot, "../escape.sql", out _));
    }

    [Fact]
    public void ScriptFileStore_SanitizesSegmentsAndDisambiguatesCollisions()
    {
        Assert.Equal("orders_2026_q1", ScriptFileStore.SanitizeSegment("orders:2026/q1", "fallback"));
        Assert.Equal("_CON", ScriptFileStore.SanitizeSegment("CON", "fallback"));
        Assert.Equal("_NUL.txt", ScriptFileStore.SanitizeSegment("NUL.txt", "fallback"));
        Assert.Equal("my_report", ScriptFileStore.SanitizeScriptBaseName("my_report.SQL"));
        Assert.Equal("Query", ScriptFileStore.SanitizeScriptBaseName("   "));

        var store = new ScriptFileStore();
        var scriptsRoot = Path.Combine(_tempDir, "scripts");
        var session = new WorkspaceSession();

        var p1 = new ConnectionProfile { Id = "11111111aaaa", Name = "Main DB" };
        var p2 = new ConnectionProfile { Id = "22222222bbbb", Name = "Main DB" };

        var folder1 = store.EnsureConnectionFolderName(session, p1);
        var folder2 = store.EnsureConnectionFolderName(session, p2);
        Assert.Equal("Main DB", folder1);
        Assert.Equal("Main DB (22222222)", folder2);

        var scopeDir = store.GetScopeRelativeDirectory(session, DatabaseScopeKey.ForConnection(p1.Id, "sales"), p1);
        Assert.Equal("Main DB/sales", scopeDir);

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path1 = store.AllocateUniqueRelativePath(scriptsRoot, scopeDir, "Query 1", reserved);
        var path2 = store.AllocateUniqueRelativePath(scriptsRoot, scopeDir, "Query 1", reserved);
        Assert.Equal("Main DB/sales/Query 1.sql", path1);
        Assert.Equal("Main DB/sales/Query 1 (2).sql", path2);
    }

    [Fact]
    public void ScriptFileStore_RenameDeleteAndRenameConnectionFolder_UpdateDiskAndSession()
    {
        var store = new ScriptFileStore();
        var scriptsRoot = Path.Combine(_tempDir, "scripts");
        var profile = new ConnectionProfile { Id = "conn-1", Name = "Staging PG" };
        var session = new WorkspaceSession();
        var scope = DatabaseScopeKey.ForConnection(profile.Id, "app");
        var scopeDir = store.GetScopeRelativeDirectory(session, scope, profile);

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var relPath = store.AllocateUniqueRelativePath(scriptsRoot, scopeDir, "Query 1", reserved);
        store.WriteScript(scriptsRoot, relPath, "SELECT 1;");

        // Rename script
        var renamedRel = store.RenameScript(scriptsRoot, relPath, "monthly_kpis", reserved);
        Assert.Equal("Staging PG/app/monthly_kpis.sql", renamedRel);
        Assert.False(File.Exists(store.ResolveFullPath(scriptsRoot, relPath)));
        Assert.True(store.TryReadScript(scriptsRoot, renamedRel, out var content));
        Assert.Equal("SELECT 1;", content);

        // Save in session and rename connection folder
        session.Workspaces[scope.ToStorageKey()] = new DatabaseTabWorkspace
        {
            ConnectionId = profile.Id,
            DatabaseName = "app",
            Tabs = [new SavedTabState { Title = "monthly_kpis", RelativeFilePath = renamedRel }]
        };

        profile.Name = "Production PG";
        Assert.True(store.TryRenameConnectionFolder(scriptsRoot, session, profile));
        var movedRel = session.Workspaces[scope.ToStorageKey()].Tabs[0].RelativeFilePath!;
        Assert.Equal("Production PG/app/monthly_kpis.sql", movedRel);
        Assert.True(File.Exists(store.ResolveFullPath(scriptsRoot, movedRel)));

        // Delete script and verify empty parent dirs up to scriptsRoot are pruned
        store.DeleteScript(scriptsRoot, movedRel);
        Assert.False(File.Exists(store.ResolveFullPath(scriptsRoot, movedRel)));
        Assert.False(Directory.Exists(Path.Combine(scriptsRoot, "Production PG")));
        Assert.True(Directory.Exists(scriptsRoot));

        // Delete connection folder
        store.WriteScript(scriptsRoot, "Production PG/other/a.sql", "SELECT 2;");
        store.DeleteConnectionFolder(scriptsRoot, "Production PG");
        Assert.False(Directory.Exists(Path.Combine(scriptsRoot, "Production PG")));
    }

    [Fact]
    public void ScriptFileStore_DiscoversUntrackedExternalSqlFiles()
    {
        var store = new ScriptFileStore();
        var scriptsRoot = Path.Combine(_tempDir, "scripts");
        var scopeDir = "MyConn/orders";
        store.WriteScript(scriptsRoot, $"{scopeDir}/tracked.sql", "SELECT 1;");
        store.WriteScript(scriptsRoot, $"{scopeDir}/added_externally.sql", "SELECT 2;");
        File.WriteAllText(Path.Combine(scriptsRoot, "MyConn", "orders", "notes.txt"), "ignore me");

        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"{scopeDir}/tracked.sql"
        };

        var discovered = store.DiscoverUntrackedSqlFiles(scriptsRoot, scopeDir, tracked);
        var single = Assert.Single(discovered);
        Assert.Equal($"{scopeDir}/added_externally.sql", single);
    }

    [Fact]
    public void ScriptFileStore_MigratesLegacySessionIntoScopeAndSqlFiles()
    {
        var store = new ScriptFileStore();
        var scriptsRoot = Path.Combine(_tempDir, "scripts");
        var profile = new ConnectionProfile
        {
            Id = "pg-1",
            Name = "Local Postgres",
            Engine = DatabaseEngine.PostgreSql,
            Database = "defaultdb"
        };

        var session = new WorkspaceSession
        {
            ActiveConnectionId = profile.Id,
            ActiveTabIndex = 1,
            LastDatabasesByConnection = new Dictionary<string, string> { [profile.Id] = "billing" },
            Tabs =
            [
                new SavedTabState { Title = "Empty Tab", Sql = "   " },
                new SavedTabState { Title = "Invoices", Sql = "SELECT * FROM invoices;" }
            ]
        };

        Assert.True(store.MigrateLegacySessionIfNeeded(session, scriptsRoot, [profile]));
        Assert.Empty(session.Tabs);

        var scopeKey = DatabaseScopeKey.ForConnection(profile.Id, "billing").ToStorageKey();
        Assert.True(session.Workspaces.TryGetValue(scopeKey, out var ws));
        Assert.Equal(1, ws.ActiveTabIndex);
        Assert.Equal(2, ws.Tabs.Count);

        Assert.Null(ws.Tabs[0].RelativeFilePath);
        Assert.Null(ws.Tabs[0].Sql);

        Assert.Equal("Local Postgres/billing/Invoices.sql", ws.Tabs[1].RelativeFilePath);
        Assert.Null(ws.Tabs[1].Sql);
        Assert.True(store.TryReadScript(scriptsRoot, ws.Tabs[1].RelativeFilePath!, out var sql));
        Assert.Equal("SELECT * FROM invoices;", sql);
    }

    [Fact]
    public void ScriptFileStore_MigratesScriptsDirectoryAndRejectsNestedPaths()
    {
        var store = new ScriptFileStore();
        var oldRoot = Path.Combine(_tempDir, "old_scripts");
        var newRoot = Path.Combine(_tempDir, "new_scripts");
        var profile = new ConnectionProfile { Id = "c1", Name = "Demo" };
        var session = new WorkspaceSession();
        var scope = DatabaseScopeKey.ForConnection(profile.Id, "main");
        var scopeDir = store.GetScopeRelativeDirectory(session, scope, profile);
        var relPath = $"{scopeDir}/report.sql";

        store.WriteScript(oldRoot, relPath, "SELECT 42;");
        session.Workspaces[scope.ToStorageKey()] = new DatabaseTabWorkspace
        {
            ConnectionId = profile.Id,
            DatabaseName = "main",
            Tabs = [new SavedTabState { Title = "report", RelativeFilePath = relPath }]
        };

        // Reject nested directory
        var nestedResult = store.MigrateScriptsDirectory(session, oldRoot, Path.Combine(oldRoot, "nested"));
        Assert.False(nestedResult.Success);

        // Move to sibling folder
        var moveResult = store.MigrateScriptsDirectory(session, oldRoot, newRoot);
        Assert.True(moveResult.Success);
        Assert.Equal(1, moveResult.MovedCount);
        Assert.False(File.Exists(store.ResolveFullPath(oldRoot, relPath)));
        Assert.True(store.TryReadScript(newRoot, relPath, out var movedSql));
        Assert.Equal("SELECT 42;", movedSql);
    }

    [Fact]
    public void AppStorageService_RoundTripsWorkspaceSessionAndScriptsDirectorySetting()
    {
        var storage = new AppStorageService(_tempDir);
        var customScripts = Path.Combine(_tempDir, "custom_scripts");

        storage.SaveSettings(new AppSettings { ScriptsDirectory = $"  {customScripts}  " });
        var loadedSettings = storage.LoadSettings();
        Assert.Equal(customScripts, loadedSettings.ScriptsDirectory);
        Assert.Equal(customScripts, storage.GetEffectiveScriptsDirectory(loadedSettings));

        storage.SaveSettings(new AppSettings { ScriptsDirectory = "   " });
        var defaultSettings = storage.LoadSettings();
        Assert.Null(defaultSettings.ScriptsDirectory);
        Assert.Equal(storage.DefaultScriptsDirectory, storage.GetEffectiveScriptsDirectory(defaultSettings));

        var session = new WorkspaceSession
        {
            ActiveConnectionId = "conn-1",
            ConnectionFolderNames = new Dictionary<string, string> { ["conn-1"] = "My Conn" },
            Workspaces = new Dictionary<string, DatabaseTabWorkspace>
            {
                ["conn-1::app"] = new DatabaseTabWorkspace
                {
                    ConnectionId = "conn-1",
                    DatabaseName = "app",
                    ActiveTabIndex = 0,
                    Tabs =
                    [
                        new SavedTabState
                        {
                            Id = "tab-1",
                            Title = "Orders",
                            RelativeFilePath = "My Conn/app/Orders.sql",
                            ConnectionId = "conn-1",
                            DatabaseName = "app"
                        }
                    ]
                }
            }
        };

        storage.SaveSession(session);
        var loadedSession = storage.LoadSession();
        Assert.Equal("My Conn", loadedSession.ConnectionFolderNames["conn-1"]);
        var ws = loadedSession.Workspaces["conn-1::app"];
        var tab = Assert.Single(ws.Tabs);
        Assert.Equal("tab-1", tab.Id);
        Assert.Equal("Orders", tab.Title);
        Assert.Equal("My Conn/app/Orders.sql", tab.RelativeFilePath);
        Assert.Null(tab.Sql);
    }
}
