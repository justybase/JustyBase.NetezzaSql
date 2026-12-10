using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Lexer;
using JustyBase.NetezzaSqlParser.Scripts;
using JustyBase.NetezzaSqlParser.Visitor;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Authoring;

/// <summary>
/// One inline type hint. <see cref="Offset"/> is an absolute document offset
/// (the end of the column reference); <see cref="Label"/> keeps the reference
/// host's leading space so hosts can render it verbatim.
/// </summary>
public sealed record NzInlayHint(int Offset, string Label, string Tooltip);

/// <summary>
/// Column-type inlay hints for qualified column references
/// (<c>alias.column</c>). Port of the VS Code reference
/// (<c>inlayHintEngine.ts</c>): resolve the qualifier through the statement's
/// FROM/JOIN sources, read the cached table metadata, and emit one hint per
/// distinct column end offset.
/// </summary>
public static class NzInlayHintService
{
    public static IReadOnlyList<NzInlayHint> GetHints(
        string sql,
        ISchemaProvider? schema,
        SqlDialect dialect = SqlDialect.Netezza,
        string? activeDatabase = null,
        int rangeStart = 0,
        int rangeEnd = -1,
        CancellationToken cancellationToken = default)
    {
        if (schema is null || string.IsNullOrEmpty(sql))
        {
            return [];
        }

        if (rangeEnd < 0 || rangeEnd > sql.Length)
        {
            rangeEnd = sql.Length;
        }

        if (rangeStart < 0)
        {
            rangeStart = 0;
        }

        var hints = new List<NzInlayHint>();
        var dedupe = new HashSet<string>(StringComparer.Ordinal);
        SqlScriptScan scan;
        try
        {
            scan = SqlStatementScanner.Scan(sql, dialect);
        }
#pragma warning disable CA1031
        catch
#pragma warning restore CA1031
        {
            return hints;
        }

        foreach (var statement in scan.Statements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (statement.End < rangeStart || statement.Start > rangeEnd || statement.Length == 0)
            {
                continue;
            }

            Token<NzToken>[] tokens;
            try
            {
                tokens = DialectRuntime.Tokenize(statement.Slice(sql).ToString(), dialect).ToArray();
            }
#pragma warning disable CA1031
            catch
#pragma warning restore CA1031
            {
                continue;
            }

            for (var index = 0; index + 2 < tokens.Length; index++)
            {
                if (!tokens[index].Kind.IsIdentifierLike()
                    || tokens[index + 1].Kind != NzToken.Dot
                    || !tokens[index + 2].Kind.IsIdentifierLike())
                {
                    continue;
                }

                // Skip the middle segments of a three-part name (DB.SCHEMA.TABLE).
                if ((index > 0 && tokens[index - 1].Kind == NzToken.Dot)
                    || (index + 3 < tokens.Length && tokens[index + 3].Kind == NzToken.Dot))
                {
                    continue;
                }

                var qualifier = tokens[index].ToIdentifierText();
                var columnName = tokens[index + 2].ToIdentifierText();
                var path = CompletionAliasResolver.ResolveTablePath(tokens, qualifier);
                if (path is null)
                {
                    continue;
                }

                var table = schema.GetTable(
                    path.Value.Database ?? activeDatabase,
                    path.Value.Schema,
                    path.Value.Name);
                var column = table?.Columns?
                    .FirstOrDefault(candidate => candidate.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase));
                var dataType = column?.DataType?.Trim();
                if (string.IsNullOrEmpty(dataType))
                {
                    continue;
                }

                var columnEnd = statement.Start
                                + tokens[index + 2].Span.Position.Absolute
                                + tokens[index + 2].Span.Length;
                if (columnEnd < rangeStart || columnEnd > rangeEnd)
                {
                    continue;
                }

                var dedupeKey = $"{columnEnd}|{dataType}";
                if (!dedupe.Add(dedupeKey))
                {
                    continue;
                }

                hints.Add(new NzInlayHint(
                    columnEnd,
                    $" {dataType}",
                    $"{qualifier}.{columnName}: {dataType}"));
            }
        }

        hints.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        return hints;
    }
}
