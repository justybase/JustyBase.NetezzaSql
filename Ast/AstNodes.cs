using JustyBase.NetezzaSqlParser.Lexer;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Ast;

// ====== Position and Error Types ======

public record SourcePosition(int Line, int Column, int Absolute)
{
    public static SourcePosition FromToken(Token<NzToken> token) =>
        new(token.Position.Line, token.Position.Column, token.Position.Absolute);

    public static SourcePosition FromOffset(string text, int offset)
    {
        var line = 1;
        var column = 1;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }
        return new SourcePosition(line, column, offset);
    }
}

public record ValidationError(string Message, string Severity, SourcePosition Position, string Code,
    int EndLine = 0, int EndColumn = 0, string? SuggestedFix = null);

// ====== Core SQL Types ======

public record ColumnInfo(string Name, string? Alias = null, SourcePosition? Position = null, string? DataType = null, string? Description = null);

public record TableInfo(
    string Name,
    string? Schema = null,
    string? Database = null,
    bool IsCte = false,
    bool IsTempTable = false,
    string? Alias = null,
    IReadOnlyList<ColumnInfo>? Columns = null,
    SourcePosition? Position = null,
    bool IsView = false,
    bool IsExternal = false,
    bool IsDerived = false
);

public record CteInfo(
    string Name,
    bool Recursive,
    IReadOnlyList<ColumnInfo>? Columns = null
);

public record Scope(
    Dictionary<string, TableInfo> Tables,
    Dictionary<string, CteInfo> Ctes,
    Scope? Parent = null,
    int Level = 0
);

public record ValidationResult(
    bool Valid,
    IReadOnlyList<ValidationError> Errors,
    IReadOnlyList<ValidationError> Warnings,
    Scope Scope
);

// ====== AST Node Base ======

public abstract record AstNode(SourcePosition Position);

// ====== Statements ======

public abstract record Statement(SourcePosition Position) : AstNode(Position);

public record SelectStatement(
    SourcePosition Position,
    SelectModifier? Modifier,
    IReadOnlyList<SelectItem> SelectList,
    IReadOnlyList<TableReference>? From,
    Expression? Where,
    IReadOnlyList<Expression>? GroupBy,
    Expression? Having,
    IReadOnlyList<OrderByItem>? OrderBy,
    LimitClause? Limit,
    IReadOnlyList<SetOperation>? SetOperations,
    IReadOnlyList<SelectStatement>? CompoundSelects,
    WithClause? With,
    bool HasInto = false,
    OffsetFetchClause? OffsetFetch = null,
    // Mssql: SELECT TOP (...) kept as an opaque offset-stable token range so
    // the formatter can reproduce the original clause faithfully. Null for all
    // other dialects.
    IReadOnlyList<Token<NzToken>>? TopTokens = null,
    IReadOnlyList<Expression>? DistinctOn = null,
    // SQLite: WINDOW name AS (...) clause kept as an opaque offset-stable
    // token range until deeper window-specification AST work lands.
    IReadOnlyList<Token<NzToken>>? SqliteWindowTokens = null,
    // Access: TOP / external database / WITH OWNERACCESS OPTION metadata.
    AccessQueryOptions? AccessOptions = null
) : Statement(Position)
{
    /// <summary>Rows of a VALUES query; null for an ordinary SELECT.</summary>
    public IReadOnlyList<IReadOnlyList<Expression>>? ValuesRows { get; init; }
}

public record InsertStatement(
    SourcePosition Position,
    TableName Target,
    IReadOnlyList<string>? Columns,
    IReadOnlyList<IReadOnlyList<Expression>>? Values,
    SelectStatement? SourceQuery,
    ReturningClause? Returning = null,
    // Mssql: OUTPUT clause as an opaque offset-stable token range.
    IReadOnlyList<Token<NzToken>>? OutputTokens = null,
    bool MySqlIgnore = false,
    IReadOnlyList<Token<NzToken>>? MySqlOnDuplicateKeyUpdateTokens = null,
    PostgreSqlOnConflictClause? OnConflict = null,
    // SQLite: INSERT OR ROLLBACK|ABORT|REPLACE|FAIL|IGNORE clause tokens.
    IReadOnlyList<Token<NzToken>>? SqliteOrTokens = null
) : Statement(Position)
{
    public bool DefaultValues { get; init; }
}

public record UpdateStatement(
    SourcePosition Position,
    TableName Target,
    string? Alias,
    IReadOnlyList<UpdateSetItem> SetItems,
    IReadOnlyList<TableReference>? From,
    Expression? Where,
    ReturningClause? Returning = null,
    // Mssql: OUTPUT clause as an opaque offset-stable token range.
    IReadOnlyList<Token<NzToken>>? OutputTokens = null,
    // SQLite: UPDATE OR ROLLBACK|ABORT|REPLACE|FAIL|IGNORE clause tokens.
    IReadOnlyList<Token<NzToken>>? SqliteOrTokens = null,
    // Access keeps the complete target reference so joined UPDATE syntax can
    // be validated and formatted without losing joins or identifier quotes.
    TableReference? AccessTargetReference = null
) : Statement(Position);

