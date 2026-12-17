using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlStatementSplitterTests
{
    [Fact]
    public void Split_IgnoresSemicolonsInsideQuotesCommentsAndDollarBlocks()
    {
        const string sql = """
            -- comment with ; semicolon
            SELECT 'hello;world' AS a, "col;name" FROM users;
            /* multi-line
               comment ; still comment */
            DO $$
            BEGIN
                PERFORM 1;
                PERFORM 2;
            END $$;
            SELECT `back;tick` FROM items;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(3, spans.Count);
        Assert.Contains("SELECT 'hello;world'", spans[0].Text);
        Assert.Contains("DO $$", spans[1].Text);
        Assert.StartsWith("SELECT `back;tick`", spans[2].Text);
    }

    [Fact]
    public void GetStatementAtCaret_SelectsStatementSurroundingCaret()
    {
        const string sql = "SELECT 1;\nSELECT 2;\nSELECT 3;";
        int pos = sql.IndexOf("SELECT 2", StringComparison.Ordinal) + 3;

        var current = SqlStatementSplitter.GetStatementAtCaret(sql, pos);
        Assert.Equal("SELECT 2", current);
    }

    [Fact]
    public void GetStatementsByStartLine_MapsMultiLineQueriesToFirstLine()
    {
        const string sql =
            "SELECT *\n" +
            "FROM `billing.document_headers`\n" +
            "WHERE OrganizationId = 2351\n" +
            "ORDER BY DocumentDate DESC\n" +
            "LIMIT 10;\n" +
            "\n" +
            "SELECT * FROM `org.devices`;\n";

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);

        Assert.Equal(2, byLine.Count);
        Assert.True(byLine.TryGetValue(1, out var first));
        Assert.StartsWith("SELECT *", first.Text);
        Assert.EndsWith("LIMIT 10", first.Text);

        Assert.True(byLine.TryGetValue(7, out var second));
        Assert.Equal("SELECT * FROM `org.devices`", second.Text);
    }

    [Fact]
    public void GetStatementsByStartLine_SkipsLeadingLineAndBlockComments()
    {
        const string sql =
            "-- leading line comment\n" +
            "/* block comment\n" +
            "   spanning lines */\n" +
            "SELECT 1;\n" +
            "\n" +
            "/* inline comment */ SELECT 2;\n" +
            "-- trailing comment only\n";

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);

        Assert.Equal(2, byLine.Count);
        Assert.True(byLine.ContainsKey(4));
        Assert.True(byLine.ContainsKey(6));
        Assert.False(byLine.ContainsKey(7));
    }

    [Fact]
    public void GetStatementsByStartLine_KeepsFirstStatementWhenMultipleShareLine()
    {
        const string sql = "SELECT 1; SELECT 2;\nSELECT 3;";

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);

        Assert.Equal(2, byLine.Count);
        Assert.Equal("SELECT 1", byLine[1].Text);
        Assert.Equal("SELECT 3", byLine[2].Text);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void GetStatementsByStartLine_HandlesAllLineEndingStyles(string eol)
    {
        string sql = $"SELECT 1;{eol}{eol}SELECT 2;{eol}";

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);

        Assert.Equal(2, byLine.Count);
        Assert.Equal("SELECT 1", byLine[1].Text);
        Assert.Equal("SELECT 2", byLine[3].Text);
    }

    [Fact]
    public void GetStatementsByStartLine_IgnoresSemicolonsInQuotesAndDollarBlocks()
    {
        const string sql =
            "SELECT 'a;b', \"c;d\", `e;f`;\n" +
            "DO $$\n" +
            "BEGIN\n" +
            "    PERFORM 1;\n" +
            "END $$;\n" +
            "SELECT 42;";

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);

        Assert.Equal(3, byLine.Count);
        Assert.True(byLine.ContainsKey(1));
        Assert.True(byLine.ContainsKey(2));
        Assert.True(byLine.ContainsKey(6));
    }

    [Fact]
    public void GetStatementsByStartLine_And_FindFirstExecutableIndex_HandleEmptyAndUnclosedComments()
    {
        Assert.Empty(SqlStatementSplitter.GetStatementsByStartLine(string.Empty));
        Assert.Empty(SqlStatementSplitter.GetStatementsByStartLine("   \n-- only comment\n/* block */"));

        const string unclosed = "  /* unclosed comment";
        Assert.Equal(unclosed.Length, SqlDialectHelper.FindFirstExecutableIndex(unclosed));
        Assert.Equal(string.Empty, SqlDialectHelper.StripLeadingCommentsAndWhitespace(unclosed));
    }
}
