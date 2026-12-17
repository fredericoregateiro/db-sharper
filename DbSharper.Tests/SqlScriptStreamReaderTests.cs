using DbSharper.Core.Models;
using DbSharper.Core.Transfer;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlScriptStreamReaderTests
{
    [Fact]
    public async Task ReadStatementsAsync_MySqlDelimiterAndExecutableComments_ParsesCorrectly()
    {
        const string script = """
            -- Header comment
            # Hash comment
            /*!40101 SET NAMES utf8mb4 */;
            CREATE TABLE items (id INT PRIMARY KEY, note VARCHAR(50));
            DELIMITER ;;
            CREATE TRIGGER trg_items BEFORE INSERT ON items
            FOR EACH ROW BEGIN
                SET NEW.note = 'a;b\'c';
            END;;
            DELIMITER ;
            INSERT INTO items VALUES (1, 'ok');
            """;

        using var reader = new StringReader(script);
        var statements = new List<string>();
        await foreach (var s in SqlScriptStreamReader.ReadStatementsAsync(reader, DatabaseEngine.MySql))
            statements.Add(s);

        Assert.Equal(4, statements.Count);
        Assert.StartsWith("/*!40101 SET NAMES utf8mb4 */", statements[0]);
        Assert.StartsWith("CREATE TABLE items", statements[1]);
        Assert.Contains("SET NEW.note = 'a;b\\'c';", statements[2]);
        Assert.Equal("INSERT INTO items VALUES (1, 'ok')", statements[3]);
    }

    [Fact]
    public async Task ExecuteScriptAsync_PostgresDollarQuotesAndCopyFromStdin_StreamsCleanly()
    {
        const string script = """
            CREATE TABLE logs (id int, msg text);
            CREATE FUNCTION fn_test() RETURNS text AS $fn$
            BEGIN
                RETURN 'semi;colon';
            END;
            $fn$ LANGUAGE plpgsql;
            COPY public.logs (id, msg) FROM stdin;
            1	hello world
            2	line;with;semicolons
            \.
            CREATE INDEX idx_logs ON logs(id);
            """;

        var statements = new List<string>();
        var copyHeaders = new List<string>();
        var copyBodies = new List<string>();

        using var reader = new StringReader(script);
        await SqlScriptStreamReader.ExecuteScriptAsync(
            reader,
            DatabaseEngine.PostgreSql,
            (stmt, _) =>
            {
                statements.Add(stmt);
                return Task.CompletedTask;
            },
            async (copyStmt, writeCopyLinesAsync, ct) =>
            {
                copyHeaders.Add(copyStmt);
                using var sw = new StringWriter();
                await writeCopyLinesAsync(sw, ct);
                copyBodies.Add(sw.ToString());
            });

        Assert.Equal(3, statements.Count);
        Assert.StartsWith("CREATE TABLE logs", statements[0]);
        Assert.Contains("$fn$", statements[1]);
        Assert.StartsWith("CREATE INDEX idx_logs", statements[2]);

        var copyHeader = Assert.Single(copyHeaders);
        Assert.Contains("COPY public.logs (id, msg) FROM stdin", copyHeader);
        var body = Assert.Single(copyBodies);
        Assert.Contains("1\thello world", body);
        Assert.Contains("2\tline;with;semicolons", body);
        Assert.DoesNotContain(@"\.", body);
    }
}