public record DeleteStatement(
    SourcePosition Position,
    TableName Target,
    string? Alias,
    Expression? Where,
    ReturningClause? Returning = null,
    // Mssql: OUTPUT clause as an opaque offset-stable token range.
    IReadOnlyList<Token<NzToken>>? OutputTokens = null,
    // Mssql: optional FROM join source after OUTPUT (DELETE t OUTPUT ... FROM s).
    IReadOnlyList<TableReference>? From = null,
    // Access keeps the complete target reference for joined DELETE syntax.
    TableReference? AccessTargetReference = null,
    bool AccessWildcard = false
) : Statement(Position)
{
    public bool PostgreSqlUsing { get; init; }
}

public record MergeStatement(
    SourcePosition Position,
    TableName Target,
    string? TargetAlias,
    TableSource Source,
    Expression OnCondition,
    IReadOnlyList<MergeClause> Clauses
) : Statement(Position)
{
    public ReturningClause? Returning { get; init; }
}

public abstract record MergeClause(SourcePosition Position) : AstNode(Position)
{
    public bool NotMatchedBySource { get; init; }
}

public record MergeMatchedUpdateClause(
    SourcePosition Position,
    Expression? Condition,
    IReadOnlyList<UpdateSetItem> SetItems,
    Expression? Where
) : MergeClause(Position);

public record MergeMatchedDeleteClause(
    SourcePosition Position,
    Expression? Condition
) : MergeClause(Position);

public record MergeNotMatchedInsertClause(
    SourcePosition Position,
    Expression? Condition,
    IReadOnlyList<string>? Columns,
    IReadOnlyList<Expression> Values
) : MergeClause(Position);

public record CreateTableStatement(
    SourcePosition Position,
    TableName Table,
    bool IfNotExists,
    bool Temporary,
    bool Global,
    IReadOnlyList<ColumnDefinition>? Columns,
    IReadOnlyList<TableConstraint>? Constraints,
    SelectStatement? AsSelect,
    DistributeClause? Distribute,
    OrganizeClause? Organize,
    IReadOnlyList<Token<NzToken>>? MySqlTableOptionTokens = null
) : Statement(Position);

public record CreateViewStatement(
    SourcePosition Position,
    TableName View,
    bool OrReplace,
    IReadOnlyList<string>? ColumnAliases,
    SelectStatement Query
) : Statement(Position);

public record CreateProcedureStatement(
    SourcePosition Position,
    TableName Procedure,
    bool OrReplace,
    IReadOnlyList<ProcedureParameter>? Parameters,
    string? Returns,
    ExecuteAs? ExecuteAs,
    string Language,
    ProcedureBody Body
) : Statement(Position);

public enum ProcedureParameterMode { In, Out, InOut }

public record ProcedureParameter(
    SourcePosition Position,
    string Name,
    ProcedureParameterMode Mode
);

public record CreateExternalTableStatement(
    SourcePosition Position,
    TableName Table,
    TableName? SameAs,
    IReadOnlyList<ColumnDefinition>? Columns,
    IReadOnlyList<ExternalTableOption>? Options
) : Statement(Position);

public record CreateSequenceStatement(
    SourcePosition Position,
    TableName Sequence
) : Statement(Position);

public record DropStatement(
    SourcePosition Position,
    string ObjectType,
    IReadOnlyList<TableName> Targets,
    bool IfExists
) : Statement(Position)
{
    public bool IfExistsBeforeTarget { get; init; }
    public string? DropBehavior { get; init; }
}

public record AlterTableStatement(
    SourcePosition Position,
    TableName Table,
    IReadOnlyList<AlterTableAction>? Actions = null
) : Statement(Position);

public abstract record AlterTableAction(SourcePosition Position, string RawSql) : AstNode(Position);
public record AddColumnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record AddConstraintAlterAction(
    SourcePosition Position, string RawSql, IReadOnlyList<ConstraintKeyColumn>? KeyColumns = null)
    : AlterTableAction(Position, RawSql);

/// <summary>A column named in the key list of PRIMARY KEY / UNIQUE / FOREIGN KEY (before REFERENCES).</summary>
public record ConstraintKeyColumn(string Name, SourcePosition Position, int Length);
public record AlterColumnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record DropColumnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record DropConstraintAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record ModifyColumnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record RenameColumnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record RenameToAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record OwnerToAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record SetPrivilegesAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record OrganizeOnAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record CascadeAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);
public record UnknownAlterAction(SourcePosition Position, string RawSql) : AlterTableAction(Position, RawSql);

