using JustyBase.NetezzaSqlParser.Completion;
using JustyBase.NetezzaSqlParser.Visitor;

namespace JustyBase.Tests.NetezzaSqlParser;

/// <summary>
/// NZPLSQL completion parity with the VS Code reference
/// (<c>completionProcedureResolver.ts</c>). Every suggestion names the
/// live-verified matrix case that proves Netezza accepts it.
/// </summary>
public sealed class NzProcedureCompletionTests
{
    private readonly NzCompletionEngine _engine;

    public NzProcedureCompletionTests()
    {
        var schema = (InMemorySchemaProvider)SqlTestHelpers.CreateStandardMockSchema();
        _engine = new NzCompletionEngine(schema);
    }

    private IReadOnlyList<CompletionItem> Complete(string sql) =>
        _engine.GetCompletions(sql, sql.Length);

    private static bool HasLabel(IReadOnlyList<CompletionItem> items, string label) =>
        items.Any(item => item.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

    private static CompletionItem? Find(IReadOnlyList<CompletionItem> items, string label) =>
        items.FirstOrDefault(item => item.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Header_AfterReturns_SuggestsReturnTypes()
    {
        var items = Complete("CREATE PROCEDURE p() RETURNS ");

        Assert.True(HasLabel(items, "INT4"));
        Assert.True(HasLabel(items, "REFTABLE"));
        Assert.All(items, item => Assert.False(string.IsNullOrWhiteSpace(item.ProvenBy)));
    }

    [Fact]
    public void Header_AfterLanguage_SuggestsNzplsql()
    {
        var items = Complete("CREATE PROCEDURE p() RETURNS INT4 LANGUAGE ");

        Assert.Equal(["NZPLSQL"], items.Select(item => item.Label));
        Assert.Equal("hdr_minimal_int4", items[0].ProvenBy);
    }

    [Fact]
    public void Header_AfterNzplsql_SuggestsBodySkeleton()
    {
        var items = Complete("CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL ");

        var body = Find(items, "AS BEGIN_PROC");
        Assert.NotNull(body);
        Assert.Contains("BEGIN_PROC", body!.InsertText, StringComparison.Ordinal);
        Assert.Contains("END_PROC", body.InsertText, StringComparison.Ordinal);
    }

    [Fact]
    public void Header_AfterExecute_SuggestsOwnerAndCaller()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL EXECUTE ");

        Assert.True(HasLabel(items, "AS OWNER"));
        Assert.True(HasLabel(items, "AS CALLER"));
        Assert.All(items, item => Assert.StartsWith("hdr_execute_as", item.ProvenBy));
    }

    [Fact]
    public void EmptyBody_SuggestsDeclareAndBegin()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC ");

        Assert.True(HasLabel(items, "DECLARE"));
        Assert.True(HasLabel(items, "BEGIN"));
        Assert.DoesNotContain(items, item => item.Label == "END_PROC");
    }

    [Fact]
    public void Declare_AfterVariableName_SuggestsTypesAndModifiers()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC DECLARE x ");

