using DbSharper.Core.Models;
using Xunit;

namespace DbSharper.Tests;

public class CommandPaletteScorerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Score_EmptyOrWhitespaceQuery_ReturnsPositiveScore(string? query)
    {
        Assert.Equal(1, CommandPaletteSearch.Score(query, "local_maria", "localhost"));
    }

    [Fact]
    public void Score_RankingOrder_FollowsExpectedHierarchy()
    {
        int exact = CommandPaletteSearch.Score("users", "users");
        int prefix = CommandPaletteSearch.Score("users", "users_archive");
        int wordBoundary = CommandPaletteSearch.Score("users", "app_users");
        int substring = CommandPaletteSearch.Score("users", "myusersdata");
        int fuzzy = CommandPaletteSearch.Score("usrs", "users");
        int subtitlePrefix = CommandPaletteSearch.Score("local", "prod_db", "localhost");
        int subtitleBoundary = CommandPaletteSearch.Score("maria", "prod_db", "db_maria");
        int subtitleSubstring = CommandPaletteSearch.Score("maria", "prod_db", "mymariadb");
        int keywords = CommandPaletteSearch.Score("export", "Save CSV", "Current results", "export download csv");

        Assert.Equal(500, exact);
        Assert.Equal(400, prefix);
        Assert.Equal(300, wordBoundary);
        Assert.Equal(220, substring);
        Assert.InRange(fuzzy, 160, 190);
        Assert.Equal(140, subtitlePrefix);
        Assert.Equal(120, subtitleBoundary);
        Assert.Equal(100, subtitleSubstring);
        Assert.Equal(90, keywords);

        Assert.True(exact > prefix);
        Assert.True(prefix > wordBoundary);
        Assert.True(wordBoundary > substring);
        Assert.True(substring > fuzzy);
        Assert.True(fuzzy > subtitlePrefix);
        Assert.True(subtitlePrefix > subtitleBoundary);
        Assert.True(subtitleBoundary > subtitleSubstring);
        Assert.True(subtitleSubstring > keywords);
    }

    [Fact]
    public void Score_IsCaseInsensitive()
    {
        int lower = CommandPaletteSearch.Score("new connection", "New connection...");
        int upper = CommandPaletteSearch.Score("NEW CONNECTION", "New connection...");

        Assert.Equal(lower, upper);
        Assert.True(lower >= 400);
    }

    [Fact]
    public void Score_MultiToken_RequiresAllTokensAcrossTitleAndSubtitle()
    {
        int matchedBoth = CommandPaletteSearch.Score("local maria", "local_maria", "localhost");
        int matchedAcrossFields = CommandPaletteSearch.Score("pos sqlite", "pos", @"C:\data\sqlite\solria.db");
        int missedOne = CommandPaletteSearch.Score("pos postgres", "pos", @"C:\data\sqlite\solria.db");

        Assert.True(matchedBoth > matchedAcrossFields);
        Assert.True(matchedAcrossFields > 0);
        Assert.Equal(0, missedOne);
    }

    [Fact]
    public void Score_NonMatchingQuery_ReturnsZero()
    {
        Assert.Equal(0, CommandPaletteSearch.Score("zzzz", "local_maria", "localhost", "mysql mariadb"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void FormatCompactSqlPreview_EmptyInput_ReturnsEmpty(string? sql)
    {
        Assert.Equal(string.Empty, CommandPaletteSearch.FormatCompactSqlPreview(sql));
    }

    [Fact]
    public void FormatCompactSqlPreview_CollapsesWhitespaceAndNewlines()
    {
        const string sql = "  SELECT\r\n    id,\n\tname\n  FROM   users\n  WHERE  active = 1;  ";
        Assert.Equal("SELECT id, name FROM users WHERE active = 1;", CommandPaletteSearch.FormatCompactSqlPreview(sql));
    }

    [Fact]
    public void FormatCompactSqlPreview_TruncatesWithEllipsis()
    {
        const string sql = "SELECT id, name, email, created_at FROM users WHERE status = 'active' ORDER BY created_at DESC";
        var preview = CommandPaletteSearch.FormatCompactSqlPreview(sql, 28);

        Assert.EndsWith("…", preview);
        Assert.True(preview.Length <= 28);
    }
}