public record TruncateStatement(
    SourcePosition Position,
    TableName Table
) : Statement(Position);

public record LockStatement(
    SourcePosition Position,
    TableName Table
) : Statement(Position);

public record GroomStatement(
    SourcePosition Position,
    TableName Table,
    GroomMode? Mode,
    GroomReclaim? Reclaim
) : Statement(Position);

public record GenerateStatisticsStatement(
    SourcePosition Position,
    TableName Table,
    bool Express,
    IReadOnlyList<string>? Columns
) : Statement(Position);

public record CommentStatement(
    SourcePosition Position,
    string ObjectType,
    TableName Object,
    string? Column,
    string Comment,
    SourcePosition? ColumnPosition = null
) : Statement(Position);

public record GrantStatement(
    SourcePosition Position
) : Statement(Position);

public record RevokeStatement(
    SourcePosition Position
) : Statement(Position);

public record WithClause(
    SourcePosition Position,
    bool Recursive,
    IReadOnlyList<CteDefinition> Ctes
) : AstNode(Position);

public record CteDefinition(
    SourcePosition Position,
    string Name,
    IReadOnlyList<string>? Columns,
    SelectStatement Query
) : AstNode(Position)
{
    public string? Materialization { get; init; }
}

public record SetStatement(
    SourcePosition Position
) : Statement(Position);

public record BeginStatement(
    SourcePosition Position
) : Statement(Position);

public record CommitStatement(
    SourcePosition Position
) : Statement(Position);

public record RollbackStatement(
    SourcePosition Position
) : Statement(Position);

public record CallStatement(
    SourcePosition Position,
    TableName Procedure
) : Statement(Position);

public record VariableSetStatement(
    SourcePosition Position,
    Expression Value
) : Statement(Position);

// ====== Clauses ======

public record SelectModifier(bool Distinct, bool All, bool DistinctRow = false);

public record SelectItem(
    SourcePosition Position,
    Expression Expression,
    string? Alias,
    char? AliasQuote = null,
    bool ImplicitAlias = false
) : AstNode(Position);

public record TableReference(
    SourcePosition Position,
    TableSource Source,
    IReadOnlyList<JoinClause>? Joins,
    // Mssql: CROSS/OUTER APPLY sources chained after the base table source.
    IReadOnlyList<ApplyClause>? Applies = null
) : AstNode(Position);

public record ApplyClause(
    SourcePosition Position,
    bool Outer,
    TableSource Source
) : AstNode(Position);

public record TableSource(
    SourcePosition Position,
    TableName? Table,
    SelectStatement? Subquery,
    string? Alias,
    bool FunctionSource = false,
    SourcePosition? AliasPosition = null,
    bool Lateral = false,
    FunctionCall? TableFunction = null,
    char? AliasQuote = null
) : AstNode(Position)
{
    public IReadOnlyList<string>? ColumnAliases { get; init; }
    public bool WithOrdinality { get; init; }
}

public record TableName(
    string Name,
    string? Schema = null,
    string? Database = null,
    bool MySqlDatabaseQualified = false,
    char? NameQuote = null,
    char? SchemaQuote = null,
    char? DatabaseQuote = null,
    bool IsScriptVariable = false,
    SourcePosition? Position = null,
    int? EndLine = null,
    int? EndColumn = null
);

public record JoinClause(
    SourcePosition Position,
    JoinType Type,
    bool Natural,
    TableSource Source,
    Expression? OnCondition,
    IReadOnlyList<string>? UsingColumns
) : AstNode(Position);

public enum JoinType
{
    Inner, Left, Right, Full, Cross, Implicit
}

public record OrderByItem(
    SourcePosition Position,
    Expression Expression,
    bool Descending,
    bool NullsFirst
) : AstNode(Position);

public enum LimitClauseSyntax
{
    Limit,
    Fetch,
    MySqlComma
}

public record LimitClause(
    SourcePosition Position,
    int Limit,
    int? Offset,
    LimitClauseSyntax Syntax = LimitClauseSyntax.Limit,
    // SQLite: raw LIMIT clause tokens when an operand is a bound parameter
    // or expression that a numeric Limit cannot represent (LIMIT ?).
    IReadOnlyList<Token<NzToken>>? SqliteTokens = null,
    // Script variables (for example LIMIT &LIMIT_CNT) cannot be represented
    // by the numeric Limit/Offset properties. Preserve their tokens so the
    // formatter and authoring pipeline can round-trip the original clause.
    IReadOnlyList<Token<NzToken>>? RawTokens = null
) : AstNode(Position);

