using JustyBase.NetezzaSqlParser.Lexer;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Completion;

/// <summary>
/// One NZPLSQL completion candidate. <see cref="ProvenBy"/> names the
/// live-verified matrix case that proves Netezza accepts the construct; a test
/// keeps the catalog and the matrix in step.
/// </summary>
public sealed record NzProcedureSuggestion(
    string Label,
    string Detail,
    string ProvenBy,
    string? InsertText = null);

/// <summary>Procedural completion result for one cursor position.</summary>
public sealed record NzProcedureCompletionContext(
    IReadOnlyList<NzProcedureSuggestion> Suggestions,
    bool Variables,
    bool Functions = false);

/// <summary>
/// NZPLSQL suggestion tables ported from the VS Code reference
/// (<c>completionProcedureResolver.ts</c>). Constructs that Netezza rejects
/// (explicit cursors, named exceptions, <c>RAISE ERROR</c>, <c>PERFORM</c>,
/// the CASE statement, ...) are deliberately absent.
/// </summary>
public static class NzProcedureCompletionCatalog
{
    private static NzProcedureSuggestion S(
        string label,
        string detail,
        string provenBy,
        string? insertText = null) =>
        new(label, detail, provenBy, insertText);

    public static readonly IReadOnlyList<NzProcedureSuggestion> DeclareTypes =
    [
        S("INTEGER", "integer", "decl_scalar_types"),
        S("BIGINT", "64-bit integer", "decl_scalar_types"),
        S("SMALLINT", "16-bit integer", "decl_scalar_types"),
        S("BYTEINT", "8-bit integer", "decl_scalar_types"),
        S("INT4", "integer", "decl_scalar_types"),
        S("INT8", "64-bit integer", "decl_scalar_types"),
        S("NUMERIC", "NUMERIC(precision, scale)", "decl_scalar_types", "NUMERIC(18, 2)"),
        S("DOUBLE PRECISION", "floating point", "decl_scalar_types"),
        S("REAL", "floating point", "decl_scalar_types"),
        S("VARCHAR", "VARCHAR(length)", "decl_scalar_types", "VARCHAR(100)"),
        S("CHAR", "CHAR(length)", "decl_scalar_types", "CHAR(1)"),
        S("NVARCHAR", "NVARCHAR(length)", "decl_scalar_types", "NVARCHAR(100)"),
        S("BOOLEAN", "boolean", "decl_scalar_types"),
        S("DATE", "date", "decl_scalar_types"),
        S("TIMESTAMP", "timestamp", "decl_scalar_types"),
        S("TIME", "time", "decl_scalar_types"),
        S("INTERVAL", "interval", "decl_scalar_types"),
        S("RECORD", "row of FOR ... IN SELECT or SELECT INTO", "decl_record_for_select")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> DeclareModifiers =
    [
        S("ALIAS FOR", "name a procedure argument", "decl_alias_for_dollar", "ALIAS FOR $1;"),
        S("CONSTANT", "value that cannot change", "decl_constant_not_null_default"),
        S("VARRAY", "VARRAY(size) OF type", "decl_varray", "VARRAY(10) OF INTEGER")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> ReturnTypes =
    [
        S("INT4", "integer result", "hdr_minimal_int4"),
        S("INT8", "64-bit integer result", "hdr_int8"),
        S("BIGINT", "64-bit integer result", "hdr_returns_bigint"),
        S("BOOLEAN", "boolean result", "hdr_returns_boolean"),
        S("NUMERIC", "NUMERIC(precision, scale) result", "hdr_returns_numeric_ps", "NUMERIC(18, 2)"),
        S("VARCHAR", "VARCHAR(length) result", "hdr_returns_varchar_n", "VARCHAR(100)"),
        S("CHARACTER VARYING(ANY)", "string result of any length", "hdr_varchar_any"),
        S("DATE", "date result", "hdr_returns_date"),
        S("TIMESTAMP", "timestamp result", "hdr_returns_timestamp"),
        S("REFTABLE", "result set shaped like a table", "hdr_reftable", "REFTABLE(TABLE_NAME)")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> HeaderClauses =
    [
        S("LANGUAGE NZPLSQL", "procedure language", "hdr_minimal_int4"),
        S("EXECUTE AS OWNER", "run with the owner's permissions", "hdr_execute_as_owner_after_language"),
        S("EXECUTE AS CALLER", "run with the caller's permissions", "hdr_execute_as_caller")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> Statements =
    [
        S("IF", "IF condition THEN ... END IF;", "ctrl_if_elsif_else"),
        S("FOR", "FOR i IN 1..n LOOP / FOR rec IN SELECT ... LOOP", "ctrl_for_range"),
        S("WHILE", "WHILE condition LOOP ... END LOOP;", "ctrl_while"),
        S("LOOP", "LOOP ... END LOOP;", "ctrl_loop_exit_when"),
        S("RAISE NOTICE", "message; arguments must be variables", "raise_notice_variable", "RAISE NOTICE 'message %', variable;"),
        S("RAISE EXCEPTION", "abort with a message", "exc_sqlerrm_notice", "RAISE EXCEPTION 'message';"),
        S("RAISE DEBUG", "debug message", "raise_debug", "RAISE DEBUG 'message %', variable;"),
        S("RETURN", "end the procedure", "sys_return_no_expr"),
        S("EXECUTE IMMEDIATE", "run dynamic SQL", "sql_execute_immediate_ddl", "EXECUTE IMMEDIATE sql_text;"),
        S("BEGIN", "nested block", "ctrl_nested_begin"),
        S("DECLARE", "nested block with its own variables", "decl_nested_block_shadow"),
        S("SELECT", "SELECT ... INTO variable (a SELECT without INTO fails)", "sql_select_into"),
        S("INSERT INTO", "insert rows", "sql_insert_update_delete"),
        S("UPDATE", "update rows", "sql_insert_update_delete"),
        S("DELETE FROM", "delete rows", "sql_insert_update_delete"),
        S("TRUNCATE", "empty a table", "sql_truncate"),
        S("CALL", "call a procedure or function", "sql_call_in_proc"),
        S("COMMIT", "commit the transaction", "sql_commit_in_proc"),
        S("ROLLBACK", "roll back the transaction", "sql_rollback_in_proc")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> IfClosers =
    [
        S("ELSIF", "another condition", "ctrl_if_elsif_else"),
        S("ELSE", "otherwise", "ctrl_if_elsif_else"),
        S("END IF;", "close the IF", "ctrl_if_elsif_else")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> LoopClosers =
    [
        S("END LOOP;", "close the loop", "ctrl_loop_exit_when"),
        S("EXIT WHEN", "leave the loop when a condition holds", "ctrl_loop_exit_when", "EXIT WHEN condition;"),
        S("EXIT", "leave the innermost loop (inside a nested BEGIN block use EXIT label)", "ctrl_labeled_loop")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> Handlers =
    [
        S("WHEN OTHERS THEN", "any error; SQLERRM holds the message", "exc_when_others"),
        S("WHEN TRANSACTION_ABORTED THEN", "serialization conflict", "exc_when_transaction_aborted")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> HandlerConditions =
    [
        S("OTHERS", "any error; SQLERRM holds the message", "exc_when_others", "OTHERS THEN"),
        S("TRANSACTION_ABORTED", "serialization conflict", "exc_when_transaction_aborted", "TRANSACTION_ABORTED THEN")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> RaiseLevels =
    [
        S("NOTICE", "message, execution continues", "raise_notice_variable"),
        S("EXCEPTION", "abort with a message", "exc_sqlerrm_notice"),
        S("DEBUG", "debug message", "raise_debug")
    ];

    public static readonly IReadOnlyList<NzProcedureSuggestion> ForSources =
    [
        S("SELECT", "loop over query rows (declare the variable RECORD)", "decl_record_for_select"),
        S("REVERSE", "count down", "ctrl_for_reverse"),
        S("EXECUTE", "loop over a dynamic query", "ctrl_for_in_execute_dynamic")
    ];

    /// <summary>All suggestion tables, for provenance and catalog tests.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<NzProcedureSuggestion>> AllTables =
        new Dictionary<string, IReadOnlyList<NzProcedureSuggestion>>(StringComparer.Ordinal)
        {
            ["DeclareTypes"] = DeclareTypes,
            ["DeclareModifiers"] = DeclareModifiers,
            ["ReturnTypes"] = ReturnTypes,
            ["HeaderClauses"] = HeaderClauses,
            ["Statements"] = Statements,
            ["IfClosers"] = IfClosers,
            ["LoopClosers"] = LoopClosers,
            ["Handlers"] = Handlers,
            ["HandlerConditions"] = HandlerConditions,
            ["RaiseLevels"] = RaiseLevels,
            ["ForSources"] = ForSources
        };
}

/// <summary>
/// Port of the VS Code NZPLSQL completion resolver. It answers only at
/// procedural positions; SQL expressions and clauses keep the ordinary SQL
/// completion.
/// </summary>
public static class NzProcedureCompletionResolver
{
    private sealed class Block
    {
        public BlockKind Kind { get; init; }
        public bool Exception { get; set; }
    }

    private enum BlockKind
    {
        Block,
        If,
        Loop,
        Case
    }

    private static readonly HashSet<string> ExpressionStarters =
        new(StringComparer.OrdinalIgnoreCase) { "IF", "ELSIF", "ELSEIF", "WHILE", "RETURN" };

    private static readonly HashSet<string> StatementStartAfter =
        new(StringComparer.OrdinalIgnoreCase) { ";", "BEGIN", "THEN", "ELSE", "LOOP", ">" };

    /// <summary>
    /// Resolves the procedural context at the cursor. <paramref name="tokens"/>
    /// is the tokenized text before the cursor and <paramref name="cutoff"/> is
    /// the absolute start of the identifier being typed, so a partial word never
    /// changes the context detection.
    /// </summary>
    public static NzProcedureCompletionContext? Resolve(
        IReadOnlyList<Token<NzToken>> tokens,
        int cutoff,
        IReadOnlyList<string>? additionalLabels = null)
    {
        if (tokens.Count == 0 || cutoff <= 0)
        {
            return null;
        }

        var visible = new List<Token<NzToken>>(tokens.Count);
        foreach (var token in tokens)
        {
            if (token.Span.Position.Absolute >= cutoff)
            {
                break;
            }

            visible.Add(token);
        }

        if (visible.Count == 0)
        {
            return null;
        }

        var procedureIndex = LastIndexOfWord(visible, "PROCEDURE");
        if (procedureIndex < 0)
        {
            return null;
        }

        var createIndex = FindCreateBefore(visible, procedureIndex);
        if (createIndex < 0)
        {
            return null;
        }

        var bodyStart = IndexOfWord(visible, "BEGIN_PROC", procedureIndex + 1);
        if (bodyStart < 0)
        {
            // A semicolon after the procedure token means the header statement
            // already ended (or the cursor is in a later statement).
            for (var i = procedureIndex + 1; i < visible.Count; i++)
            {
                if (visible[i].Kind == NzToken.Semicolon)
                {
                    return null;
                }
            }

            return HeaderContext(visible, createIndex);
        }

        for (var i = bodyStart + 1; i < visible.Count; i++)
        {
            if (Word(visible[i]) == "END_PROC")
            {
                return null;
            }
        }

        var body = visible.GetRange(bodyStart + 1, visible.Count - bodyStart - 1);
        if (body.Count == 0)
        {
            return new NzProcedureCompletionContext(
                [
                    new NzProcedureSuggestion("DECLARE", "variables of the procedure", "decl_alias_for_dollar"),
                    new NzProcedureSuggestion("BEGIN", "start the body", "hdr_minimal_int4")
                ],
                Variables: false);
        }

        var returnsReftable = false;
        var returnsAt = LastIndexOfWord(visible, "RETURNS", bodyStart);
        if (returnsAt >= 0 && returnsAt + 1 < bodyStart && Word(visible[returnsAt + 1]) == "REFTABLE")
        {
            returnsReftable = true;
        }

        return BodyContext(body, returnsReftable, additionalLabels);
    }

    /// <summary>
    /// Collects <c>&lt;&lt;label&gt;&gt;</c> loop labels. The Netezza lexer drops
    /// them from the token stream, so they are recovered from source text.
    /// </summary>
    public static IReadOnlyList<string> CollectLabels(string sqlPrefix)
    {
        var labels = new List<string>();
        var index = 0;
        while (index < sqlPrefix.Length)
        {
            var start = sqlPrefix.IndexOf("<<", index, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            var nameStart = start + 2;
            var nameEnd = nameStart;
            while (nameEnd < sqlPrefix.Length
                   && (char.IsLetterOrDigit(sqlPrefix[nameEnd]) || sqlPrefix[nameEnd] == '_' || sqlPrefix[nameEnd] == '$'))
            {
                nameEnd++;
            }

            if (nameEnd > nameStart
                && nameEnd + 1 < sqlPrefix.Length
                && sqlPrefix[nameEnd] == '>'
                && sqlPrefix[nameEnd + 1] == '>')
            {
                labels.Add(sqlPrefix[nameStart..nameEnd]);
            }

            index = start + 2;
        }

        return labels;
    }

    /// <summary>Builds neutral completion items for a procedural context.</summary>
    public static List<CompletionItem> BuildItems(
        NzProcedureCompletionContext context,
        string typedPrefix)
    {
        var items = new List<CompletionItem>(context.Suggestions.Count);
        for (var index = 0; index < context.Suggestions.Count; index++)
        {
            var suggestion = context.Suggestions[index];
            if (CompletionMatchScorer.Compute(suggestion.Label, typedPrefix) == 0)
            {
                continue;
            }

            items.Add(new CompletionItem(
                suggestion.Label,
                CompletionKind.Keyword,
                Detail: $"NZPLSQL: {suggestion.Detail}",
                Priority: index,
                InsertText: suggestion.InsertText,
                Documentation: $"Live-verified: {suggestion.ProvenBy}",
                ProvenBy: suggestion.ProvenBy));
        }

        return items;
    }

    private static NzProcedureCompletionContext? HeaderContext(
        IReadOnlyList<Token<NzToken>> tokens,
        int createIndex)
    {
        var header = new List<string>();
        for (var i = createIndex; i < tokens.Count; i++)
        {
            header.Add(Word(tokens[i]));
        }

        var last = header[^1];
        if (last == "RETURNS")
        {
            return new NzProcedureCompletionContext(NzProcedureCompletionCatalog.ReturnTypes, Variables: false);
        }

        if (last == "LANGUAGE")
        {
            return new NzProcedureCompletionContext(
                [new NzProcedureSuggestion("NZPLSQL", "procedure language", "hdr_minimal_int4")],
                Variables: false);
        }

        if (last == "NZPLSQL")
        {
            return new NzProcedureCompletionContext(
                [
                    new NzProcedureSuggestion(
                        "AS BEGIN_PROC",
                        "start the body",
                        "hdr_minimal_int4",
                        "AS\nBEGIN_PROC\n\nEND_PROC;")
                ],
                Variables: false);
        }

        var returnsAt = header.LastIndexOf("RETURNS");
        if (returnsAt < 0 || returnsAt == header.Count - 1)
        {
            return null;
        }

        var depth = 0;
        for (var i = returnsAt + 1; i < header.Count; i++)
        {
            if (header[i] == "(")
            {
                depth++;
            }
            else if (header[i] == ")")
            {
                depth--;
            }
        }

        if (depth != 0)
        {
            return null;
        }

        if (last == "EXECUTE" || (last == "AS" && header.Count >= 2 && header[^2] == "EXECUTE"))
        {
            var prefix = last == "EXECUTE" ? "AS " : string.Empty;
            return new NzProcedureCompletionContext(
                [
                    new NzProcedureSuggestion($"{prefix}OWNER", "run with the owner's permissions", "hdr_execute_as_owner_after_language"),
                    new NzProcedureSuggestion($"{prefix}CALLER", "run with the caller's permissions", "hdr_execute_as_caller")
                ],
                Variables: false);
        }

        if (last == "AS")
        {
            return null;
        }

        var hasLanguage = header.Any(word => word == "LANGUAGE");
        var hasExecute = header.Any(word => word == "EXECUTE");
        var remaining = NzProcedureCompletionCatalog.HeaderClauses
            .Where(clause => !clause.Label.StartsWith("LANGUAGE", StringComparison.Ordinal) || !hasLanguage)
            .Where(clause => !clause.Label.StartsWith("EXECUTE", StringComparison.Ordinal) || !hasExecute)
            .ToList();

        return remaining.Count > 0
            ? new NzProcedureCompletionContext(remaining, Variables: false)
            : null;
    }

    private static NzProcedureCompletionContext? BodyContext(
        IReadOnlyList<Token<NzToken>> tokens,
        bool returnsReftable,
        IReadOnlyList<string>? additionalLabels)
    {
        var stack = new List<Block>();
        var labels = new List<string>(additionalLabels ?? []);
        var declaring = false;

        for (var index = 0; index < tokens.Count; index++)
        {
            var word = Word(tokens[index]);
            var previous = index > 0 ? Word(tokens[index - 1]) : string.Empty;
            var next = index + 1 < tokens.Count ? Word(tokens[index + 1]) : string.Empty;

            if (word == "<" && previous == "<" && index + 1 < tokens.Count && IsWord(tokens[index + 1]))
            {
                labels.Add(tokens[index + 1].ToStringValue());
            }

            if (tokens[index].Kind == NzToken.StringLiteral)
            {
                continue;
            }

            if (word == "DECLARE")
            {
                declaring = true;
            }
            else if (word == "BEGIN")
            {
                declaring = false;
                stack.Add(new Block { Kind = BlockKind.Block });
            }
            else if (word == "IF" && previous != "END")
            {
                stack.Add(new Block { Kind = BlockKind.If });
            }
            else if (word == "LOOP" && previous != "END")
            {
                stack.Add(new Block { Kind = BlockKind.Loop });
            }
            else if (word == "CASE")
            {
                stack.Add(new Block { Kind = BlockKind.Case });
            }
            else if (word == "EXCEPTION"
                     && stack.Count > 0
                     && stack[^1].Kind == BlockKind.Block
                     && previous != "RAISE")
            {
                stack[^1].Exception = true;
            }
            else if (word == "END")
            {
                var closes = next == "IF" ? BlockKind.If : next == "LOOP" ? BlockKind.Loop : (BlockKind?)null;
                if (stack.Count > 0)
                {
                    var block = stack[^1];
                    if (closes is null || block.Kind == closes)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                }
            }
        }

        var last = tokens[^1];
        var lastWord = Word(last);
        var previousWord = tokens.Count > 1 ? Word(tokens[^2]) : string.Empty;
        var top = stack.Count > 0 ? stack[^1] : null;

        if (lastWord == "."
            && tokens.Count >= 2
            && IsWord(tokens[^2])
            && (tokens.Count < 3 || Word(tokens[^3]) != "."))
        {
            var fields = RecordFields(tokens, tokens[^2].ToStringValue());
            if (fields is not null)
            {
                return new NzProcedureCompletionContext(
                    fields.Select(field => new NzProcedureSuggestion(field, "record field", "raise_record_field")).ToList(),
                    Variables: false);
            }
        }

        if (declaring)
        {
            if (lastWord == "DECLARE" || lastWord == ";")
            {
                return new NzProcedureCompletionContext(
                    [new NzProcedureSuggestion("BEGIN", "start the block", "hdr_minimal_int4")],
                    Variables: false);
            }

            if (IsWord(last) && (previousWord == "DECLARE" || previousWord == ";"))
            {
                return new NzProcedureCompletionContext(
                    NzProcedureCompletionCatalog.DeclareTypes
                        .Concat(NzProcedureCompletionCatalog.DeclareModifiers)
                        .ToList(),
                    Variables: false);
            }

            if (lastWord == "CONSTANT")
            {
                return new NzProcedureCompletionContext(
                    NzProcedureCompletionCatalog.DeclareTypes
                        .Where(type => type.Label != "RECORD")
                        .ToList(),
                    Variables: false);
            }

            return null;
        }

        if (top is null || top.Kind == BlockKind.Case)
        {
            return null;
        }

        if (lastWord == "RAISE")
        {
            return new NzProcedureCompletionContext(NzProcedureCompletionCatalog.RaiseLevels, Variables: false);
        }

        if (lastWord == "WHEN"
            && top.Exception
            && (previousWord == "EXCEPTION" || previousWord == ";"))
        {
            return new NzProcedureCompletionContext(NzProcedureCompletionCatalog.HandlerConditions, Variables: false);
        }

        if (lastWord == "EXIT")
        {
            var suggestions = new List<NzProcedureSuggestion>
            {
                new("WHEN", "leave when a condition holds", "ctrl_loop_exit_when", "WHEN condition;")
            };
            suggestions.AddRange(labels.Select(label => new NzProcedureSuggestion(label, "loop label", "ctrl_labeled_loop")));
            return new NzProcedureCompletionContext(suggestions, Variables: false);
        }

        if (lastWord == "IN"
            && tokens.Count >= 3
            && IsWord(tokens[^2])
            && Word(tokens[^3]) == "FOR")
        {
            return new NzProcedureCompletionContext(NzProcedureCompletionCatalog.ForSources, Variables: false);
        }

        if (lastWord == "EXECUTE")
        {
            return new NzProcedureCompletionContext(
                [new NzProcedureSuggestion("IMMEDIATE", "run dynamic SQL", "sql_execute_immediate_ddl")],
                Variables: false);
        }

        if (lastWord == "RETURN" && returnsReftable)
        {
            return new NzProcedureCompletionContext(
                [new NzProcedureSuggestion("REFTABLE", "return the filled REFTABLENAME table", "sys_reftable_resultset", "REFTABLE;")],
                Variables: false);
        }

        var statementWords = CurrentStatementWords(tokens);
        if (statementWords.Count > 0 && statementWords[0] == "RAISE" && lastWord == ",")
        {
            // RAISE arguments must be variables or record fields (live-verified).
            return new NzProcedureCompletionContext([], Variables: true);
        }

        var assignment = lastWord == "=" && statementWords.Count == 2;
        if (ExpressionStarters.Contains(lastWord)
            || (lastWord == "WHEN" && previousWord == "EXIT")
            || assignment)
        {
            var values = new List<NzProcedureSuggestion>
            {
                new("NOT FOUND", "the last statement affected no row", "sql_found_rowcount"),
                new("FOUND", "the last statement affected a row", "sql_found_rowcount"),
                new("ROW_COUNT", "rows affected by the last statement", "sql_found_rowcount")
            };
            if (top.Exception)
            {
                values.Add(new NzProcedureSuggestion("SQLERRM", "message of the error being handled", "exc_sqlerrm_notice"));
            }

            return new NzProcedureCompletionContext(values, Variables: true, Functions: true);
        }

        var atStatementStart = StatementStartAfter.Contains(lastWord)
                               && (lastWord != "LOOP" || previousWord != "END")
                               && (lastWord != ">" || previousWord == ">");
        if (lastWord == "EXCEPTION" && top.Exception)
        {
            return new NzProcedureCompletionContext(NzProcedureCompletionCatalog.Handlers, Variables: false);
        }

        if (!atStatementStart)
        {
            return null;
        }

        var closers = new List<NzProcedureSuggestion>();
        if (top.Kind == BlockKind.If)
        {
            closers.AddRange(NzProcedureCompletionCatalog.IfClosers);
        }
        else if (top.Kind == BlockKind.Loop)
        {
            closers.AddRange(NzProcedureCompletionCatalog.LoopClosers);
        }
        else
        {
            if (top.Exception && lastWord == ";")
            {
                closers.AddRange(NzProcedureCompletionCatalog.Handlers);
            }

            closers.Add(new NzProcedureSuggestion("END;", "close the block", "ctrl_nested_begin"));
            if (!top.Exception)
            {
                closers.Add(new NzProcedureSuggestion(
                    "EXCEPTION",
                    "error handlers: WHEN OTHERS / WHEN TRANSACTION_ABORTED",
                    "exc_when_others"));
            }
        }

        var insideLoop = stack.Any(block => block.Kind == BlockKind.Loop);
        if (insideLoop && top.Kind != BlockKind.Loop)
        {
            closers.AddRange(NzProcedureCompletionCatalog.LoopClosers
                .Where(item => item.Label.StartsWith("EXIT", StringComparison.Ordinal)));
        }

        closers.AddRange(NzProcedureCompletionCatalog.Statements);
        return new NzProcedureCompletionContext(closers, Variables: true);
    }

    private static List<string> CurrentStatementWords(IReadOnlyList<Token<NzToken>> tokens)
    {
        var start = tokens.Count;
        while (start > 0)
        {
            var word = Word(tokens[start - 1]);
            var twoBack = start >= 2 ? Word(tokens[start - 2]) : string.Empty;
            if (word == ";" || word == "BEGIN" || word == "THEN" || word == "ELSE"
                || (word == "LOOP" && twoBack != "END"))
            {
                break;
            }

            start--;
        }

        var words = new List<string>(tokens.Count - start);
        for (var i = start; i < tokens.Count; i++)
        {
            words.Add(Word(tokens[i]));
        }

        return words;
    }

    private static List<string>? RecordFields(IReadOnlyList<Token<NzToken>> tokens, string name)
    {
        var target = name.ToUpperInvariant();
        var isRecord = false;
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < tokens.Count; index++)
        {
            var word = Word(tokens[index]);
            var previous = index > 0 ? Word(tokens[index - 1]) : string.Empty;

            if (word == target && (previous == ";" || previous == "DECLARE"))
            {
                for (var next = index + 1; next < tokens.Count && Word(tokens[next]) != ";"; next++)
                {
                    var type = Word(tokens[next]);
                    if (type is "RECORD" or "ROWTYPE")
                    {
                        isRecord = true;
                    }
                }
            }

            if (word == "FOR"
                && index + 2 < tokens.Count
                && Word(tokens[index + 1]) == target
                && Word(tokens[index + 2]) == "IN")
            {
                isRecord = true;
                if (index + 3 < tokens.Count && Word(tokens[index + 3]) == "SELECT")
                {
                    var list = SelectListFrom(tokens, index + 4, ["FROM", "LOOP"]);
                    foreach (var field in SelectListNames(list))
                    {
                        fields.Add(field);
                    }
                }
            }

            if (word == "SELECT")
            {
                var list = SelectListFrom(tokens, index + 1, ["INTO", "FROM"]);
                var after = index + 1 + list.Count;
                if (after + 1 < tokens.Count
                    && Word(tokens[after]) == "INTO"
                    && Word(tokens[after + 1]) == target)
                {
                    foreach (var field in SelectListNames(list))
                    {
                        fields.Add(field);
                    }
                }
            }
        }

        return isRecord ? fields.ToList() : null;
    }

    private static List<Token<NzToken>> SelectListFrom(
        IReadOnlyList<Token<NzToken>> tokens,
        int start,
        IReadOnlyList<string> stops)
    {
        var list = new List<Token<NzToken>>();
        var depth = 0;
        for (var index = start; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var word = Word(token);
            if (word == "(")
            {
                depth++;
            }
            else if (word == ")")
            {
                depth--;
            }

            if (depth == 0 && (stops.Contains(word) || word == ";"))
            {
                break;
            }

            list.Add(token);
        }

        return list;
    }

    private static List<string> SelectListNames(IReadOnlyList<Token<NzToken>> items)
    {
        var names = new List<string>();
        var current = new List<Token<NzToken>>();
        var depth = 0;

        void Flush()
        {
            var words = current.Select(Word).ToList();
            var asAt = words.LastIndexOf("AS");
            if (asAt >= 0 && asAt + 1 < current.Count && IsWord(current[asAt + 1]))
            {
                names.Add(current[asAt + 1].ToStringValue());
            }
            else if (current.Count > 0
                     && current.Select((token, index) => index % 2 == 0 ? IsWord(token) : Word(token) == ".")
                         .All(value => value))
            {
                names.Add(current[^1].ToStringValue());
            }

            current = [];
        }

        foreach (var token in items)
        {
            var word = Word(token);
            if (word == "(")
            {
                depth++;
            }
            else if (word == ")")
            {
                depth--;
            }

            if (word == "," && depth == 0)
            {
                Flush();
            }
            else
            {
                current.Add(token);
            }
        }

        Flush();
        return names;
    }

    private static int FindCreateBefore(IReadOnlyList<Token<NzToken>> tokens, int procedureIndex)
    {
        for (var index = procedureIndex - 1; index >= 0 && index >= procedureIndex - 4; index--)
        {
            if (tokens[index].Kind == NzToken.Semicolon)
            {
                return -1;
            }

            if (Word(tokens[index]) == "CREATE")
            {
                return index;
            }
        }

        return -1;
    }

    private static int IndexOfWord(IReadOnlyList<Token<NzToken>> tokens, string word, int start)
    {
        for (var index = start; index < tokens.Count; index++)
        {
            if (Word(tokens[index]) == word)
            {
                return index;
            }
        }

        return -1;
    }

    private static int LastIndexOfWord(IReadOnlyList<Token<NzToken>> tokens, string word)
        => LastIndexOfWord(tokens, word, tokens.Count);

    private static int LastIndexOfWord(IReadOnlyList<Token<NzToken>> tokens, string word, int endExclusive)
    {
        for (var index = endExclusive - 1; index >= 0; index--)
        {
            if (Word(tokens[index]) == word)
            {
                return index;
            }
        }

        return -1;
    }

    private static string Word(Token<NzToken> token) => token.ToStringValue().ToUpperInvariant();

    private static bool IsWord(Token<NzToken> token)
    {
        var text = token.ToStringValue();
        if (text.Length == 0 || !(char.IsLetter(text[0]) || text[0] == '_'))
        {
            return false;
        }

        for (var index = 1; index < text.Length; index++)
        {
            var ch = text[index];
            if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '$'))
            {
                return false;
            }
        }

        return true;
    }
}
