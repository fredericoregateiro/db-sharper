using System.Text;

namespace DbSharper.Core.Models;

public enum CommandPaletteScope
{
    All,
    Commands,
    Objects,
    Queries,
    History,
    Connections
}

public enum CommandPaletteIconKind
{
    Disconnect,
    Sqlite,
    MariaDb,
    MySql,
    Postgres,
    Plus,
    FolderPlus,
    FolderOpen,
    Database,
    Table,
    View,
    Procedure,
    Function,
    Trigger,
    Sequence,
    Event,
    Column,
    QueryTab,
    History,
    Command,
    Run,
    Format,
    Explain,
    Settings,
    Theme,
    Refresh,
    Sidebar,
    Backup,
    Restore,
    Copy,
    Export,
    Lock,
    Edit,
    Bolt,
    Update
}

/// <summary>
/// Allocation-conscious, regex-free multi-token and fuzzy scorer for Command Palette filtering.
/// </summary>
public static class CommandPaletteSearch
{
    public static int Score(string? query, string title, string? subtitle = null, string? keywords = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return 1;

        var trimmed = query.Trim();
        if (!ContainsWhitespace(trimmed))
            return ScoreSingleToken(trimmed, title, subtitle, keywords, out _);

        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 1)
            return ScoreSingleToken(tokens[0], title, subtitle, keywords, out _);

        int total = 0;
        bool allMatchedTitle = true;

        for (int i = 0; i < tokens.Length; i++)
        {
            int tokenScore = ScoreSingleToken(tokens[i], title, subtitle, keywords, out bool matchedTitle);
            if (tokenScore == 0)
                return 0;

            if (!matchedTitle)
                allMatchedTitle = false;

            total += tokenScore;
        }

        if (allMatchedTitle)
            total += 40;

        return total;
    }

    public static string FormatCompactSqlPreview(string? sql, int maxLength = 96)
    {
        if (string.IsNullOrWhiteSpace(sql) || maxLength <= 0)
            return string.Empty;

        var sb = new StringBuilder(Math.Min(sql.Length, maxLength + 1));
        bool pendingSpace = false;
        bool started = false;

        for (int i = 0; i < sql.Length; i++)
        {
            char ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                if (started)
                    pendingSpace = true;
                continue;
            }

            if (pendingSpace)
            {
                if (sb.Length + 1 >= maxLength)
                    return sb.ToString().TrimEnd() + '…';

                sb.Append(' ');
                pendingSpace = false;
            }

            if (sb.Length >= maxLength)
            {
                if (maxLength == 1)
                    return "…";

                sb.Length = maxLength - 1;
                return sb.ToString().TrimEnd() + '…';
            }

            sb.Append(ch);
            started = true;
        }

        return sb.ToString();
    }

    private static int ScoreSingleToken(
        string token,
        string title,
        string? subtitle,
        string? keywords,
        out bool matchedTitle)
    {
        matchedTitle = false;

        if (!string.IsNullOrEmpty(title))
        {
            if (title.Equals(token, StringComparison.OrdinalIgnoreCase))
            {
                matchedTitle = true;
                return 500;
            }

            if (title.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            {
                matchedTitle = true;
                return 400;
            }

            int idx = title.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                matchedTitle = true;
                if (IsWordBoundaryStart(title, idx))
                    return 300;

                int nextIdx = title.IndexOf(token, idx + 1, StringComparison.OrdinalIgnoreCase);
                while (nextIdx > 0)
                {
                    if (IsWordBoundaryStart(title, nextIdx))
                        return 300;

                    nextIdx = title.IndexOf(token, nextIdx + 1, StringComparison.OrdinalIgnoreCase);
                }

                return 220;
            }

            int fuzzyScore = ScoreFuzzySubsequence(token, title);
            if (fuzzyScore > 0)
            {
                matchedTitle = true;
                return fuzzyScore;
            }
        }

        if (!string.IsNullOrEmpty(subtitle))
        {
            if (subtitle.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                return 140;

            int subIdx = subtitle.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (subIdx >= 0)
            {
                if (IsWordBoundaryStart(subtitle, subIdx))
                    return 120;

                int nextSubIdx = subtitle.IndexOf(token, subIdx + 1, StringComparison.OrdinalIgnoreCase);
                while (nextSubIdx > 0)
                {
                    if (IsWordBoundaryStart(subtitle, nextSubIdx))
                        return 120;

                    nextSubIdx = subtitle.IndexOf(token, nextSubIdx + 1, StringComparison.OrdinalIgnoreCase);
                }

                return 100;
            }
        }

        if (!string.IsNullOrEmpty(keywords)
            && keywords.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return 90;
        }

        return 0;
    }

    private static int ScoreFuzzySubsequence(string token, string text)
    {
        if (token.Length > text.Length)
            return 0;

        int tokenIdx = 0;
        int prevMatchIdx = -2;
        int bonus = 0;

        for (int i = 0; i < text.Length && tokenIdx < token.Length; i++)
        {
            if (char.ToUpperInvariant(text[i]) != char.ToUpperInvariant(token[tokenIdx]))
                continue;

            if (i == prevMatchIdx + 1)
                bonus += 4;
            else if (i == 0 || IsWordBoundaryChar(text[i - 1]))
                bonus += 3;

            prevMatchIdx = i;
            tokenIdx++;
        }

        if (tokenIdx < token.Length)
            return 0;

        if (bonus > 30)
            bonus = 30;

        return 160 + bonus;
    }

    private static bool IsWordBoundaryStart(string text, int index) =>
        index > 0 && IsWordBoundaryChar(text[index - 1]);

    private static bool IsWordBoundaryChar(char ch) =>
        ch is ' ' or '_' or '-' or '.' or '/' or '\\';

    private static bool ContainsWhitespace(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]))
                return true;
        }

        return false;
    }
}