public enum FetchDirection
{
    First,
    Next
}

/// <summary>
/// Structural representation of ANSI OFFSET/FETCH. <see cref="LimitClause"/>
/// remains populated for compatibility with existing consumers; this node
/// preserves syntax that cannot be represented by a numeric LIMIT alone.
/// </summary>
public record OffsetFetchClause(
    SourcePosition Position,
    int? Offset,
    int? FetchCount,
    FetchDirection Direction,
    bool Only,
    bool Percent = false,
    bool WithTies = false
) : AstNode(Position);

public record SetOperation(
    SourcePosition Position,
    SetOperationType Type,
    bool All
) : AstNode(Position);

public enum SetOperationType
{
    Union, Intersect, Except
}

public record IntoClause(
    SourcePosition Position,
    IReadOnlyList<string> Variables
) : AstNode(Position);

// ====== DDL Elements ======

public record ColumnDefinition(
    SourcePosition Position,
    string Name,
    DataTypeInfo Type,
    bool NotNull,
    Expression? DefaultValue,
    IReadOnlyList<ColumnConstraint>? Constraints,
    IReadOnlyList<Token<NzToken>>? MySqlAttributeTokens = null
) : AstNode(Position);

public record DataTypeInfo(
    SourcePosition Position,
    string Name,
    IReadOnlyList<string>? Parameters
) : AstNode(Position);

public abstract record ColumnConstraint(SourcePosition Position) : AstNode(Position);
public record NotNullConstraint(SourcePosition Position) : ColumnConstraint(Position);
public record NullConstraint(SourcePosition Position) : ColumnConstraint(Position);
public record DefaultConstraint(SourcePosition Position, Expression Value) : ColumnConstraint(Position);
public record PrimaryKeyColumnConstraint(SourcePosition Position) : ColumnConstraint(Position);
public record UniqueColumnConstraint(SourcePosition Position) : ColumnConstraint(Position);
public record ReferencesConstraint(
    SourcePosition Position,
    TableName ReferencedTable,
    IReadOnlyList<string>? Columns,
    // SQLite and Netezza: opaque referential-action tail tokens (ON DELETE ...,
    // MATCH ..., DEFERRABLE ...). Kept as tokens so formatting preserves source.
    IReadOnlyList<Token<NzToken>>? TailTokens = null
) : ColumnConstraint(Position);
public record NamedColumnConstraint(SourcePosition Position, string Name, ColumnConstraint Constraint)
    : ColumnConstraint(Position);

public abstract record TableConstraint(SourcePosition Position) : AstNode(Position);
public record PrimaryKeyConstraint(
    SourcePosition Position,
    IReadOnlyList<string>? Columns,
    string? Name,
    // SQLite: opaque ON CONFLICT clause tokens (ON CONFLICT REPLACE, ...).
    IReadOnlyList<Token<NzToken>>? SqliteConflictTokens = null
) : TableConstraint(Position);
public record UniqueConstraint(
    SourcePosition Position,
    IReadOnlyList<string>? Columns,
    string? Name,
    // SQLite: opaque ON CONFLICT clause tokens (ON CONFLICT IGNORE, ...).
    IReadOnlyList<Token<NzToken>>? SqliteConflictTokens = null
) : TableConstraint(Position);
public record ForeignKeyConstraint(
    SourcePosition Position,
    IReadOnlyList<string>? Columns,
    TableName ReferencedTable,
    IReadOnlyList<string>? ReferencedColumns,
    string? Name,
    // SQLite: opaque referential-action tail tokens (ON DELETE CASCADE, MATCH,
    // DEFERRABLE INITIALLY DEFERRED, ...).
    IReadOnlyList<Token<NzToken>>? SqliteTailTokens = null
) : TableConstraint(Position);
public record CheckConstraint(SourcePosition Position, Expression Condition)
    : TableConstraint(Position);
public record CheckColumnConstraint(SourcePosition Position, Expression Condition)
    : ColumnConstraint(Position);

public record DistributeClause(
    SourcePosition Position,
    bool Random,
    IReadOnlyList<string>? Columns
) : AstNode(Position);

public record OrganizeClause(
    SourcePosition Position,
    IReadOnlyList<string> Columns
) : AstNode(Position);

public record GroomMode(SourcePosition Position, GroomModeKind Kind) : AstNode(Position);
public enum GroomModeKind { Records, Pages, Versions, All }
public record GroomReclaim(SourcePosition Position, bool Backupset, bool None) : AstNode(Position);

public enum ExecuteAs { Owner, Caller }

// ====== External Table ======

public record ExternalTableOption(
    SourcePosition Position,
    string Name,
    ExternalOptionValue? Value
) : AstNode(Position);

