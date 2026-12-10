using JustyBase.NetezzaSqlParser.Caching;
using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Linter;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.NetezzaSqlParser.Authoring;

/// <summary>One single-line completion tail suitable for ghost text.</summary>
public sealed record NzInlineSuggestion(string Text, string Label, CompletionKind Kind);

/// <summary>
/// Computes the local (non-AI) inline completion tail for a caret position:
/// the remainder of the best plain-identifier completion that continues the
/// word being typed. Snippets, multi-token insert templates and multi-line
/// suggestions are excluded so the ghost can always be accepted with Tab.
/// </summary>
public static class NzInlineSuggestionService
{
    public const int MinPrefixLength = 2;
    public const int MaxSuggestionLength = 80;

    public static async Task<NzInlineSuggestion?> GetSuggestionAsync(
        string sql,
        int offset,
        ISchemaProvider? schema,
        SqlDialect dialect = SqlDialect.Netezza,
        string? activeDatabase = null,
        DocumentParsingCoordinator? coordinator = null,
        string? documentUri = null,
        ICompletionUsageProvider? usageProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        cancellationToken.ThrowIfCancellationRequested();

        if (offset < 0 || offset > sql.Length || sql.Length == 0)
        {
            return null;
        }

        // Editing inside a word is not an insertion point: a ghost there would
        // hide the character after the caret and confuse mid-word edits.
        if (offset < sql.Length
            && (char.IsLetterOrDigit(sql[offset]) || sql[offset] is '_' or '$'))
        {
            return null;
        }

        if (offset > 0 && LintHelpers.IsInsideStringOrComment(sql, offset - 1))
        {
            return null;
        }

        string prefix = ExtractPrefix(sql, offset);
        if (prefix.Length < MinPrefixLength || char.IsDigit(prefix[0]))
        {
            return null;
        }

        var result = await CompletionOrchestrator.GetCompletions(
            sql,
            offset,
            schema,
            dialect,
            wordListProvider: null,
            mergePolicy: null,
            coordinator,
            documentUri,
            connectionName: null,
            databaseName: activeDatabase,
            options: new CompletionOrchestrationOptions
            {
                ForcedAutocomplete = false,
                TriggerKind = CompletionTriggerKind.Automatic,
                UsageProvider = usageProvider
            },
            cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (CompletionItem item in result.EngineItems)
        {
            if (item.Kind is CompletionKind.Snippet or CompletionKind.Variable)
            {
                continue;
            }

            string text = item.InsertText ?? item.Label;
            if (!IsPlainSingleLineTail(text))
            {
                continue;
            }

            if (text.Length <= prefix.Length
                || !text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string tail = text[prefix.Length..];
            if (string.IsNullOrWhiteSpace(tail) || tail.Length > MaxSuggestionLength)
            {
                continue;
            }

            return new NzInlineSuggestion(tail, item.Label, item.Kind);
        }

        return null;
    }

    /// <summary>Identifier characters immediately before the caret.</summary>
    public static string ExtractPrefix(string sql, int offset)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (offset <= 0 || offset > sql.Length)
        {
            return string.Empty;
        }

        int start = offset;
        while (start > 0)
        {
            char c = sql[start - 1];
            if (!char.IsLetterOrDigit(c) && c is not ('_' or '$'))
            {
                break;
            }

            start--;
        }

        return sql[start..offset];
    }

    private static bool IsPlainSingleLineTail(string text)
    {
        if (text.Length == 0
            || text.Contains('\n', StringComparison.Ordinal)
            || text.Contains('\r', StringComparison.Ordinal)
            || text.Contains('(', StringComparison.Ordinal)
            || text.Contains('\t', StringComparison.Ordinal))
        {
            return false;
        }

        // Join/INSERT phrase templates would ghost a whole clause; they stay in
        // the completion list where the user can inspect them.
        return !text.Contains(" ON ", StringComparison.OrdinalIgnoreCase)
            && !text.Contains(" VALUES", StringComparison.OrdinalIgnoreCase)
            && !text.Contains(" THEN", StringComparison.OrdinalIgnoreCase);
    }
}