        Assert.True(HasLabel(items, "INTEGER"));
        Assert.True(HasLabel(items, "VARCHAR"));
        Assert.True(HasLabel(items, "ALIAS FOR"));
        Assert.True(HasLabel(items, "VARRAY"));
    }

    [Fact]
    public void Declare_AfterSemicolon_SuggestsBegin()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC DECLARE x INT4; ");

        Assert.Equal(["BEGIN"], items.Select(item => item.Label));
    }

    [Fact]
    public void Raise_SuggestsOnlyLiveVerifiedLevels()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC BEGIN RAISE ");

        Assert.True(HasLabel(items, "NOTICE"));
        Assert.True(HasLabel(items, "EXCEPTION"));
        Assert.True(HasLabel(items, "DEBUG"));
        Assert.False(HasLabel(items, "ERROR"));
        Assert.False(HasLabel(items, "FATAL"));
    }

    [Fact]
    public void RaiseArguments_SuggestDeclaredVariables()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "DECLARE msg VARCHAR(100); BEGIN RAISE NOTICE 'x', ");

        var variable = Find(items, "msg");
        Assert.NotNull(variable);
        Assert.Equal(CompletionKind.Variable, variable!.Kind);
        Assert.All(items, item => Assert.Equal(CompletionKind.Variable, item.Kind));
    }

    [Fact]
    public void InsideIf_SuggestsIfClosers()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN IF x > 0 THEN ");

        Assert.True(HasLabel(items, "ELSIF"));
        Assert.True(HasLabel(items, "ELSE"));
        Assert.True(HasLabel(items, "END IF;"));
        Assert.True(HasLabel(items, "IF"));
    }

    [Fact]
    public void InsideLoop_SuggestsLoopClosersAndExit()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN <<lbl>> LOOP ");

        Assert.True(HasLabel(items, "END LOOP;"));
        Assert.True(HasLabel(items, "EXIT WHEN"));
        Assert.True(HasLabel(items, "EXIT"));
    }

    [Fact]
    public void Exit_SuggestsWhenAndLabels()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN <<lbl>> LOOP EXIT ");

        Assert.True(HasLabel(items, "WHEN"));
        Assert.True(HasLabel(items, "lbl"));
    }

    [Fact]
    public void ExceptionSection_SuggestsLiveVerifiedHandlers()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN EXCEPTION WHEN ");

        Assert.True(HasLabel(items, "OTHERS"));
        Assert.True(HasLabel(items, "TRANSACTION_ABORTED"));
    }

    [Fact]
    public void ExpressionPosition_SuggestsFoundAndRowCount()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN IF ");

        Assert.True(HasLabel(items, "FOUND"));
        Assert.True(HasLabel(items, "NOT FOUND"));
        Assert.True(HasLabel(items, "ROW_COUNT"));
        Assert.Contains(items, item => item.Kind == CompletionKind.Function);
    }

    [Fact]
    public void ReturnInRefTableProcedure_SuggestsRefTable()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS REFTABLE(t) LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN RETURN ");

        var reftable = Find(items, "REFTABLE");
        Assert.NotNull(reftable);
        Assert.Equal("sys_reftable_resultset", reftable!.ProvenBy);
    }

    [Fact]
    public void RecordVariable_SuggestsSelectListFields()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "DECLARE r RECORD; BEGIN FOR r IN SELECT customer_id, customer_name FROM customers LOOP r.");

        Assert.True(HasLabel(items, "customer_id"));
        Assert.True(HasLabel(items, "customer_name"));
        Assert.All(items, item => Assert.Equal("raise_record_field", item.ProvenBy));
    }

    [Fact]
    public void CompleteProcedure_DoesNotOfferProceduralSuggestions()
    {
        var items = Complete(
            "CREATE PROCEDURE p() RETURNS INT4 LANGUAGE NZPLSQL AS BEGIN_PROC " +
            "BEGIN RETURN; END; END_PROC; SELECT ");

        Assert.DoesNotContain(items, item => item.ProvenBy is not null);
        Assert.DoesNotContain(items, item => item.Label == "AS BEGIN_PROC");
    }

    [Fact]
    public void OrdinarySelect_DoesNotOfferProceduralSuggestions()
    {
        var items = Complete("SELECT ");

        Assert.DoesNotContain(items, item => item.ProvenBy is not null);
    }

    [Fact]
    public void Catalog_EverySuggestionHasProvenanceAndNoRejectedConstructs()
    {
        var knownMatrixCases = new HashSet<string>(StringComparer.Ordinal)
        {
            "args_arity_too_few", "args_boolean", "args_char_varying", "args_default_rejected",
            "args_in_prefix", "args_inout_rejected", "args_named_lenient", "args_null_passed",
            "args_numeric_ps", "args_out_rejected", "args_type_mismatch", "args_types_multi",
            "args_types_single", "args_varargs", "ctrl_case_expressions", "ctrl_case_if_loop_record",
            "ctrl_case_missing_end", "ctrl_case_rejected", "ctrl_continue_rejected",
            "ctrl_else_if_nested", "ctrl_elseif_alias", "ctrl_elseif_chain",
            "ctrl_exit_in_nested_block_leaves_block", "ctrl_exit_label_from_nested_block",
            "ctrl_extra_end", "ctrl_for_in_execute_dynamic", "ctrl_for_range", "ctrl_for_reverse",
            "ctrl_for_select_undeclared", "ctrl_if_elsif_else", "ctrl_labeled_loop",
            "ctrl_loop_exit_when", "ctrl_missing_begin_end", "ctrl_missing_end_if",
            "ctrl_nested_begin", "ctrl_nested_exception_case", "ctrl_nested_if_labeled_loops_case",
            "ctrl_while", "cursor_explicit_rejected", "decl_alias_for_dollar",
            "decl_constant_not_null_default", "decl_constant_reassign", "decl_double_precision",
            "decl_missing_semicolon_lenient", "decl_nested_block_shadow", "decl_not_null_assign_null",
            "decl_percent_type", "decl_record_for_select", "decl_record_select_into", "decl_rowtype",
            "decl_rowtype_select_into", "decl_scalar_types", "decl_varray", "decl_varray_methods",
            "exc_named_rejected", "exc_nested_catch", "exc_sqlerrm_notice", "exc_sqlstate_rejected",
            "exc_sqlstate_var_rejected", "exc_when_others", "exc_when_transaction_aborted",
            "exc_without_handler_rejected", "exec_immediate_into_rejected", "hdr_bad_language_rejected",
            "hdr_bare_begin_rejected", "hdr_character_varying", "hdr_dollar_quote_rejected",
            "hdr_execute_as_caller", "hdr_execute_as_owner_after_language", "hdr_int8",
            "hdr_is_rejected", "hdr_language_before_returns", "hdr_minimal_int4",
            "hdr_missing_end_proc_rejected", "hdr_no_language_rejected", "hdr_no_or_replace",
            "hdr_no_return_raise_only", "hdr_no_returns_rejected", "hdr_reftable",
            "hdr_returns_bigint", "hdr_returns_boolean", "hdr_returns_date",
            "hdr_returns_numeric_plain", "hdr_returns_numeric_ps", "hdr_returns_timestamp",
            "hdr_returns_varchar_n", "hdr_string_body", "hdr_varchar_any",
            "insert_returning_into_rejected", "raise_debug", "raise_error_rejected",
            "raise_expression_rejected", "raise_function_call_rejected", "raise_literal_rejected",
            "raise_no_message_rejected", "raise_notice_variable", "raise_record_field",
            "raise_warning_rejected", "sql_call_in_proc", "sql_commit_in_proc",
            "sql_derived_table_needs_alias", "sql_execute_immediate_ddl", "sql_execute_using_rejected",
            "sql_found_rowcount", "sql_get_diagnostics_rejected", "sql_insert_update_delete",
            "sql_null_rejected", "sql_perform_rejected", "sql_quote_ident_literal",
            "sql_rollback_in_proc", "sql_select_into", "sql_select_into_multi",
            "sql_select_without_into_rejected", "sql_truncate", "sys_autocommit_off",
            "sys_autocommit_on", "sys_comments", "sys_goto_rejected", "sys_reftable_resultset",
            "sys_return_no_expr", "sys_trailing_semicolons"
        };

        foreach (var (tableName, table) in NzProcedureCompletionCatalog.AllTables)
        {
            Assert.NotEmpty(table);
            Assert.All(table, suggestion =>
            {
                Assert.False(string.IsNullOrWhiteSpace(suggestion.Label), $"{tableName} label");
                Assert.False(string.IsNullOrWhiteSpace(suggestion.ProvenBy), $"{tableName} provenance");
                Assert.Contains(suggestion.ProvenBy, knownMatrixCases);
                Assert.DoesNotContain("${", suggestion.InsertText ?? string.Empty, StringComparison.Ordinal);
            });
        }

        var labels = NzProcedureCompletionCatalog.AllTables.Values
            .SelectMany(table => table)
            .Select(suggestion => suggestion.Label)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain("PERFORM", labels);
        Assert.DoesNotContain("CURSOR", labels);
        Assert.DoesNotContain("RAISE ERROR", labels);
        Assert.DoesNotContain("CASE", labels);
    }
}