public abstract record ExternalOptionValue(SourcePosition Position) : AstNode(Position);
public record ExternalStringValue(SourcePosition Position, string Value) : ExternalOptionValue(Position);
public record ExternalNumberValue(SourcePosition Position, long Value) : ExternalOptionValue(Position);
public record ExternalIdentifierValue(SourcePosition Position, string Value) : ExternalOptionValue(Position);

// ====== Expressions ======

public abstract record Expression(SourcePosition Position) : AstNode(Position);

public record ColumnReference(
    SourcePosition Position,
    string? Qualifier,
    string Name,
    char? NameQuote = null,
    char? QualifierQuote = null,
    bool IsScriptVariable = false
) : Expression(Position);

public record StarExpression(
    SourcePosition Position,
    string? Qualifier
) : Expression(Position);

public record Literal(SourcePosition Position, LiteralKind Kind, string Value) : Expression(Position);

public enum LiteralKind
{
    Number, String, Date, Null, BooleanTrue, BooleanFalse, Blob
}

public record TypeLiteral(
    SourcePosition Position,
    string TypeName,
    string Value
) : Expression(Position);

public record FunctionCall(
    SourcePosition Position,
    string Name,
    string? Schema,
    bool Distinct,
    bool StarArgument,
    IReadOnlyList<Expression>? Arguments,
    FilterClause? Filter,
    OverClause? Over,
    WithinGroupClause? WithinGroup = null,
    IReadOnlyList<OrderByItem>? ArgumentOrderBy = null
) : Expression(Position)
{
    public IReadOnlyList<Token<NzToken>>? PostgreSqlTokens { get; init; }
    public IReadOnlyList<string>? ResultColumnNames { get; init; }
}

public record WithinGroupClause(
    SourcePosition Position,
    IReadOnlyList<OrderByItem>? OrderBy
) : AstNode(Position);

public record FilterClause(
    SourcePosition Position,
    Expression Condition
) : Expression(Position);

public record OverClause(
    SourcePosition Position,
    IReadOnlyList<Expression>? PartitionBy,
    IReadOnlyList<OrderByItem>? OrderBy,
    WindowFrame? Frame,
    // SQLite: OVER window-name (a named WINDOW clause reference).
    string? WindowName = null
) : AstNode(Position);

public record WindowFrame(
    SourcePosition Position,
    WindowFrameUnit Unit,
    FrameBound? Start,
    FrameBound? End,
    ExcludeClause? Exclude
) : AstNode(Position);

public enum WindowFrameUnit { Rows, Range, Groups }

public record FrameBound(
    SourcePosition Position,
    FrameBoundKind Kind,
    long? Value
) : AstNode(Position);

public enum FrameBoundKind
{
    CurrentRow, UnboundedPreceding, UnboundedFollowing,
    Preceding, Following
}

public record ExcludeClause(
    SourcePosition Position,
    ExcludeKind Kind
) : AstNode(Position);

public enum ExcludeKind { CurrentRow, Group, Ties, NoOthers }

public record CaseExpression(
    SourcePosition Position,
    Expression? Value,
    IReadOnlyList<WhenThenClause> WhenClauses,
    Expression? ElseClause
) : Expression(Position);

public record WhenThenClause(
    SourcePosition Position,
    Expression When,
    Expression Then
) : AstNode(Position);

public record CastExpression(
    SourcePosition Position,
    Expression Expression,
    DataTypeInfo TargetType
) : Expression(Position);

public record BinaryExpression(
    SourcePosition Position,
    BinaryOperator Operator,
    Expression Left,
    Expression Right,
    string? OperatorText = null
) : Expression(Position);

public enum BinaryOperator
{
    And, Or,
    Equals, NotEquals, LessThan, GreaterThan, LessThanEquals, GreaterThanEquals,
    Like, Ilike, NotLike, NotIlike, In, NotIn,
    Between, NotBetween,
    Is, IsNot,
    Collate,
    Plus, Minus, Multiply, Divide, Modulo, Caret,
    Concat,
    JsonArrow, JsonTextArrow, JsonPath, JsonTextPath, JsonExists, JsonExistsAny, JsonExistsAll
}

public record UnaryExpression(
    SourcePosition Position,
    UnaryOperator Operator,
    Expression Operand
) : Expression(Position);

public enum UnaryOperator
{
    Not, Plus, Minus, Exists
}

public record InExpression(
    SourcePosition Position,
    Expression Left,
    bool Not,
    IReadOnlyList<Expression>? Values,
    SelectStatement? Subquery
) : Expression(Position);

public record BetweenExpression(
    SourcePosition Position,
    Expression Value,
    bool Not,
    Expression Low,
    Expression High
) : Expression(Position);

