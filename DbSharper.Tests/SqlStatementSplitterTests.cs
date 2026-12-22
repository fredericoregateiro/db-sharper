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

    [Fact]
    public void Split_MariaDbCreateOrReplaceFunction_KeepsCompoundBodyIntact()
    {
        const string sql = """
            CREATE OR REPLACE FUNCTION `fn_get_next_run`(
                cron_str TINYTEXT,
                last_run_time DATETIME
            ) RETURNS DATETIME 
              DETERMINISTIC
            BEGIN
                DECLARE v_minute_str, v_hour_str, v_dom_str, v_month_str, v_dow_str TINYTEXT;
                DECLARE next_run, search_end DATETIME;

                IF cron_str IS NULL OR last_run_time IS NULL THEN
                    RETURN NULL;
                END IF;

                -- For simplicity, assume cron parts are separated by a single space
                SET v_minute_str = SUBSTRING_INDEX(cron_str, ' ', 1);
                SET v_hour_str   = SUBSTRING_INDEX(SUBSTRING_INDEX(cron_str, ' ', 2), ' ', -1);
                SET v_dom_str    = SUBSTRING_INDEX(SUBSTRING_INDEX(cron_str, ' ', 3), ' ', -1);
                SET v_month_str  = SUBSTRING_INDEX(SUBSTRING_INDEX(cron_str, ' ', 4), ' ', -1);
                SET v_dow_str    = SUBSTRING_INDEX(SUBSTRING_INDEX(cron_str, ' ', 5), ' ', -1);

                IF (v_minute_str <> '*' AND (v_minute_str NOT BETWEEN 0 AND 59 OR v_minute_str <> TRUNCATE(v_minute_str, 0))) OR
                   (v_hour_str <> '*' AND (v_hour_str NOT BETWEEN 0 AND 23 OR v_hour_str <> TRUNCATE(v_hour_str, 0))) THEN
                    RETURN NULL;
                END IF;

                SET next_run = last_run_time + INTERVAL 1 MINUTE;
                SET search_end = last_run_time + INTERVAL 5 YEAR;

                WHILE next_run < search_end DO
                    IF NOT (
                        (v_dom_str = '*' OR DAYOFMONTH(next_run) = v_dom_str) AND
                        (v_month_str = '*' OR MONTH(next_run) = v_month_str) AND
                        (
                            v_dow_str = '*' OR
                            -- MariaDB DAYOFWEEK is 1=Sun, 2=Mon... | Cron is 0=Sun, 1=Mon...
                            -- We adjust for this by subtracting 1.
                            (DAYOFWEEK(next_run) - 1) = v_dow_str OR
                            -- Also handle the case where Sunday is represented as 7 in cron
                            (v_dow_str = '7' AND DAYOFWEEK(next_run) = 1)
                        )
                    ) THEN
                        -- Skip the rest of the day while preserving the original seconds.
                        SET next_run = next_run + INTERVAL (1440 - HOUR(next_run) * 60 - MINUTE(next_run)) MINUTE;
                    ELSEIF v_hour_str <> '*' AND HOUR(next_run) <> v_hour_str THEN
                        SET next_run = next_run + INTERVAL (60 - MINUTE(next_run)) MINUTE;
                    ELSEIF v_minute_str <> '*' AND MINUTE(next_run) <> v_minute_str THEN
                        SET next_run = next_run + INTERVAL 1 MINUTE;
                    ELSE
                        RETURN next_run;
                    END IF;
                END WHILE;

                RETURN NULL;
            END;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Single(spans);
        Assert.StartsWith("CREATE OR REPLACE FUNCTION", spans[0].Text);
        Assert.EndsWith("END", spans[0].Text);
        Assert.Contains("DECLARE v_minute_str", spans[0].Text);
        Assert.Contains("END WHILE;", spans[0].Text);

        int whileOffset = sql.IndexOf("WHILE next_run", StringComparison.Ordinal) + 5;
        var atCaret = SqlStatementSplitter.GetStatementAtCaret(sql, whileOffset);
        Assert.Equal(spans[0].Text, atCaret);

        var byLine = SqlStatementSplitter.GetStatementsByStartLine(sql);
        Assert.Single(byLine);
        Assert.True(byLine.ContainsKey(1));
    }

    [Fact]
    public void Split_NestedBeginLabeledBlocksAndLoops_SplitsTrailingSelect()
    {
        const string sql = """
            CREATE PROCEDURE p_complex()
            main_block: BEGIN
                DECLARE EXIT HANDLER FOR SQLEXCEPTION
                BEGIN
                    ROLLBACK;
                END;

                my_loop: LOOP
                    LEAVE my_loop;
                END LOOP;

                REPEAT
                    SET @x = 1;
                UNTIL @x = 1
                END REPEAT;

                FOR i IN 1..3 DO
                    SET @x = i;
                END FOR;
            END main_block;

            SELECT 1;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(2, spans.Count);
        Assert.StartsWith("CREATE PROCEDURE p_complex()", spans[0].Text);
        Assert.EndsWith("END main_block", spans[0].Text);
        Assert.Equal("SELECT 1", spans[1].Text);
    }

    [Fact]
    public void Split_CaseExpressionAndStatementAndDotQualifiedBeginEnd_InsideTrigger()
    {
        const string sql = """
            CREATE TRIGGER trg_demo
            BEFORE INSERT ON items
            FOR EACH ROW
            BEGIN
                SET NEW.status = CASE WHEN NEW.begin > NEW.end THEN 'invalid' ELSE 'ok' END;
                CASE NEW.kind
                    WHEN 1 THEN SET NEW.label = 'one';
                    ELSE SET NEW.label = 'other';
                END CASE;
            END;

            SELECT 2;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(2, spans.Count);
        Assert.StartsWith("CREATE TRIGGER trg_demo", spans[0].Text);
        Assert.EndsWith("END", spans[0].Text);
        Assert.Contains("END CASE;", spans[0].Text);
        Assert.Equal("SELECT 2", spans[1].Text);
    }

    [Fact]
    public void Split_SqliteTrigger_KeepsBodyIntact()
    {
        const string sql = """
            CREATE TRIGGER trg_audit AFTER INSERT ON orders
            FOR EACH ROW
            BEGIN
                INSERT INTO audit(msg) VALUES ('created');
                UPDATE counters SET total = total + 1;
            END;
            SELECT * FROM audit;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(2, spans.Count);
        Assert.StartsWith("CREATE TRIGGER trg_audit", spans[0].Text);
        Assert.EndsWith("END", spans[0].Text);
        Assert.Equal("SELECT * FROM audit", spans[1].Text);
    }

    [Fact]
    public void Split_StandaloneBeginNotAtomic_AndPostgresBeginAtomic()
    {
        const string sql = """
            BEGIN NOT ATOMIC
                DECLARE x INT DEFAULT 1;
                SELECT x;
            END;

            CREATE FUNCTION add_one(a INT) RETURNS INT
            LANGUAGE SQL
            BEGIN ATOMIC
                SELECT a + 1;
            END;

            SELECT 99;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(3, spans.Count);
        Assert.StartsWith("BEGIN NOT ATOMIC", spans[0].Text);
        Assert.EndsWith("END", spans[0].Text);
        Assert.StartsWith("CREATE FUNCTION add_one", spans[1].Text);
        Assert.EndsWith("END", spans[1].Text);
        Assert.Equal("SELECT 99", spans[2].Text);
    }

    [Fact]
    public void Split_TransactionBeginStatements_StillSplitNormally()
    {
        const string sql = """
            BEGIN;
            SELECT 1;
            BEGIN TRANSACTION;
            SELECT 2;
            BEGIN IMMEDIATE;
            SELECT 3;
            BEGIN ISOLATION LEVEL SERIALIZABLE;
            SELECT 4;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(8, spans.Count);
        Assert.Equal("BEGIN", spans[0].Text);
        Assert.Equal("SELECT 1", spans[1].Text);
        Assert.Equal("BEGIN TRANSACTION", spans[2].Text);
        Assert.Equal("SELECT 2", spans[3].Text);
        Assert.Equal("BEGIN IMMEDIATE", spans[4].Text);
        Assert.Equal("SELECT 3", spans[5].Text);
        Assert.Equal("BEGIN ISOLATION LEVEL SERIALIZABLE", spans[6].Text);
        Assert.Equal("SELECT 4", spans[7].Text);
    }

    [Fact]
    public void Split_NonRoutineQueriesAndDdlWithBeginEndEventNames_SplitNormally()
    {
        const string sql = """
            SELECT begin, end FROM events;
            SELECT 2;
            CREATE TABLE event (id INT, begin DATETIME, end DATETIME);
            SELECT 3;
            CREATE VIEW v AS SELECT begin FROM events;
            SELECT 4;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(6, spans.Count);
        Assert.Equal("SELECT begin, end FROM events", spans[0].Text);
        Assert.Equal("SELECT 2", spans[1].Text);
        Assert.StartsWith("CREATE TABLE event", spans[2].Text);
        Assert.Equal("SELECT 3", spans[3].Text);
        Assert.StartsWith("CREATE VIEW v AS", spans[4].Text);
        Assert.Equal("SELECT 4", spans[5].Text);
    }

    [Fact]
    public void Split_MySqlDelimiterDirectives_DoubleSlashAndDoubleDollar()
    {
        const string sql = """
            DELIMITER //
            CREATE PROCEDURE p1()
            BEGIN
                SELECT 1;
            END//
            DELIMITER $$
            CREATE FUNCTION f1() RETURNS INT
            DETERMINISTIC
            BEGIN
                RETURN 2;
            END$$
            DELIMITER ;
            SELECT 3;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(3, spans.Count);
        Assert.StartsWith("CREATE PROCEDURE p1()", spans[0].Text);
        Assert.EndsWith("END", spans[0].Text);
        Assert.DoesNotContain("DELIMITER", spans[0].Text);

        Assert.StartsWith("CREATE FUNCTION f1()", spans[1].Text);
        Assert.EndsWith("END", spans[1].Text);
        Assert.DoesNotContain("DELIMITER", spans[1].Text);

        Assert.Equal("SELECT 3", spans[2].Text);
    }

    [Fact]
    public void Split_LabeledAnonymousBeginBlock_AndEndCommentBeforeSubBlockKeyword()
    {
        const string sql = """
            main_block: BEGIN
                IF 1 = 1 THEN
                    SELECT 1;
                END /* comment */ IF;
            END main_block;
            SELECT 2;
            """;

        var spans = SqlStatementSplitter.Split(sql);
        Assert.Equal(2, spans.Count);
        Assert.StartsWith("main_block: BEGIN", spans[0].Text);
        Assert.EndsWith("END main_block", spans[0].Text);
        Assert.Equal("SELECT 2", spans[1].Text);
    }
}
