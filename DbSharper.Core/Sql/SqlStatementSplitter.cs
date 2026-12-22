namespace DbSharper.Core.Sql;

public readonly record struct SqlStatementSpan(int Start, int Length, string Text);

public static class SqlStatementSplitter
{
    private enum BlockKind
    {
        Begin,
        Case
    }

    private enum StatementStartKind
    {
        None,
        Create,
        Alter,
        Other
    }

    public static IReadOnlyList<SqlStatementSpan> Split(string sql)
    {
        var results = new List<SqlStatementSpan>();
        if (string.IsNullOrWhiteSpace(sql))
            return results;

        string delimiter = ";";
        bool atLineStart = true;

        int start = 0;
        int i = 0;
        int len = sql.Length;

        bool hasStatementTokens = false;
        StatementStartKind startKind = StatementStartKind.None;
        bool headerAllowsCompoundBegin = false;
        int parenDepth = 0;
        bool prevTokenWasDot = false;
        var blockStack = new Stack<BlockKind>();
        int beginDepth = 0;

        void ResetStatement()
        {
            hasStatementTokens = false;
            startKind = StatementStartKind.None;
            headerAllowsCompoundBegin = false;
            parenDepth = 0;
            prevTokenWasDot = false;
            blockStack.Clear();
            beginDepth = 0;
        }

        while (i < len)
        {
            char c = sql[i];

            // 1. Line breaks
            if (c is '\r' or '\n')
            {
                atLineStart = true;
                i++;
                continue;
            }

            // 2. Other whitespace (preserve atLineStart)
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // 3. Standalone DELIMITER <delim> directive (MySQL/MariaDB)
            if (atLineStart && !hasStatementTokens && beginDepth == 0
                && TryConsumeDelimiterDirective(sql, i, out string newDelimiter, out int nextIndex))
            {
                delimiter = newDelimiter;
                i = nextIndex;
                start = i;
                ResetStatement();
                atLineStart = true;
                continue;
            }

            // 4. Line comment -- ... (do not consume '\n')
            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                    i++;
                continue;
            }

            // 5. Block comment /* ... */
            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                atLineStart = false;
                continue;
            }

            // 6. Quoted literals and identifiers
            if (c is '\'' or '"' or '`')
            {
                hasStatementTokens = true;
                atLineStart = false;
                prevTokenWasDot = false;
                i = SkipQuoted(sql, i, c);
                continue;
            }

            // 7. Custom delimiter check BEFORE PostgreSQL dollar-quote check
            if (delimiter != ";"
                && i + delimiter.Length <= len
                && sql.AsSpan(i, delimiter.Length).SequenceEqual(delimiter))
            {
                AddIfNonEmpty(sql, start, i, results);
                i += delimiter.Length;
                start = i;
                ResetStatement();
                atLineStart = false;
                continue;
            }

            // 8. PostgreSQL dollar-quoted block $tag$...$tag$
            if (c == '$')
            {
                var tagEnd = TryMatchDollarTag(sql, i);
                if (tagEnd > i)
                {
                    var tag = sql[i..tagEnd];
                    int closeIdx = sql.IndexOf(tag, tagEnd, StringComparison.Ordinal);
                    if (closeIdx >= 0)
                    {
                        hasStatementTokens = true;
                        atLineStart = false;
                        prevTokenWasDot = false;
                        i = closeIdx + tag.Length;
                        continue;
                    }
                }
            }

            // 9. Default ';' delimiter
            if (delimiter == ";" && c == ';')
            {
                if (beginDepth == 0)
                {
                    AddIfNonEmpty(sql, start, i, results);
                    start = i + 1;
                    ResetStatement();
                }
                else
                {
                    prevTokenWasDot = false;
                }

                atLineStart = false;
                i++;
                continue;
            }

            // 10. Parentheses
            if (c == '(')
            {
                parenDepth++;
                hasStatementTokens = true;
                atLineStart = false;
                prevTokenWasDot = false;
                i++;
                continue;
            }

            if (c == ')')
            {
                if (parenDepth > 0)
                    parenDepth--;
                hasStatementTokens = true;
                atLineStart = false;
                prevTokenWasDot = false;
                i++;
                continue;
            }

            // 11. Dot separator (for qualified identifiers like NEW.begin / NEW.end)
            if (c == '.')
            {
                hasStatementTokens = true;
                atLineStart = false;
                prevTokenWasDot = true;
                i++;
                continue;
            }