public record IsExpression(
    SourcePosition Position,
    Expression Left,
    bool Not,
    bool Null,
    bool Boolean,
    bool Unknown
) : Expression(Position);

public record ExistsExpression(
    SourcePosition Position,
    SelectStatement Subquery
) : Expression(Position);

public record QuantifiedComparisonExpression(
    SourcePosition Position,
    BinaryOperator Operator,
    QuantifierKind Quantifier,
    Expression Left,
    Expression Right
) : Expression(Position);

public enum QuantifierKind { Any, Some, All }

public record SubqueryExpression(
    SourcePosition Position,
    SelectStatement Query
) : Expression(Position);

public record ExtractExpression(
    SourcePosition Position,
    string Field,
    Expression Source
) : Expression(Position);

public record CastFunctionExpression(
    SourcePosition Position,
    Expression Expression,
    DataTypeInfo TargetType
) : Expression(Position);

public record ArrayExpression(
    SourcePosition Position,
    IReadOnlyList<Expression> Items
) : Expression(Position);

public record SequenceValueExpression(
    SourcePosition Position,
    TableName Sequence,
    bool NextVal
) : Expression(Position);

public record ParameterExpression(
    SourcePosition Position,
    string? Name = null
) : Expression(Position);

// ====== Procedure Body ======

public record ProcedureBody(
    SourcePosition Position,
    IReadOnlyList<VariableDeclaration>? Declarations,
    IReadOnlyList<ProcedureStatement> Statements,
    IReadOnlyList<ExceptionHandler>? ExceptionHandlers
) : AstNode(Position);

public record VariableDeclaration(
    SourcePosition Position,
    string Name,
    DataTypeInfo Type,
    bool Alias,
    bool Constant,
    string? AliasFor
) : AstNode(Position);

public abstract record ProcedureStatement(SourcePosition Position) : AstNode(Position);
public record AssignmentStatement(SourcePosition Position, string Variable, Expression Value) : ProcedureStatement(Position);
public record ProcedureReturnStatement(SourcePosition Position, Expression? Value) : ProcedureStatement(Position);
public record ProcedureIfStatement(SourcePosition Position, Expression Condition,
    IReadOnlyList<ProcedureStatement> ThenStatements,
    IReadOnlyList<ProcedureElsif>? ElsifClauses,
    IReadOnlyList<ProcedureStatement>? ElseStatements) : ProcedureStatement(Position);
public record ProcedureElsif(SourcePosition Position, Expression Condition,
    IReadOnlyList<ProcedureStatement> Statements) : AstNode(Position);
public record ProcedureLoopStatement(SourcePosition Position,
    IReadOnlyList<ProcedureStatement> Statements) : ProcedureStatement(Position);
public record ProcedureWhileStatement(SourcePosition Position, Expression Condition,
    IReadOnlyList<ProcedureStatement> Statements) : ProcedureStatement(Position);
public record ProcedureForStatement(SourcePosition Position, string Variable,
    Expression? From, Expression? To, Expression? By,
    SelectStatement? ForQuery,
    Expression? ExecuteSql,
    IReadOnlyList<ProcedureStatement> Statements) : ProcedureStatement(Position);
public record ProcedureExitStatement(SourcePosition Position, Expression? When) : ProcedureStatement(Position);
public record ProcedureRaiseStatement(SourcePosition Position, RaiseLevel Level, Expression Message)
    : ProcedureStatement(Position);
public enum RaiseLevel { Exception, Notice, Debug, Error }
public record ProcedureRollbackStatement(SourcePosition Position) : ProcedureStatement(Position);
public record ProcedureCommitStatement(SourcePosition Position) : ProcedureStatement(Position);
public record ProcedureCallStatement(SourcePosition Position, TableName Procedure,
    IReadOnlyList<Expression>? Arguments) : ProcedureStatement(Position);
public record ProcedureExecuteImmediateStatement(SourcePosition Position, Expression Sql,
    IReadOnlyList<string>? Using) : ProcedureStatement(Position);

public record ProcedureSqlStatement(SourcePosition Position, Statement Sql) : ProcedureStatement(Position);
public record ProcedureBlockStatement(SourcePosition Position, ProcedureBody Body) : ProcedureStatement(Position);

public record ExceptionHandler(
    SourcePosition Position,
    string? Condition,
    IReadOnlyList<ProcedureStatement> Statements
) : AstNode(Position);

// ====== Update Set Items ======

public record UpdateSetItem(
    SourcePosition Position,
    ColumnReference Column,
    Expression Value
) : AstNode(Position);

// ====== Oracle Program Units ======
// Port of the reference oracle/sql/parser.ts: anonymous PL/SQL blocks and
// CREATE FUNCTION/PROCEDURE/PACKAGE/TRIGGER units are kept as offset-stable
// token sequences so symbol analysis, formatting, and editing remain cheap
// without a deep PL/SQL grammar.

