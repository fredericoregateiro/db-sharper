using DbSharper.Core.Models;
using DbSharper.Core.Sql;
using Xunit;

namespace DbSharper.Tests;

public sealed class SqlScriptPreprocessorTests
{
    [Fact]
    public void PrepareForServerExecution_MariaDbUserScript_NormalizesDelimiterAndPreservesLineCount()
    {
        const string sql = """
            -- MariaDB 10.9 | Organização 2381 | Executar o ficheiro completo numa sessão própria.
            -- PREVER           Mostra os pares e as diferenças, sem alterar dados permanentes.
            SET @modo = 'PREVER';

            DELIMITER //
            BEGIN NOT ATOMIC
                DECLARE v_pares, v_diferentes, v_apagar, v_restantes INT;
                DECLARE EXIT HANDLER FOR SQLEXCEPTION
                BEGIN
                    ROLLBACK;
                    RESIGNAL;
                END;

                IF @modo IS NULL OR @modo NOT IN ('PREVER','SO_IGUAIS','MANTER_PRIMEIRO','MANTER_ULTIMO') THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Modo desconhecido.';
                END IF;

                IF @modo <> 'PREVER' THEN
                    CREATE TABLE IF NOT EXISTS `backup_movimentos_2381_20251231_004813`
                        LIKE `stocks.products_stocks_movements`;
                END IF;

                START TRANSACTION;
                SELECT COUNT(*), COALESCE(SUM(diferentes),0) INTO v_pares, v_diferentes FROM pares_2381;
                IF @modo = 'PREVER' THEN
                    SELECT a.ProductId FROM pares_2381 a;
                    ROLLBACK;
                ELSE
                    COMMIT;
                END IF;
                DROP TEMPORARY TABLE pares_2381;
            END//
            DELIMITER ;

            -- Reposição integral das linhas guardadas:
            -- INSERT INTO `stocks.products_stocks_movements` SELECT * FROM `backup_movimentos_2381_20251231_004813`;
            """;

        var prepared = SqlScriptPreprocessor.PrepareForServerExecution(sql, DatabaseEngine.MariaDb);

        Assert.DoesNotContain("DELIMITER", prepared, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SET @modo = 'PREVER';", prepared);
        Assert.Contains("BEGIN NOT ATOMIC", prepared);
        Assert.Contains("END;", prepared);
        Assert.DoesNotContain("END//", prepared);
        Assert.Contains("ROLLBACK;\n        RESIGNAL;", prepared.Replace("\r\n", "\n"));
        Assert.Contains("DROP TEMPORARY TABLE pares_2381;", prepared);

        // Preserve line count so MariaDB error line numbers stay aligned with the editor.
        Assert.Equal(CountLines(sql), CountLines(prepared));
    }

    [Fact]
    public void PrepareForServerExecution_PreservesCustomDelimiterInsideQuotesAndComments()
    {
        const string sql = """
            DELIMITER //
            SELECT 'https://example.com' AS url, "a//b" AS dbl, `col//name` AS bt -- // line comment
            # // hash comment
            /* // block comment */
            //
            DELIMITER ;
            """;

        var prepared = SqlScriptPreprocessor.PrepareForServerExecution(sql, DatabaseEngine.MySql);

        Assert.Contains("'https://example.com'", prepared);
        Assert.Contains("\"a//b\"", prepared);
        Assert.Contains("`col//name`", prepared);
        Assert.Contains("-- // line comment", prepared);
        Assert.Contains("# // hash comment", prepared);
        Assert.Contains("/* // block comment */", prepared);
        Assert.DoesNotContain("DELIMITER", prepared, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\n;", prepared.Replace("\r\n", "\n"));
        Assert.Equal(CountLines(sql), CountLines(prepared));
    }

    [Fact]
    public void PrepareForServerExecution_DoesNotEmitDoubleSemicolon()
    {
        const string sql = """
            DELIMITER //
            SELECT 1;//
            DELIMITER ;
            """;

        var prepared = SqlScriptPreprocessor.PrepareForServerExecution(sql, DatabaseEngine.MariaDb);

        Assert.Contains("SELECT 1;", prepared);
        Assert.DoesNotContain(";;", prepared);
    }

    [Fact]
    public void PrepareForServerExecution_ReturnsOriginalForNonMySqlOrScriptsWithoutDelimiter()
    {
        const string noDelim = "SET @x = 1;\nSELECT @x;";
        Assert.Same(noDelim, SqlScriptPreprocessor.PrepareForServerExecution(noDelim, DatabaseEngine.MariaDb));
        Assert.Same(noDelim, SqlScriptPreprocessor.PrepareForServerExecution(noDelim, DatabaseEngine.MySql));

        const string withDelim = "DELIMITER //\nDO $$ BEGIN PERFORM 1; END $$//\nDELIMITER ;";
        Assert.Same(withDelim, SqlScriptPreprocessor.PrepareForServerExecution(withDelim, DatabaseEngine.PostgreSql));
        Assert.Same(withDelim, SqlScriptPreprocessor.PrepareForServerExecution(withDelim, DatabaseEngine.Sqlite));
    }

    [Fact]
    public void PrepareForServerExecution_IgnoresDelimiterKeywordInsideCommentsAndReturnsOriginalReference()
    {
        const string sql = "-- DELIMITER // is only mentioned in a comment\nSELECT 'DELIMITER $$';";
        Assert.Same(sql, SqlScriptPreprocessor.PrepareForServerExecution(sql, DatabaseEngine.MariaDb));
    }

    private static int CountLines(string text) => text.Replace("\r\n", "\n").Split('\n').Length;
}