            // 12. Word token
            if (IsWordStart(c))
            {
                int wordEnd = i + 1;
                while (wordEnd < len && IsWordPart(sql[wordEnd]))
                    wordEnd++;

                ReadOnlySpan<char> word = sql.AsSpan(i, wordEnd - i);
                bool wasFirstToken = !hasStatementTokens;
                bool precededByDot = prevTokenWasDot;

                hasStatementTokens = true;
                atLineStart = false;
                prevTokenWasDot = false;

                if (!precededByDot)
                {
                    // Statement header tracking
                    if (beginDepth == 0 && parenDepth == 0)
                    {
                        if (wasFirstToken)
                        {
                            PeekNextToken(sql, wordEnd, out _, out _, out char afterFirstChar);
                            if (afterFirstChar == ':')
                            {
                                headerAllowsCompoundBegin = true;
                                startKind = StatementStartKind.Other;
                            }
                            else if (EqualsKeyword(word, "CREATE"))
                            {
                                startKind = StatementStartKind.Create;
                            }
                            else if (EqualsKeyword(word, "ALTER"))
                            {
                                startKind = StatementStartKind.Alter;
                            }
                            else if (EqualsKeyword(word, "DECLARE"))
                            {
                                headerAllowsCompoundBegin = true;
                                startKind = StatementStartKind.Other;
                            }
                            else
                            {
                                startKind = StatementStartKind.Other;
                            }
                        }
                        else if (startKind == StatementStartKind.Create)
                        {
                            if (IsCreateCompoundTarget(word))
                            {
                                headerAllowsCompoundBegin = true;
                                startKind = StatementStartKind.Other;
                            }
                            else if (IsNonCompoundDdlTarget(word))
                            {
                                startKind = StatementStartKind.Other;
                            }
                        }
                        else if (startKind == StatementStartKind.Alter)
                        {
                            if (IsAlterCompoundTarget(word))
                            {
                                headerAllowsCompoundBegin = true;
                                startKind = StatementStartKind.Other;
                            }
                            else if (IsNonCompoundDdlTarget(word))
                            {
                                startKind = StatementStartKind.Other;
                            }
                        }
                    }

                    // BEGIN handling
                    if (parenDepth == 0 && EqualsKeyword(word, "BEGIN"))
                    {
                        PeekNextToken(sql, wordEnd, out ReadOnlySpan<char> nextWord, out int nextWordEnd, out char nextChar);

                        bool isTransactionBegin = nextChar is '\0' or ';'
                            || IsTransactionBeginFollower(nextWord)
                            || (EqualsKeyword(nextWord, "NOT")
                                && PeekNextWordEquals(sql, nextWordEnd, "DEFERRABLE"));

                        if (!isTransactionBegin)
                        {
                            bool isCompoundBegin;
                            if (beginDepth > 0)
                            {
                                isCompoundBegin = true;
                            }
                            else if (wasFirstToken)
                            {
                                isCompoundBegin = EqualsKeyword(nextWord, "ATOMIC")
                                    || (EqualsKeyword(nextWord, "NOT")
                                        && PeekNextWordEquals(sql, nextWordEnd, "ATOMIC"));
                            }
                            else
                            {
                                isCompoundBegin = headerAllowsCompoundBegin
                                    && nextChar is not (',' or ')' or '=' or ';')
                                    && !EqualsKeyword(nextWord, "FROM")
                                    && !EqualsKeyword(nextWord, "AS")
                                    && !EqualsKeyword(nextWord, "WHERE");
                            }

                            if (isCompoundBegin)
                            {
                                blockStack.Push(BlockKind.Begin);
                                beginDepth++;
                            }
                        }
                    }
                    // CASE handling (only inside compound BEGIN ... END)
                    else if (beginDepth > 0 && EqualsKeyword(word, "CASE"))
                    {
                        blockStack.Push(BlockKind.Case);
                    }
                    // END handling (only inside compound BEGIN ... END)
                    else if (beginDepth > 0 && EqualsKeyword(word, "END"))
                    {
                        PeekNextToken(sql, wordEnd, out ReadOnlySpan<char> nextWord, out int nextWordEnd, out _);

                        if (IsCompoundSubBlockEndKeyword(nextWord))
                        {
                            i = nextWordEnd;
                            continue;
                        }

                        if (EqualsKeyword(nextWord, "CASE"))
                        {
                            if (blockStack.Count > 0 && blockStack.Peek() == BlockKind.Case)
                                blockStack.Pop();
                            i = nextWordEnd;
                            continue;
                        }

                        if (blockStack.Count > 0 && blockStack.Pop() == BlockKind.Begin)
                            beginDepth--;
                    }
                }

                i = wordEnd;
                continue;
            }