public enum OracleProgramUnitKind { Function, Procedure, Package, PackageBody, Trigger }

public record OracleAnonymousBlockStatement(
    SourcePosition Position,
    IReadOnlyList<Token<NzToken>> Tokens
) : Statement(Position)
{
    /// <summary>Structured PL/SQL analysis (declarations, scopes, embedded SQL); null when not analyzed.</summary>
    public OraclePlSqlAnalysis? Analysis { get; init; }
}

public record OracleProgramUnitStatement(
    SourcePosition Position,
    OracleProgramUnitKind Kind,
    TableName Name,
    IReadOnlyList<Token<NzToken>> Tokens
) : Statement(Position)
{
    /// <summary>Structured PL/SQL analysis (declarations, scopes, embedded SQL); null when not analyzed.</summary>
    public OraclePlSqlAnalysis? Analysis { get; init; }
}

/// <summary>Resolved shape of a declared PL/SQL type name.</summary>
public enum OracleTypeKind { Scalar, Record, Collection, CursorRecord, Unknown }

/// <summary>One field of a locally declared RECORD/OBJECT type.</summary>
public sealed record OracleFieldInfo(string Name, string TypeName);

/// <summary>One formal parameter parsed from a routine header.</summary>
public sealed record OracleParameterInfo(
    string Name,
    ProcedureParameterMode Mode,
    string TypeName,
    SourcePosition Position);

/// <summary>One declared variable (or FOR-loop variable) with its resolved type shape.</summary>
public sealed record OracleVariableInfo(
    string Name,
    string TypeName,
    OracleTypeKind TypeKind,
    SourcePosition Position,
    IReadOnlyList<OracleFieldInfo> RecordFields);

/// <summary>One explicitly declared cursor.</summary>
public sealed record OracleCursorInfo(string Name, SourcePosition Position);

/// <summary>One locally declared TYPE (RECORD/collection/scalar).</summary>
public sealed record OracleTypeDefinition(
    string Name,
    OracleTypeKind Kind,
    IReadOnlyList<OracleFieldInfo> Fields);

/// <summary>One SUBTYPE alias and the type name it derives from.</summary>
public sealed record OracleSubtypeDefinition(string Name, string BaseType);

/// <summary>An embedded DML/SELECT statement slice inside a PL/SQL body.</summary>
public sealed record OracleEmbeddedSql(
    IReadOnlyList<Token<NzToken>> Tokens,
    SourcePosition Position,
    bool IsStandaloneSelect);

/// <summary>Symbols and embedded SQL collected for one PL/SQL routine/block scope.</summary>
public sealed record OraclePlSqlScope(
    IReadOnlyList<OracleParameterInfo> Parameters,
    IReadOnlyList<OracleVariableInfo> Variables,
    IReadOnlyList<OracleCursorInfo> Cursors,
    IReadOnlyList<string> Exceptions,
    IReadOnlyList<OracleEmbeddedSql> EmbeddedSql,
    IReadOnlyList<Token<NzToken>> BodyTokens,
    bool IsFunction,
    bool HasReturnStatement,
    SourcePosition Position);

/// <summary>Structured analysis attached to Oracle block/unit statements.</summary>
public sealed record OraclePlSqlAnalysis(
    IReadOnlyList<OraclePlSqlScope> Scopes,
    IReadOnlyList<OracleTypeDefinition> TypeDefinitions,
    IReadOnlyList<OracleSubtypeDefinition> Subtypes);

public record ReturningItem(
    SourcePosition Position,
    Expression Expression,
    string? Alias = null
) : AstNode(Position);

public record ReturningClause(
    SourcePosition Position,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string>? IntoVariables = null,
    IReadOnlyList<ReturningItem>? Items = null
) : AstNode(Position)
{
    public IReadOnlyDictionary<string, string>? TransitionAliases { get; init; }
}

public record OracleReturningClause(
    SourcePosition Position,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> IntoVariables
) : ReturningClause(Position, Columns, IntoVariables);

public record PostgreSqlOnConflictClause(
    SourcePosition Position,
    IReadOnlyList<string>? ConflictColumns,
    bool DoNothing,
    IReadOnlyList<UpdateSetItem>? UpdateItems = null,
    Expression? Where = null,
    string? ConstraintName = null
) : AstNode(Position);

// ====== Db2 dialect statements ======
// Thin SQL PL / DGTT / ALIAS / NICKNAME units keep offset-stable token ranges
// (or simple names) until deeper SQL PL visitor work lands.

public record Db2DeclareGlobalTempTableStatement(
    SourcePosition Position,
    TableName Name
) : Statement(Position);

