using DbSharper.Core.Models;
using DbSharper.Core.Platform;
using DbSharper.Core.Providers;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqliteFileHelperTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_sqlite_file_tests_{Guid.NewGuid():N}");

    public SqliteFileHelperTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ValidateFile_RealSqliteDatabase_ValidatesWithSqliteAndCustomExtension()
    {
        var sqlitePath = Path.Combine(_tempDir, "sample.sqlite");
        DemoDatabaseCreator.CreateSampleDatabase(sqlitePath);

        var result1 = SqliteFileHelper.ValidateFile(sqlitePath);
        Assert.True(result1.IsValid);
        Assert.Equal(Path.GetFullPath(sqlitePath), result1.NormalizedPath);
        Assert.Null(result1.ErrorMessage);

        var customExtPath = Path.Combine(_tempDir, "sample.dat");
        File.Copy(sqlitePath, customExtPath);

        var result2 = SqliteFileHelper.ValidateFile(customExtPath);
        Assert.True(result2.IsValid);
        Assert.Equal(Path.GetFullPath(customExtPath), result2.NormalizedPath);

        var noExtPath = Path.Combine(_tempDir, "sqlite_no_ext");
        File.Copy(sqlitePath, noExtPath);

        var result3 = SqliteFileHelper.ValidateFile(noExtPath);
        Assert.True(result3.IsValid);
        Assert.Equal(Path.GetFullPath(noExtPath), result3.NormalizedPath);
    }

    [Fact]
    public void ValidateFile_ZeroByteFile_AcceptsKnownSqliteExtensionsAndRejectsOthers()
    {
        var emptyDb = Path.Combine(_tempDir, "empty.db");
        File.WriteAllBytes(emptyDb, []);

        var emptySqlite = Path.Combine(_tempDir, "empty.sqlite");
        File.WriteAllBytes(emptySqlite, []);

        var emptyTxt = Path.Combine(_tempDir, "empty.txt");
        File.WriteAllBytes(emptyTxt, []);

        Assert.True(SqliteFileHelper.ValidateFile(emptyDb).IsValid);
        Assert.True(SqliteFileHelper.ValidateFile(emptySqlite).IsValid);

        var txtResult = SqliteFileHelper.ValidateFile(emptyTxt);
        Assert.False(txtResult.IsValid);
        Assert.Contains("empty file", txtResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateFile_NonSqliteShortMissingAndDirectory_AreRejected()
    {
        var textFile = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(textFile, "SELECT * FROM users;");
        var textResult = SqliteFileHelper.ValidateFile(textFile);
        Assert.False(textResult.IsValid);
        Assert.Contains("not a valid SQLite 3", textResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var shortBinary = Path.Combine(_tempDir, "tiny.sqlite");
        File.WriteAllBytes(shortBinary, [1, 2, 3, 4, 5]);
        var shortResult = SqliteFileHelper.ValidateFile(shortBinary);
        Assert.False(shortResult.IsValid);

        var missingPath = Path.Combine(_tempDir, "missing.sqlite");
        var missingResult = SqliteFileHelper.ValidateFile(missingPath);
        Assert.False(missingResult.IsValid);
        Assert.Contains("not found", missingResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var dirResult = SqliteFileHelper.ValidateFile(_tempDir);
        Assert.False(dirResult.IsValid);
        Assert.Contains("directories", dirResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtractFilePathsFromArgs_HandlesFlagsQuotedPathsFileUrisAndDuplicates()
    {
        var db1 = Path.Combine(_tempDir, "my app.sqlite");
        var fileUri = new Uri(db1).AbsoluteUri;
        var args = new[]
        {
            "--new-window",
            "-v",
            $"\"{db1}\"",
            fileUri,
            "--",
            "-literal-name.db"
        };

        var extracted = SqliteFileHelper.ExtractFilePathsFromArgs(args);

        Assert.Equal(2, extracted.Count);
        Assert.Equal(Path.GetFullPath(db1), extracted[0]);
        Assert.Equal(Path.GetFullPath("-literal-name.db"), extracted[1]);
    }

    [Fact]
    public void ExtractFilePathsFromArgs_PreservesUnixStyleLeadingSlashPaths()
    {
        var extracted = SqliteFileHelper.ExtractFilePathsFromArgs(["/var/data/app.sqlite"]);
        Assert.Single(extracted);
        Assert.EndsWith("app.sqlite", extracted[0], StringComparison.Ordinal);
    }

    [Fact]
    public void FindMatchingProfile_MatchesRelativeAndDifferentSeparators_IgnoresNonSqlite()
    {
        var targetPath = Path.Combine(_tempDir, "sub", "data.sqlite");
        var relativeWithDotDot = Path.Combine(_tempDir, "sub", "..", "sub", "data.sqlite");
        var forwardSlashPath = targetPath.Replace('\\', '/');

        var profiles = new List<ConnectionProfile>
        {
            new() { Id = "pg", Name = "PG", Engine = DatabaseEngine.PostgreSql, FilePath = targetPath },
            new() { Id = "sq", Name = "Local", Engine = DatabaseEngine.Sqlite, FilePath = relativeWithDotDot }
        };

        var match = SqliteFileHelper.FindMatchingProfile(profiles, Path.GetFullPath(forwardSlashPath));
        Assert.NotNull(match);
        Assert.Equal("sq", match.Id);
    }

    [Fact]
    public void CreateDefaultProfile_DisambiguatesDuplicateNamesWithParentFolderAndSuffix()
    {
        var subA = Path.Combine(_tempDir, "alpha", "app.sqlite");
        var subB = Path.Combine(_tempDir, "beta", "app.sqlite");

        var first = SqliteFileHelper.CreateDefaultProfile(subA, []);
        Assert.Equal("app", first.Name);
        Assert.Equal(DatabaseEngine.Sqlite, first.Engine);
        Assert.Equal(EnvironmentKind.Development, first.Environment);
        Assert.Equal(AccessMode.ReadWriteSafe, first.AccessMode);

        var second = SqliteFileHelper.CreateDefaultProfile(subA, ["app"]);
        Assert.Equal("app (alpha)", second.Name);

        var third = SqliteFileHelper.CreateDefaultProfile(subA, ["app", "app (alpha)"]);
        Assert.Equal("app (alpha) (2)", third.Name);

        var otherFolder = SqliteFileHelper.CreateDefaultProfile(subB, ["app", "app (alpha)"]);
        Assert.Equal("app (beta)", otherFolder.Name);
    }

    [Fact]
    public void WindowsFileAssociationService_Helpers_FormatAndResolveCorrectly()
    {
        var exePath = Path.Combine(_tempDir, "DbSharper.exe");
        File.WriteAllBytes(exePath, []);

        Assert.Equal($"\"{exePath}\" \"%1\"", WindowsFileAssociationService.BuildOpenCommand(exePath));
        Assert.Equal($"\"{exePath}\",0", WindowsFileAssociationService.BuildIconValue(exePath));

        var resolvedDirect = WindowsFileAssociationService.ResolveExecutablePath(exePath, _tempDir);
        Assert.Equal(exePath, resolvedDirect.ExecutablePath);
        Assert.Null(resolvedDirect.WarningMessage);

        var dotnetFake = Path.Combine(_tempDir, "dotnet.exe");
        var resolvedFallback = WindowsFileAssociationService.ResolveExecutablePath(dotnetFake, _tempDir);
        Assert.Equal(exePath, resolvedFallback.ExecutablePath);
        Assert.Null(resolvedFallback.WarningMessage);

        var emptyDir = Path.Combine(_tempDir, "empty");
        Directory.CreateDirectory(emptyDir);
        var missingExe = WindowsFileAssociationService.ResolveExecutablePath(dotnetFake, emptyDir);
        Assert.Null(missingExe.ExecutablePath);
        Assert.Contains("DbSharper.exe", missingExe.WarningMessage, StringComparison.Ordinal);
    }
}