            // 13. Any other character
            hasStatementTokens = true;
            atLineStart = false;
            prevTokenWasDot = false;
            i++;
        }

        if (start < len)
            AddIfNonEmpty(sql, start, len, results);

        return results;
    }

    public static string GetStatementAtCaret(string sql, int caretOffset)
    {
        var spans = Split(sql);
        if (spans.Count == 0)
            return string.Empty;

        int clamped = Math.Clamp(caretOffset, 0, sql.Length);

        foreach (var span in spans)
        {
            if (clamped >= span.Start && clamped <= span.Start + span.Length)
                return span.Text;
        }

        // Caret may be in whitespace/semicolon after a statement
        SqlStatementSpan? preceding = null;
        foreach (var span in spans)
        {
            if (span.Start <= clamped)
                preceding = span;
            else
                break;
        }

        return preceding?.Text ?? spans[0].Text;
    }

    public static IReadOnlyDictionary<int, SqlStatementSpan> GetStatementsByStartLine(string sql)
    {
        var result = new Dictionary<int, SqlStatementSpan>();
        if (string.IsNullOrWhiteSpace(sql))
            return result;

        var spans = Split(sql);
        if (spans.Count == 0)
            return result;

        int currentOffset = 0;
        int currentLine = 1;

        foreach (var span in spans)
        {
            int tokenOffset = SqlDialectHelper.FindFirstExecutableIndex(sql, span.Start, span.Start + span.Length);
            if (tokenOffset >= span.Start + span.Length)
                continue;

            while (currentOffset < tokenOffset)
            {
                char ch = sql[currentOffset];
                if (ch == '\r')
                {
                    currentLine++;
                    if (currentOffset + 1 < tokenOffset && sql[currentOffset + 1] == '\n')
                        currentOffset++;
                }
                else if (ch == '\n')
                {
                    currentLine++;
                }
                currentOffset++;
            }

            result.TryAdd(currentLine, span);
        }

        return result;
    }

    private static void AddIfNonEmpty(string sql, int start, int end, List<SqlStatementSpan> results)
    {
        int s = start;
        int e = end;
        while (s < e && char.IsWhiteSpace(sql[s])) s++;
        while (e > s && char.IsWhiteSpace(sql[e - 1])) e--;

        if (e > s)
        {
            var text = sql[s..e];
            if (!string.IsNullOrWhiteSpace(SqlDialectHelper.StripLeadingCommentsAndWhitespace(text)))
                results.Add(new SqlStatementSpan(s, e - s, text));
        }
    }

    private static int SkipQuoted(string sql, int start, char quote)
    {
        int i = start + 1;
        int len = sql.Length;
        while (i < len)
        {
            if (sql[i] == '\\' && quote == '\'' && i + 1 < len)
            {
                // Peek: only treat backslash as escape if next char isn't quote followed by anything ambiguous;
                // standard '' still handled below. Skip escaped char cleanly.
                i += 2;
                continue;
            }
            if (sql[i] == quote)
            {
                if (i + 1 < len && sql[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return len;
    }

    private static int TryMatchDollarTag(string sql, int start)
    {
        int i = start + 1;
        int len = sql.Length;
        if (i < len && sql[i] == '$')
            return i + 1; // $$

        if (i < len && (char.IsLetter(sql[i]) || sql[i] == '_'))
        {
            i++;
            while (i < len && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
                i++;
            if (i < len && sql[i] == '$')
                return i + 1;
        }
        return -1;
    }

    private static bool TryConsumeDelimiterDirective(string sql, int start, out string newDelimiter, out int nextIndex)
    {
        newDelimiter = string.Empty;
        nextIndex = start;

        const string keyword = "DELIMITER";
        int len = sql.Length;
        if (start + keyword.Length > len
            || !sql.AsSpan(start, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int i = start + keyword.Length;
        int wsStart = i;
        while (i < len && sql[i] is ' ' or '\t')
            i++;

        if (i == wsStart || i >= len || sql[i] is '\r' or '\n')
            return false;

        int delimStart = i;
        while (i < len && !char.IsWhiteSpace(sql[i]))
            i++;

        int delimEnd = i;
        if (delimEnd == delimStart)
            return false;

        while (i < len && sql[i] is ' ' or '\t')
            i++;

        if (i < len && sql[i] is not ('\r' or '\n'))
            return false;

        if (i < len)
        {
            if (sql[i] == '\r')
            {
                i++;
                if (i < len && sql[i] == '\n')
                    i++;
            }
            else if (sql[i] == '\n')
            {
                i++;
            }
        }

        newDelimiter = sql[delimStart..delimEnd];
        nextIndex = i;
        return true;
    }

    private static void PeekNextToken(
        string sql,
        int startIndex,
        out ReadOnlySpan<char> word,
        out int wordEnd,
        out char nextChar)
    {
        int i = startIndex;
        int len = sql.Length;

        while (i < len)
        {
            char c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '-' && i + 1 < len && sql[i + 1] == '-')
            {
                i += 2;
                while (i < len && sql[i] != '\n')
                    i++;
                continue;
            }

            if (c == '/' && i + 1 < len && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, len);
                continue;
            }

            break;
        }

        if (i >= len)
        {
            word = default;
            wordEnd = len;
            nextChar = '\0';
            return;
        }

        nextChar = sql[i];
        if (IsWordStart(nextChar))
        {
            int end = i + 1;
            while (end < len && IsWordPart(sql[end]))
                end++;
            word = sql.AsSpan(i, end - i);
            wordEnd = end;
            return;
        }

        word = default;
        wordEnd = i;
    }

    private static bool PeekNextWordEquals(string sql, int startIndex, string expected)
    {
        PeekNextToken(sql, startIndex, out ReadOnlySpan<char> word, out _, out _);
        return EqualsKeyword(word, expected);
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool EqualsKeyword(ReadOnlySpan<char> word, string keyword) =>
        word.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    private static bool IsCreateCompoundTarget(ReadOnlySpan<char> word) =>
        EqualsKeyword(word, "FUNCTION")
        || EqualsKeyword(word, "PROCEDURE")
        || EqualsKeyword(word, "TRIGGER")
        || EqualsKeyword(word, "EVENT")
        || EqualsKeyword(word, "PACKAGE");

    private static bool IsAlterCompoundTarget(ReadOnlySpan<char> word) =>
        EqualsKeyword(word, "EVENT")
        || EqualsKeyword(word, "FUNCTION")
        || EqualsKeyword(word, "PROCEDURE");

    private static bool IsNonCompoundDdlTarget(ReadOnlySpan<char> word) =>
        EqualsKeyword(word, "TABLE")
        || EqualsKeyword(word, "VIEW")
        || EqualsKeyword(word, "INDEX")
        || EqualsKeyword(word, "DATABASE")
        || EqualsKeyword(word, "SCHEMA")
        || EqualsKeyword(word, "SEQUENCE")
        || EqualsKeyword(word, "USER")
        || EqualsKeyword(word, "ROLE")
        || EqualsKeyword(word, "TYPE")
        || EqualsKeyword(word, "DOMAIN")
        || EqualsKeyword(word, "EXTENSION")
        || EqualsKeyword(word, "TABLESPACE")
        || EqualsKeyword(word, "RULE")
        || EqualsKeyword(word, "POLICY")
        || EqualsKeyword(word, "PUBLICATION")
        || EqualsKeyword(word, "SUBSCRIPTION")
        || EqualsKeyword(word, "SERVER")
        || EqualsKeyword(word, "OPERATOR")
        || EqualsKeyword(word, "COLLATION")
        || EqualsKeyword(word, "CONVERSION")
        || EqualsKeyword(word, "LANGUAGE")
        || EqualsKeyword(word, "STATISTICS")
        || EqualsKeyword(word, "TRANSFORM");

    private static bool IsTransactionBeginFollower(ReadOnlySpan<char> word) =>
        EqualsKeyword(word, "WORK")
        || EqualsKeyword(word, "TRANSACTION")
        || EqualsKeyword(word, "DEFERRED")
        || EqualsKeyword(word, "IMMEDIATE")
        || EqualsKeyword(word, "EXCLUSIVE")
        || EqualsKeyword(word, "ISOLATION")
        || EqualsKeyword(word, "READ")
        || EqualsKeyword(word, "DEFERRABLE");

    private static bool IsCompoundSubBlockEndKeyword(ReadOnlySpan<char> word) =>
        EqualsKeyword(word, "IF")
        || EqualsKeyword(word, "WHILE")
        || EqualsKeyword(word, "LOOP")
        || EqualsKeyword(word, "REPEAT")
        || EqualsKeyword(word, "FOR");
}