public record Db2CreateAliasStatement(
    SourcePosition Position,
    TableName Alias,
    TableName Target
) : Statement(Position);

public record Db2CreateNicknameStatement(
    SourcePosition Position,
    TableName Nickname,
    TableName Target
) : Statement(Position);

public record Db2ProcedureUnitStatement(
    SourcePosition Position,
    TableName Name,
    IReadOnlyList<Token<NzToken>> Tokens
) : Statement(Position);

// ====== Mssql dialect statements ======
// Thin T-SQL procedure units keep offset-stable token ranges until a deep
// T-SQL visitor lands (CLR / Service Broker / TRY-CATCH nesting stay opaque).

public record MssqlProcedureUnitStatement(
    SourcePosition Position,
    TableName Name,
    IReadOnlyList<Token<NzToken>> Tokens
) : Statement(Position);

// Mssql: thin BEGIN...END block. Kept as an opaque, offset-stable token range
// because the shared grammar does not model T-SQL statement lists.
public record MssqlBeginEndStatement(
    SourcePosition Position,
    IReadOnlyList<Token<NzToken>> Tokens
) : Statement(Position);

// ====== SQLite dialect statements ======
// Thin SQLite units keep offset-stable token ranges until deeper SQLite
// visitor work lands (virtual-table module arguments, trigger bodies).

public record SqliteCreateVirtualTableStatement(
    SourcePosition Position,
    TableName Table,
    IReadOnlyList<Token<NzToken>> Tokens,
    bool IfNotExists = false
) : Statement(Position);

public record SqliteCreateTriggerStatement(
    SourcePosition Position,
    TableName Trigger,
    IReadOnlyList<Token<NzToken>> Tokens,
    bool IfNotExists = false
) : Statement(Position);

// ====== Microsoft Access / Jet / ACE dialect ======

/// <summary>Access TOP clause. Count is an expression so parameters remain editable.</summary>
public record AccessTopClause(
    SourcePosition Position,
    Expression Count,
    bool Percent
) : AstNode(Position);

/// <summary>Access query options shared by SELECT and crosstab statements.</summary>
public record AccessQueryOptions(
    SourcePosition Position,
    AccessTopClause? Top = null,
    string? ExternalDatabase = null,
    bool WithOwnerAccessOption = false
) : AstNode(Position);

public record AccessParameterDeclaration(
    SourcePosition Position,
    string Name,
    DataTypeInfo Type
) : AstNode(Position);

public record AccessParametersClause(
    SourcePosition Position,
    IReadOnlyList<AccessParameterDeclaration> Declarations
) : AstNode(Position);

/// <summary>
/// PARAMETERS is a prefix to a query in Access. Keeping the wrapped statement
/// makes the clause available to formatter, symbols and validation consumers.
/// </summary>
public record AccessParameterizedStatement(
    SourcePosition Position,
    AccessParametersClause Parameters,
    Statement Body
) : Statement(Position);

/// <summary>Structured Access TRANSFORM/PIVOT (crosstab) query.</summary>
public record AccessCrosstabStatement(
    SourcePosition Position,
    IReadOnlyList<SelectItem> TransformItems,
    SelectStatement RowQuery,
    Expression PivotExpression,
    IReadOnlyList<Expression>? InValues,
    AccessQueryOptions? AccessOptions = null
) : Statement(Position)
{
    /// <summary>Rows of a VALUES query; null for an ordinary SELECT.</summary>
    public IReadOnlyList<IReadOnlyList<Expression>>? ValuesRows { get; init; }
}

public record AccessCreateIndexStatement(
    SourcePosition Position,
    string Name,
    TableName Table,
    bool Unique,
    IReadOnlyList<string> Columns,
    IReadOnlyList<Token<NzToken>>? OptionTokens = null,
    char? NameQuote = null,
    IReadOnlyList<AccessIndexColumn>? IndexColumns = null
) : Statement(Position);

public enum AccessIndexColumnDirection
{
    Unspecified,
    Ascending,
    Descending
}

public record AccessIndexColumn(
    string Name,
    char? Quote = null,
    AccessIndexColumnDirection Direction = AccessIndexColumnDirection.Unspecified
);

public record AccessDropIndexStatement(
    SourcePosition Position,
    string Name,
    TableName Table,
    char? NameQuote = null
) : Statement(Position);

/// <summary>PostgreSQL command envelope with an offset-stable token body.</summary>
public record PostgreSqlCommandStatement(SourcePosition Position, string Command,
    IReadOnlyList<Token<NzToken>> Tokens) : Statement(Position);

/// <summary>An indexed SQL array expression, preserving the index for semantic traversal.</summary>
public record ArraySubscriptExpression(SourcePosition Position, Expression Array, Expression Index) : Expression(Position);
