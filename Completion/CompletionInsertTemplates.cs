using JustyBase.NetezzaSqlParser.Lexer;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Completion;

/// <summary>
/// Whole-phrase INSERT completions ported from the VS Code reference
/// (<c>completionInsertTemplates.ts</c>). The Avalonia host inserts plain text
/// (it has no LSP tab-stop support), so the value template uses <c>NULL</c>
/// placeholders that the user replaces.
/// </summary>
public static class CompletionInsertTemplates
{
    /// <summary>
    /// <c>INSERT INTO T |</c>: the full column list and a VALUES row.
    /// </summary>
    public static CompletionItem? BuildInsertColumnsAndValuesItem(IReadOnlyList<string> columnNames)
    {
        if (columnNames.Count == 0)
        {
            return null;
        }

        var columnList = string.Join(", ", columnNames);
        return new CompletionItem(
            $"({columnList}) VALUES (…)",
            CompletionKind.Snippet,
            Detail: "Insert all columns",
            Priority: -10,
            InsertText: $"({columnList}) VALUES (");
    }

    /// <summary><c>INSERT INTO T (|</c>: every column at once.</summary>
    public static CompletionItem? BuildInsertAllColumnsItem(IReadOnlyList<string> columnNames)
    {
        if (columnNames.Count < 2)
        {
            return null;
        }

        var columnList = string.Join(", ", columnNames);
        return new CompletionItem(
            columnList,
            CompletionKind.Snippet,
            Detail: "All columns",
            Priority: -10,
            InsertText: columnList);
    }

    /// <summary>
    /// <c>INSERT INTO T (a, b) VALUES (|</c>: one <c>NULL</c> per listed column.
    /// </summary>
    public static CompletionItem? BuildInsertValuesPlaceholderItem(IReadOnlyList<string> columnNames)
    {
        if (columnNames.Count == 0)
        {
            return null;
        }

        var placeholders = string.Join(", ", columnNames.Select(_ => "NULL"));
        return new CompletionItem(
            $"{string.Join(", ", columnNames)} (values)",
            CompletionKind.Snippet,
            Detail: "One NULL per listed column (replace with values)",
            Priority: -10,
            InsertText: placeholders);
    }

    /// <summary>Column names already listed between <c>(</c> and the cursor.</summary>
    public static HashSet<string> GetListedInsertColumns(
        IReadOnlyList<Token<NzToken>> tokensBeforeTyped)
    {
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var openIndex = -1;
        var depth = 0;
        for (var index = 0; index < tokensBeforeTyped.Count; index++)
        {
            var kind = tokensBeforeTyped[index].Kind;
            if (kind == NzToken.LParen)
            {
                if (depth == 0)
                {
                    openIndex = index;
                }

                depth++;
            }
            else if (kind == NzToken.RParen)
            {
                depth = Math.Max(0, depth - 1);
            }
        }

        if (openIndex < 0)
        {
            return listed;
        }

        depth = 0;
        for (var index = openIndex + 1; index < tokensBeforeTyped.Count; index++)
        {
            var token = tokensBeforeTyped[index];
            if (token.Kind == NzToken.LParen)
            {
                depth++;
            }
            else if (token.Kind == NzToken.RParen)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0
                     && (token.Kind.IsIdentifierLike() || IsWordToken(token)))
            {
                listed.Add(token.ToIdentifierText());
            }
        }

        return listed;
    }

    /// <summary>True while the cursor is inside the INSERT column-list parentheses.</summary>
    public static bool IsInsideInsertColumnList(IReadOnlyList<Token<NzToken>> tokensBeforeTyped)
    {
        var sawInto = false;
        var depth = 0;
        for (var index = 0; index < tokensBeforeTyped.Count; index++)
        {
            var kind = tokensBeforeTyped[index].Kind;
            if (kind == NzToken.Into
                && index > 0
                && tokensBeforeTyped[index - 1].Kind == NzToken.Insert)
            {
                sawInto = true;
                continue;
            }

            if (!sawInto)
            {
                continue;
            }

            if (kind == NzToken.LParen)
            {
                depth++;
            }
            else if (kind == NzToken.RParen)
            {
                depth = Math.Max(0, depth - 1);
            }
        }

        return depth > 0;
    }

    /// <summary>
    /// Column names listed in <c>INSERT INTO T (a, b) VALUES (</c>, i.e. the
    /// column list before the current VALUES parenthesis.
    /// </summary>
    public static IReadOnlyList<string> GetInsertValueColumns(
        IReadOnlyList<Token<NzToken>> tokensBeforeTyped)
    {
        var sawInto = false;
        var valuesIndex = -1;
        var depth = 0;
        for (var index = 0; index < tokensBeforeTyped.Count; index++)
        {
            var kind = tokensBeforeTyped[index].Kind;
            if (kind == NzToken.Into
                && index > 0
                && tokensBeforeTyped[index - 1].Kind == NzToken.Insert)
            {
                sawInto = true;
                continue;
            }

            if (!sawInto)
            {
                continue;
            }

            if (kind == NzToken.LParen)
            {
                depth++;
            }
            else if (kind == NzToken.RParen)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (kind == NzToken.Values && depth == 0)
            {
                valuesIndex = index;
                break;
            }
        }

        if (valuesIndex < 0)
        {
            return [];
        }

        var closeIndex = -1;
        for (var index = valuesIndex - 1; index >= 0; index--)
        {
            if (tokensBeforeTyped[index].Kind == NzToken.RParen)
            {
                closeIndex = index;
                break;
            }
        }

        if (closeIndex < 0)
        {
            return [];
        }

        var openIndex = -1;
        depth = 0;
        for (var index = closeIndex; index >= 0; index--)
        {
            var kind = tokensBeforeTyped[index].Kind;
            if (kind == NzToken.RParen)
            {
                depth++;
            }
            else if (kind == NzToken.LParen)
            {
                depth--;
                if (depth == 0)
                {
                    openIndex = index;
                    break;
                }
            }
        }

        if (openIndex < 0)
        {
            return [];
        }

        var columns = new List<string>();
        depth = 0;
        for (var index = openIndex + 1; index < closeIndex; index++)
        {
            var token = tokensBeforeTyped[index];
            if (token.Kind == NzToken.LParen)
            {
                depth++;
            }
            else if (token.Kind == NzToken.RParen)
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0
                     && (token.Kind.IsIdentifierLike() || IsWordToken(token)))
            {
                columns.Add(token.ToIdentifierText());
            }
        }

        return columns;
    }

    private static bool IsWordToken(Token<NzToken> token)
    {
        var text = token.ToStringValue();
        if (text.Length == 0 || !(char.IsLetter(text[0]) || text[0] == '_'))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '$'))
            {
                return false;
            }
        }

        return true;
    }
}
