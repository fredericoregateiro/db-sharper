using System.Text;
using DbSharper.Core.Export;
using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using DbSharper.Core.Storage;
using Xunit;

namespace DbSharper.Tests;

public sealed class StorageAndExportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_store_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void AppStorageService_RoundTripsConnectionsPasswordsHistoryAndSession()
    {
        var storage = new AppStorageService(_tempDir);
        var profile = new ConnectionProfile
        {
            Name = "Prod PG",
            Engine = DatabaseEngine.PostgreSql,
            Environment = EnvironmentKind.Production,
            AccessMode = AccessMode.ReadOnly,
            Host = "db.internal",
            Port = 5432,
            Database = "app",
            Username = "readonly"
        };

        storage.SetEncryptedPassword(profile, "super-secret-pw!");
        Assert.NotEqual("super-secret-pw!", profile.EncryptedPassword);

        storage.SaveConnections([profile]);
        var loaded = storage.LoadConnections();
        var item = Assert.Single(loaded);
        Assert.Equal("Prod PG", item.Name);
        Assert.Equal("super-secret-pw!", storage.DecryptPassword(item));

        storage.SaveSession(new WorkspaceSession
        {
            ActiveConnectionId = profile.Id,
            ActiveTabIndex = 0,
            LastDatabasesByConnection = new Dictionary<string, string> { [profile.Id] = "solria_web" },
            Tabs = [new SavedTabState { Title = "Tab 1", Sql = "SELECT 1;" }]
        });
        var session = storage.LoadSession();
        Assert.Equal(profile.Id, session.ActiveConnectionId);
        Assert.Equal("solria_web", session.LastDatabasesByConnection[profile.Id]);
        Assert.Single(session.Tabs);
    }

    [Fact]
    public void DataExporter_ExportsValidCsvAndJson()
    {
        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "id", Ordinal = 0 },
                new QueryColumn { Name = "note", Ordinal = 1 }
            ],
            Rows =
            [
                [1, "hello, \"world\""],
                [2, null]
            ]
        };

        using var sw = new StringWriter();
        DataExporter.ExportCsv(result, sw);
        var csv = sw.ToString();
        Assert.Contains("id,note", csv);
        Assert.Contains("1,\"hello, \"\"world\"\"\"", csv);
        Assert.Contains("2,", csv);

        using var ms = new MemoryStream();
        DataExporter.ExportJson(result, ms);
        var json = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("\"id\": 1", json);
        Assert.Contains("\"note\": null", json);
    }

    [Fact]
    public void AppStorageService_RoundTripsAppSettingsWithFontsAndTheme()
    {
        var storage = new AppStorageService(_tempDir);
        var saved = new AppSettings
        {
            ThemeName = "Tokyo Night",
            EditorFontFamily = "JetBrains Mono",
            EditorFontSize = 16.5,
            ResultGridFontFamily = "Consolas",
            ResultGridFontSize = 14.0,
            DefaultRowLimit = 250,
            ShowHistoryDrawer = true
        };

        storage.SaveSettings(saved);
        var loaded = storage.LoadSettings();

        Assert.Equal("Tokyo Night", loaded.ThemeName);
        Assert.Equal("JetBrains Mono", loaded.EditorFontFamily);
        Assert.Equal(16.5, loaded.EditorFontSize);
        Assert.Equal("Consolas", loaded.ResultGridFontFamily);
        Assert.Equal(14.0, loaded.ResultGridFontSize);
        Assert.Equal(250, loaded.DefaultRowLimit);
        Assert.True(loaded.ShowHistoryDrawer);
        Assert.False(loaded.UseLowMemoryRenderer);

        saved.UseLowMemoryRenderer = true;
        saved.QuoteAutocompleteIdentifiers = false;
        storage.SaveSettings(saved);
        var reloaded = storage.LoadSettings();
        Assert.True(reloaded.UseLowMemoryRenderer);
        Assert.False(reloaded.QuoteAutocompleteIdentifiers);

        reloaded.QuoteAutocompleteIdentifiers = true;
        storage.SaveSettings(reloaded);
        Assert.True(storage.LoadSettings().QuoteAutocompleteIdentifiers);
    }

    [Fact]
    public void AppStorageService_LoadsLegacySettingsWithFontDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(
            Path.Combine(_tempDir, "settings.json"),
            """{"themeName":"Light","defaultRowLimit":250}""");

        var storage = new AppStorageService(_tempDir);
        var loaded = storage.LoadSettings();

        Assert.Equal("Light", loaded.ThemeName);
        Assert.Equal(250, loaded.DefaultRowLimit);
        Assert.Equal(AppSettings.DefaultEditorFontFamily, loaded.EditorFontFamily);
        Assert.Equal(AppSettings.DefaultEditorFontSize, loaded.EditorFontSize);
        Assert.Equal(AppSettings.DefaultResultGridFontFamily, loaded.ResultGridFontFamily);
        Assert.Equal(AppSettings.DefaultResultGridFontSize, loaded.ResultGridFontSize);
        Assert.True(loaded.QuoteAutocompleteIdentifiers);
    }

    [Fact]
    public void AppSettings_NormalizeClampsFontSizesAndSanitizesEmptyFontNames()
    {
        var settings = new AppSettings
        {
            ThemeName = "   ",
            EditorFontFamily = "",
            EditorFontSize = 3.0,
            ResultGridFontFamily = "  Fira Code  ",
            ResultGridFontSize = 72.0,
            DefaultRowLimit = -10
        }.Normalize();

        Assert.Equal(AppSettings.DefaultThemeName, settings.ThemeName);
        Assert.Equal(AppSettings.DefaultEditorFontFamily, settings.EditorFontFamily);
        Assert.Equal(AppSettings.MinFontSize, settings.EditorFontSize);
        Assert.Equal("Fira Code", settings.ResultGridFontFamily);
        Assert.Equal(AppSettings.MaxFontSize, settings.ResultGridFontSize);
        Assert.Equal(500, settings.DefaultRowLimit);

        var invalidNumbers = new AppSettings
        {
            EditorFontSize = double.NaN,
            ResultGridFontSize = 0
        }.Normalize();

        Assert.Equal(AppSettings.DefaultEditorFontSize, invalidNumbers.EditorFontSize);
        Assert.Equal(AppSettings.DefaultResultGridFontSize, invalidNumbers.ResultGridFontSize);
    }

    [Fact]
    public void DataExporter_FormatJson_FormatsTypesUtf8AndEmptyResults()
    {
        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "id", Ordinal = 0 },
                new QueryColumn { Name = "u32", Ordinal = 1 },
                new QueryColumn { Name = "u64", Ordinal = 2 },
                new QueryColumn { Name = "price", Ordinal = 3 },
                new QueryColumn { Name = "active", Ordinal = 4 },
                new QueryColumn { Name = "city", Ordinal = 5 },
                new QueryColumn { Name = "created_at", Ordinal = 6 },
                new QueryColumn { Name = "raw", Ordinal = 7 },
                new QueryColumn { Name = "nullable", Ordinal = 8 }
            ],
            Rows =
            [
                [
                    96710,
                    (uint)42,
                    (ulong)9000000000,
                    19.95m,
                    true,
                    "São Paulo",
                    new DateTime(2026, 5, 10, 14, 30, 0),
                    new byte[] { 0xAB, 0xCD },
                    DBNull.Value
                ]
            ]
        };

        var json = DataExporter.FormatJson(result);
        Assert.Contains("\"id\": 96710", json);
        Assert.Contains("\"u32\": 42", json);
        Assert.Contains("\"u64\": 9000000000", json);
        Assert.Contains("\"price\": 19.95", json);
        Assert.Contains("\"active\": true", json);
        Assert.Contains("\"city\": \"São Paulo\"", json);
        Assert.DoesNotContain("\\u00e3", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"created_at\": \"2026-05-10 14:30:00\"", json);
        Assert.Contains("\"raw\": \"0xABCD\"", json);
        Assert.Contains("\"nullable\": null", json);

        var emptyResult = new QueryResult
        {
            Columns = [new QueryColumn { Name = "id", Ordinal = 0 }],
            Rows = []
        };
        Assert.Equal("[]", DataExporter.FormatJson(emptyResult));
    }

    [Fact]
    public void DataExporter_FormatJson_RespectsCustomRowOrderAndEffectiveRows()
    {
        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "id", Ordinal = 0 },
                new QueryColumn { Name = "name", Ordinal = 1 }
            ],
            Rows =
            [
                [1, "Alpha"],
                [2, "Beta"],
                [3, "Gamma"]
            ]
        };

        var orderedJson = DataExporter.FormatJson(result, rowIndices: [2, 0]);
        int gammaPos = orderedJson.IndexOf("\"Gamma\"", StringComparison.Ordinal);
        int alphaPos = orderedJson.IndexOf("\"Alpha\"", StringComparison.Ordinal);
        Assert.True(gammaPos >= 0 && alphaPos > gammaPos);
        Assert.DoesNotContain("\"Beta\"", orderedJson);

        object?[][] effectiveRows =
        [
            [1, "Alpha (edited)"],
            [4, "Delta"]
        ];
        var effectiveJson = DataExporter.FormatJson(result.Columns, effectiveRows);
        Assert.Contains("\"Alpha (edited)\"", effectiveJson);
        Assert.Contains("\"Delta\"", effectiveJson);
        Assert.DoesNotContain("\"Gamma\"", effectiveJson);
    }

    [Fact]
    public void AppStorageService_RoundTripsTabResultViewModeAndDefaultsLegacySessions()
    {
        var storage = new AppStorageService(_tempDir);
        storage.SaveSession(new WorkspaceSession
        {
            ActiveTabIndex = 0,
            Tabs =
            [
                new SavedTabState
                {
                    Title = "JSON Tab",
                    Sql = "SELECT 1;",
                    ResultViewMode = ResultViewMode.Json
                }
            ]
        });

        var loaded = storage.LoadSession();
        var tab = Assert.Single(loaded.Tabs);
        Assert.Equal(ResultViewMode.Json, tab.ResultViewMode);

        // Legacy session JSON without resultViewMode property
        File.WriteAllText(
            Path.Combine(_tempDir, "session.json"),
            """{"activeTabIndex":0,"tabs":[{"title":"Legacy","sql":"SELECT 1;"}]}""");

        var legacy = storage.LoadSession();
        var legacyTab = Assert.Single(legacy.Tabs);
        Assert.Equal(ResultViewMode.Table, legacyTab.ResultViewMode);
    }

    [Fact]
    public void AppStorageService_RoundTripsJsonFontAndCsvSettings_AndDefaultsLegacy()
    {
        var storage = new AppStorageService(_tempDir);
        var saved = new AppSettings
        {
            JsonEditorFontFamily = "Fira Code",
            JsonEditorFontSize = 15.0,
            CsvSeparator = "\t",
            CsvEncoding = CsvEncoding.Windows1252,
            CsvQuoteTextColumns = true
        };

        storage.SaveSettings(saved);
        var loaded = storage.LoadSettings();

        Assert.Equal("Fira Code", loaded.JsonEditorFontFamily);
        Assert.Equal(15.0, loaded.JsonEditorFontSize);
        Assert.Equal("\t", loaded.CsvSeparator);
        Assert.Equal(CsvEncoding.Windows1252, loaded.CsvEncoding);
        Assert.True(loaded.CsvQuoteTextColumns);

        // Legacy settings.json without JSON font and CSV properties
        File.WriteAllText(
            Path.Combine(_tempDir, "settings.json"),
            """{"themeName":"Dark","defaultRowLimit":100}""");

        var legacy = storage.LoadSettings();
        Assert.Equal(AppSettings.DefaultJsonEditorFontFamily, legacy.JsonEditorFontFamily);
        Assert.Equal(AppSettings.DefaultJsonEditorFontSize, legacy.JsonEditorFontSize);
        Assert.Equal(AppSettings.DefaultCsvSeparator, legacy.CsvSeparator);
        Assert.Equal(AppSettings.DefaultCsvEncoding, legacy.CsvEncoding);
        Assert.False(legacy.CsvQuoteTextColumns);
    }

    [Fact]
    public void AppSettings_NormalizeValidatesJsonFontAndCsvOptions()
    {
        var normalized = new AppSettings
        {
            JsonEditorFontFamily = "  ",
            JsonEditorFontSize = 99.0,
            CsvSeparator = ";extra",
            CsvEncoding = (CsvEncoding)999,
            CsvQuoteTextColumns = true
        }.Normalize();

        Assert.Equal(AppSettings.DefaultJsonEditorFontFamily, normalized.JsonEditorFontFamily);
        Assert.Equal(AppSettings.MaxFontSize, normalized.JsonEditorFontSize);
        Assert.Equal(";", normalized.CsvSeparator);
        Assert.Equal(AppSettings.DefaultCsvEncoding, normalized.CsvEncoding);
        Assert.True(normalized.CsvQuoteTextColumns);

        Assert.Equal("\t", AppSettings.NormalizeCsvSeparator("\t"));
        Assert.Equal(",", AppSettings.NormalizeCsvSeparator(""));
        Assert.Equal(",", AppSettings.NormalizeCsvSeparator("\""));
        Assert.Equal(",", AppSettings.NormalizeCsvSeparator("\r"));
        Assert.Equal(",", AppSettings.NormalizeCsvSeparator("\n"));
    }

    [Theory]
    [InlineData("VARCHAR(255)", true)]
    [InlineData("TEXT", true)]
    [InlineData("nvarchar(max)", true)]
    [InlineData("CHAR(2)", true)]
    [InlineData("character varying", true)]
    [InlineData("CLOB", true)]
    [InlineData("citext", true)]
    [InlineData("jsonb", true)]
    [InlineData("uuid", true)]
    [InlineData("INT", false)]
    [InlineData("BIGINT", false)]
    [InlineData("DECIMAL(10,2)", false)]
    [InlineData("BOOL", false)]
    [InlineData("DATETIME", false)]
    [InlineData("TIMESTAMP", false)]
    [InlineData("BLOB", false)]
    [InlineData("BYTEA", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ColumnTypeHelper_IsTextTypeName_ClassifiesColumnTypes(string? typeName, bool expected)
    {
        Assert.Equal(expected, ColumnTypeHelper.IsTextTypeName(typeName));
    }

    [Fact]
    public void DataExporter_ExportCsvAndRowToCsv_RespectsSeparatorAndTextQuoting()
    {
        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "id", DataTypeName = "INT", Ordinal = 0 },
                new QueryColumn { Name = "name", DataTypeName = "VARCHAR(100)", Ordinal = 1 },
                new QueryColumn { Name = "note", DataTypeName = "TEXT", Ordinal = 2 },
                new QueryColumn { Name = "amount", DataTypeName = "DECIMAL(10,2)", Ordinal = 3 },
                new QueryColumn { Name = "expr", DataTypeName = "", Ordinal = 4 },
                new QueryColumn { Name = "semi;col", DataTypeName = "TEXT", Ordinal = 5 }
            ],
            Rows =
            [
                [1, "Ada", "has \"quote\"", 12.5m, "fallback text", string.Empty],
                [2, null, DBNull.Value, 99m, 42, "ok"]
            ]
        };

        var options = new CsvExportOptions(Separator: ";", Encoding: CsvEncoding.Utf8, QuoteTextColumns: true);

        using var sw = new StringWriter();
        DataExporter.ExportCsv(result, sw, options);
        var lines = sw.ToString()
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lines.Length);
        Assert.Equal("id;name;note;amount;expr;\"semi;col\"", lines[0]);
        Assert.Equal("1;\"Ada\";\"has \"\"quote\"\"\";12.5;\"fallback text\";\"\"", lines[1]);
        Assert.Equal("2;;;99;42;\"ok\"", lines[2]);

        var singleRow = DataExporter.RowToCsv(result, result.Rows[0], options);
        Assert.Equal(lines[1], singleRow);

        var tabOptions = new CsvExportOptions(Separator: "\t", Encoding: CsvEncoding.Utf8, QuoteTextColumns: false);
        var tabRow = DataExporter.RowToCsv(result, [10, "plain", "a\tb", 5m, "x", "y"], tabOptions);
        Assert.Equal("10\tplain\t\"a\tb\"\t5\tx\ty", tabRow);
    }

    [Fact]
    public void DataExporter_ExportCsvStream_WritesSelectedEncodingAndBom()
    {
        var result = new QueryResult
        {
            Columns =
            [
                new QueryColumn { Name = "city", DataTypeName = "TEXT", Ordinal = 0 },
                new QueryColumn { Name = "currency", DataTypeName = "TEXT", Ordinal = 1 }
            ],
            Rows =
            [
                ["São Paulo", "€"]
            ]
        };

        // UTF-8 without BOM
        byte[] utf8Bytes = ExportToBytes(result, new CsvExportOptions(",", CsvEncoding.Utf8, false));
        Assert.False(utf8Bytes.Length >= 3 && utf8Bytes[0] == 0xEF && utf8Bytes[1] == 0xBB && utf8Bytes[2] == 0xBF);
        Assert.Contains("São Paulo,€", Encoding.UTF8.GetString(utf8Bytes));

        // UTF-8 with BOM
        byte[] utf8BomBytes = ExportToBytes(result, new CsvExportOptions(",", CsvEncoding.Utf8Bom, false));
        Assert.Equal((byte)0xEF, utf8BomBytes[0]);
        Assert.Equal((byte)0xBB, utf8BomBytes[1]);
        Assert.Equal((byte)0xBF, utf8BomBytes[2]);
        Assert.Contains("São Paulo,€", Encoding.UTF8.GetString(utf8BomBytes[3..]));

        // ISO-8859-1 (Latin-1)
        var latinResult = new QueryResult
        {
            Columns = [new QueryColumn { Name = "txt", DataTypeName = "TEXT", Ordinal = 0 }],
            Rows = [["ação"]]
        };
        byte[] latin1Bytes = ExportToBytes(latinResult, new CsvExportOptions(",", CsvEncoding.Iso88591, false));
        Assert.Equal("txt\r\nação\r\n".Replace("\r\n", Environment.NewLine), Encoding.Latin1.GetString(latin1Bytes));
        Assert.Contains((byte)0xE7, latin1Bytes); // 'ç' in Latin-1
        Assert.Contains((byte)0xE3, latin1Bytes); // 'ã' in Latin-1

        // Windows-1252 (supports Euro € at 0x80 and ã at 0xE3)
        byte[] cp1252Bytes = ExportToBytes(result, new CsvExportOptions(",", CsvEncoding.Windows1252, false));
        Assert.Contains((byte)0x80, cp1252Bytes); // '€' in CP1252
        Assert.Contains((byte)0xE3, cp1252Bytes); // 'ã' in CP1252

        // UTF-16 LE with BOM
        byte[] utf16Bytes = ExportToBytes(result, new CsvExportOptions(",", CsvEncoding.Utf16Le, false));
        Assert.Equal((byte)0xFF, utf16Bytes[0]);
        Assert.Equal((byte)0xFE, utf16Bytes[1]);
        Assert.Contains("São Paulo,€", Encoding.Unicode.GetString(utf16Bytes[2..]));
    }

    private static byte[] ExportToBytes(QueryResult result, CsvExportOptions options)
    {
        using var ms = new MemoryStream();
        DataExporter.ExportCsv(result, ms, options);
        return ms.ToArray();
    }

    [Fact]
    public void ConnectionOrdering_TryComputeMoveIndex_AndMove_HandlesValidAndBoundaryCases()
    {
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(0, 0, 0, out _));
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(1, 0, 0, out _));
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(3, -1, 1, out _));
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(3, 3, 1, out _));
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(3, 0, -1, out _));
        Assert.False(ConnectionOrdering.TryComputeMoveIndex(3, 2, 3, out _));

        Assert.True(ConnectionOrdering.TryComputeMoveIndex(3, 2, 0, out int destUp));
        Assert.Equal(0, destUp);

        Assert.True(ConnectionOrdering.TryComputeMoveIndex(3, 0, 5, out int destClamped));
        Assert.Equal(2, destClamped);

        var items = new List<string> { "A", "B", "C" };
        Assert.False(ConnectionOrdering.Move(items, 0, -1));
        Assert.False(ConnectionOrdering.Move(items, 2, 3));
        Assert.Equal(["A", "B", "C"], items);

        Assert.True(ConnectionOrdering.Move(items, 2, 0));
        Assert.Equal(["C", "A", "B"], items);

        Assert.True(ConnectionOrdering.Move(items, 0, 1));
        Assert.Equal(["A", "C", "B"], items);
    }

    [Fact]
    public void ConnectionOrdering_TryComputeDropTargetIndex_HandlesAllDragDirectionsAndNoOps()
    {
        // Out of range / invalid / same item
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(1, 0, 0, false, out _));
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, -1, 1, false, out _));
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, 1, 3, false, out _));
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, 1, 1, false, out _));
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, 1, 1, true, out _));

        // Adjacent no-op drops: dropping item 0 before item 1, or item 1 after item 0
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, 0, 1, insertAfter: false, out _));
        Assert.False(ConnectionOrdering.TryComputeDropTargetIndex(3, 1, 0, insertAfter: true, out _));

        // Dragging top -> down: item 0 after item 1 -> index 1
        Assert.True(ConnectionOrdering.TryComputeDropTargetIndex(3, 0, 1, insertAfter: true, out int dest1));
        Assert.Equal(1, dest1);

        // Dragging top -> down: item 0 before item 2 -> index 1
        Assert.True(ConnectionOrdering.TryComputeDropTargetIndex(3, 0, 2, insertAfter: false, out int dest2));
        Assert.Equal(1, dest2);

        // Dragging top -> down: item 0 after item 2 -> index 2
        Assert.True(ConnectionOrdering.TryComputeDropTargetIndex(3, 0, 2, insertAfter: true, out int dest3));
        Assert.Equal(2, dest3);

        // Dragging bottom -> up: item 2 before item 0 -> index 0
        Assert.True(ConnectionOrdering.TryComputeDropTargetIndex(3, 2, 0, insertAfter: false, out int dest4));
        Assert.Equal(0, dest4);

        // Dragging bottom -> up: item 2 after item 0 -> index 1
        Assert.True(ConnectionOrdering.TryComputeDropTargetIndex(3, 2, 0, insertAfter: true, out int dest5));
        Assert.Equal(1, dest5);
    }

    [Fact]
    public void AppStorageService_PreservesReorderedConnectionsOrder()
    {
        var storage = new AppStorageService(_tempDir);
        var profiles = new List<ConnectionProfile>
        {
            new() { Name = "SQLITE DESKTOP", Engine = DatabaseEngine.Sqlite, FilePath = "solria.db" },
            new() { Name = "MARIADB LOCAL", Engine = DatabaseEngine.MariaDb, Host = "localhost", Port = 3306 },
            new() { Name = "PROD", Engine = DatabaseEngine.MariaDb, Host = "94.46.168.180", Port = 3306 }
        };

        storage.SaveConnections(profiles);
        Assert.Equal(["SQLITE DESKTOP", "MARIADB LOCAL", "PROD"], storage.LoadConnections().Select(p => p.Name));

        Assert.True(ConnectionOrdering.Move(profiles, 2, 0));
        storage.SaveConnections(profiles);

        var reloaded = storage.LoadConnections();
        Assert.Equal(["PROD", "SQLITE DESKTOP", "MARIADB LOCAL"], reloaded.Select(p => p.Name));
    }

    [Fact]
    public void AppStorageService_RoundTripsConnectionGroupsProfileGroupIdAndCollapsedState_AndLoadsLegacy()
    {
        var storage = new AppStorageService(_tempDir);

        var mobile = new ConnectionGroup { Id = "grp-mobile", Name = "MOBILE" };
        var desktop = new ConnectionGroup { Id = "grp-desktop", Name = "DESKTOP" };
        storage.SaveConnectionGroups([mobile, desktop]);

        var loadedGroups = storage.LoadConnectionGroups();
        Assert.Equal(2, loadedGroups.Count);
        Assert.Equal(["MOBILE", "DESKTOP"], loadedGroups.Select(g => g.Name));
        Assert.Equal(["grp-mobile", "grp-desktop"], loadedGroups.Select(g => g.Id));

        var pos = new ConnectionProfile { Name = "POS", GroupId = mobile.Id };
        var solria = new ConnectionProfile { Name = "SOLRIA", GroupId = desktop.Id };
        var root = new ConnectionProfile { Name = "ROOT", GroupId = null };
        storage.SaveConnections([pos, solria, root]);

        var loadedConnections = storage.LoadConnections();
        Assert.Equal(mobile.Id, loadedConnections[0].GroupId);
        Assert.Equal(desktop.Id, loadedConnections[1].GroupId);
        Assert.Null(loadedConnections[2].GroupId);

        storage.SaveSession(new WorkspaceSession
        {
            CollapsedConnectionGroupIds = [mobile.Id]
        });
        var loadedSession = storage.LoadSession();
        Assert.Equal([mobile.Id], loadedSession.CollapsedConnectionGroupIds);

        // Legacy connections.json without groupId and session.json without collapsedConnectionGroupIds
        File.WriteAllText(
            Path.Combine(_tempDir, "connections.json"),
            """[{"id":"legacy1","name":"Legacy DB","engine":"Sqlite","filePath":"a.db"}]""");
        File.WriteAllText(
            Path.Combine(_tempDir, "session.json"),
            """{"activeTabIndex":0,"tabs":[]}""");

        var legacyConn = Assert.Single(storage.LoadConnections());
        Assert.Null(legacyConn.GroupId);

        var legacySession = storage.LoadSession();
        Assert.NotNull(legacySession.CollapsedConnectionGroupIds);
        Assert.Empty(legacySession.CollapsedConnectionGroupIds);
    }
}
