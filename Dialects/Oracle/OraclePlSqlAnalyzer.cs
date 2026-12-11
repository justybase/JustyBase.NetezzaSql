using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Lexer;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Parser;

/// <summary>Top-level shape handed to <see cref="OraclePlSqlAnalyzer"/>.</summary>
internal enum OraclePlSqlUnitForm { Anonymous, Procedure, Function, Package, PackageBody, Trigger }

/// <summary>
/// Structured PL/SQL analysis over an Oracle block/unit token range: parses
/// the declaration section (variables, RECORD/collection types, subtypes,
/// cursors, exceptions, nested subprograms) and the statement forms of the
/// body, records embedded SQL slices, and — in strict mode (CREATE units) —
/// reports malformed constructs as PAR001 errors instead of accepting the
/// previous token-soup decomposition. Anonymous blocks are analyzed with the
/// same model but without strict errors, mirroring the reference parser,
/// where standalone blocks stay token sequences until executed.
/// </summary>
internal sealed class OraclePlSqlAnalyzer
{
    private readonly Token<NzToken>[] _tokens;
    private readonly bool _strict;
    private int _pos;
    private readonly List<(string Message, int TokenIndex)> _errors = [];
    private readonly List<ScopeBuilder> _scopes = [];
    private readonly Dictionary<string, OracleTypeDefinition> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OracleTypeDefinition> _typeList = [];
    private readonly Dictionary<string, string> _subtypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OracleSubtypeDefinition> _subtypeList = [];
    private bool _skipNextCaseIncrement;

    private sealed class RawVariable(string name, string typeName, SourcePosition position, OracleTypeKind? kindOverride)
    {
        public string Name { get; } = name;
        public string TypeName { get; } = typeName;
        public SourcePosition Position { get; } = position;
        public OracleTypeKind? KindOverride { get; } = kindOverride;
    }

    private sealed class ScopeBuilder(SourcePosition position, bool isFunction)
    {
        public SourcePosition Position { get; } = position;
        public bool IsFunction { get; } = isFunction;
        public bool HasReturn { get; set; }
        public List<OracleParameterInfo> Parameters { get; } = [];
        public List<RawVariable> Variables { get; } = [];
        public List<OracleCursorInfo> Cursors { get; } = [];
        public List<string> Exceptions { get; } = [];
        public List<OracleEmbeddedSql> Embedded { get; } = [];
        public int BodyStart = -1;
        public int BodyEnd;
    }

    private OraclePlSqlAnalyzer(Token<NzToken>[] tokens, bool strict)
    {
        _tokens = tokens;
        _strict = strict;
    }

    public static (OraclePlSqlAnalysis Analysis, IReadOnlyList<(string Message, int TokenIndex)> Errors) Analyze(
        IReadOnlyList<Token<NzToken>> tokens, OraclePlSqlUnitForm form, bool strict)
    {
        var analyzer = new OraclePlSqlAnalyzer(tokens.ToArray(), strict);
        analyzer.Run(form);
        return (analyzer.BuildAnalysis(), analyzer._errors);
    }

    // ====== Entry points per unit form ======

    private void Run(OraclePlSqlUnitForm form)
    {
        switch (form)
        {
            case OraclePlSqlUnitForm.Anonymous:
                SkipLabels();
                var scope = NewScope(isFunction: false);
                if (IsKw("declare"))
                {
                    _pos++;
                    ParseDeclarations(scope);
                }

                ParseBeginBlock(scope);
                break;
            // CREATE [OR REPLACE] PROCEDURE/FUNCTION name ... — the header
            // (kind keyword and qualified name) is consumed here.
            case OraclePlSqlUnitForm.Procedure:
            case OraclePlSqlUnitForm.Function:
                SkipCreateHeader();
                ConsumeName();
                ParseRoutineCore(NewScope(form == OraclePlSqlUnitForm.Function), form == OraclePlSqlUnitForm.Function);
                break;
            case OraclePlSqlUnitForm.Package:
                SkipCreateHeader();
                SkipUntilWord("as", "is");
                if (!Consume("as"))
                {
                    Consume("is");
                }
                var specScope = NewScope(isFunction: false);
                ParseDeclarations(specScope);
                specScope.BodyStart = _pos;
                specScope.BodyEnd = _pos;
                ConsumeBlockEnd();
                break;
            case OraclePlSqlUnitForm.PackageBody:
                SkipCreateHeader();
                SkipUntilWord("as", "is");
                if (!Consume("as"))
                {
                    Consume("is");
                }
                var packageScope = NewScope(isFunction: false);
                packageScope.BodyStart = _pos;
                while (!AtEnd && !IsKw("end"))
                {
                    int before = _pos;
                    if (IsKw("type"))
                    {
                        ParseTypeDefinition();
                    }
                    else if (IsKw("procedure") || IsKw("function"))
                    {
                        bool isFunction = IsKw("function");
                        _pos++;
                        ParseRoutineCore(NewScope(isFunction), isFunction);
                    }
                    else if (IsIdentifierAt(_pos))
                    {
                        ParseDeclarationInto(packageScope);
                    }
                    else
                    {
                        SkipToSemicolon();
                    }

                    if (_pos == before)
                    {
                        _pos++;
                    }
                }

                packageScope.BodyEnd = _pos;
                ConsumeBlockEnd();
                break;
            case OraclePlSqlUnitForm.Trigger:
                SkipCreateHeader();
                SkipUntilWord("begin");
                var triggerScope = NewScope(isFunction: false);
                ParseBeginBlock(triggerScope);
                break;
        }
    }

    private ScopeBuilder NewScope(bool isFunction)
    {
        var scope = new ScopeBuilder(PosAt(_pos), isFunction);
        _scopes.Add(scope);
        return scope;
    }

    // Consumes [<<label>>] [DECLARE] BEGIN ... END [name] ; — BEGIN may be
    // preceded by a declaration section already parsed by the caller when
    // the caller consumed DECLARE itself (anonymous form).
    private void ParseBeginBlock(ScopeBuilder scope, bool beginAlreadyConsumed = false)
    {
        if (!beginAlreadyConsumed)
        {
            SkipLabels();
            if (IsKw("declare"))
            {
                _pos++;
                ParseDeclarations(scope);
            }

            if (!Consume("begin"))
            {
                Error("Expected BEGIN in PL/SQL block", _pos);
                scope.BodyStart = _pos;
                scope.BodyEnd = _pos;
                return;
            }
        }

        scope.BodyStart = _pos;
        ParseBlockRest(scope);
    }

    private void ParseBlockRest(ScopeBuilder scope)
    {
        ParseStatements(scope, ["end", "exception"]);

        if (IsKw("exception"))
        {
            _pos++;
            while (IsKw("when") && !AtEnd)
            {
                _pos++;
                SkipUntilWord("then");
                Consume("then");
                ParseStatements(scope, ["when", "end"]);
            }
        }

        scope.BodyEnd = _pos;
        if (!ConsumeBlockEnd())
        {
            Error("Unterminated PL/SQL block", Math.Max(0, scope.BodyStart));
        }
    }

    // Consumes END [name-or-label] [;]. Returns false when no END is present.
    private bool ConsumeBlockEnd()
    {
        if (!IsKw("end"))
        {
            return false;
        }

        _pos++;
        _skipNextCaseIncrement = false;
        // END IF; / END LOOP <label>; / END CASE; / END <name>;
        if (IsKw("if") || IsKw("loop") || IsKw("case") || IsKw("while") || IsKw("for"))
        {
            _pos++;
        }

        if (IsIdentifierAt(_pos) && KindAt(_pos + 1) == NzToken.Semicolon)
        {
            _pos++;
        }

        if (KindAt(_pos) == NzToken.Semicolon)
        {
            _pos++;
        }
        else if (_strict && !AtEnd)
        {
            // At slice end the parser already consumed the statement terminator
            // outside the token range, so END at EOF is complete.
            Error("Expected ';' after END", _pos);
        }

        return true;
    }

    // ====== Routines ======

    // Parses parameters, header tail, declaration section and body for one
    // routine whose kind keyword was already consumed. Returns false for a
    // spec-only member (terminated by ';' before IS/AS).
    private bool ParseRoutineCore(ScopeBuilder scope, bool isFunction)
    {
        ConsumeName();
        scope.Parameters.AddRange(ParseParameterListIfParen());

        while (!AtEnd && !IsKw("is") && !IsKw("as") && !IsKw("begin") && KindAt(_pos) != NzToken.Semicolon)
        {
            if (CurText() == "(")
            {
                SkipBalancedParens();
            }
            else
            {
                _pos++;
            }
        }

        if (KindAt(_pos) == NzToken.Semicolon)
        {
            _pos++;
            return false;
        }

        if (IsKw("is") || IsKw("as"))
        {
            _pos++;
        }

        ParseDeclarations(scope);
        if (!Consume("begin"))
        {
            Error("Expected BEGIN in routine body", _pos);
            SkipUntilWord("begin");
            if (!Consume("begin"))
            {
                scope.BodyStart = _pos;
                scope.BodyEnd = _pos;
                return true;
            }
        }

        scope.BodyStart = _pos;
        ParseBlockRest(scope);
        return true;
    }

    private List<OracleParameterInfo> ParseParameterListIfParen()
    {
        var result = new List<OracleParameterInfo>();
        if (CurText() != "(")
        {
            return result;
        }

        _pos++; // '('
        var groupStart = _pos;
        var depth = 0;
        while (!AtEnd)
        {
            string text = CurText();
            if (depth == 0 && text == ")")
            {
                AddParameter(result, groupStart, _pos);
                _pos++;
                return result;
            }

            if (depth == 0 && KindAt(_pos) == NzToken.Comma)
            {
                AddParameter(result, groupStart, _pos);
                _pos++;
                groupStart = _pos;
                continue;
            }

            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                depth--;
            }

            _pos++;
        }

        Error("Unterminated parameter list", groupStart);
        return result;
    }

    private void AddParameter(List<OracleParameterInfo> result, int start, int endExclusive)
    {
        if (start >= endExclusive)
        {
            return;
        }

        int nameIndex = start;
        while (nameIndex < endExclusive && !IsIdentifierAt(nameIndex))
        {
            nameIndex++;
        }

        if (nameIndex >= endExclusive)
        {
            return;
        }

        string name = NameAt(nameIndex);
        var mode = ProcedureParameterMode.In;
        int typeStart = nameIndex + 1;
        if (typeStart < endExclusive && IsWordAt(typeStart, "out"))
        {
            mode = ProcedureParameterMode.Out;
            typeStart++;
        }
        else if (typeStart < endExclusive && IsWordAt(typeStart, "inout"))
        {
            mode = ProcedureParameterMode.InOut;
            typeStart++;
        }
        else if (typeStart + 1 < endExclusive && IsWordAt(typeStart, "in") && IsWordAt(typeStart + 1, "out"))
        {
            mode = ProcedureParameterMode.InOut;
            typeStart += 2;
        }
        else if (typeStart < endExclusive && IsWordAt(typeStart, "in"))
        {
            typeStart++;
        }

        int typeEnd = typeStart;
        while (typeEnd < endExclusive
            && TextAt(typeEnd) != ":="
            && !IsWordAt(typeEnd, "default"))
        {
            typeEnd++;
        }

        string typeName = JoinTypeTexts(typeStart, typeEnd);
        result.Add(new OracleParameterInfo(name, mode, typeName, PosAt(nameIndex)));
    }

    // ====== Declarations ======

    private void ParseDeclarations(ScopeBuilder scope)
    {
        while (!AtEnd && !IsKw("begin") && !IsKw("end"))
        {
            int before = _pos;
            ParseDeclarationInto(scope);
            if (_pos == before)
            {
                _pos++;
            }
        }
    }

    private void ParseDeclarationInto(ScopeBuilder scope)
    {
        if (IsKw("type"))
        {
            ParseTypeDefinition();
        }
        else if (IsKw("subtype"))
        {
            ParseSubtypeDefinition();
        }
        else if (IsKw("cursor"))
        {
            ParseCursorDeclaration(scope);
        }
        else if (IsKw("pragma") || KindAt(_pos) == NzToken.OraclePragma)
        {
            SkipToSemicolon();
        }
        else if (IsKw("procedure") || IsKw("function"))
        {
            bool isFunction = IsKw("function");
            _pos++;
            var child = NewScope(isFunction);
            if (!ParseRoutineCore(child, isFunction))
            {
                _scopes.Remove(child);
            }
        }
        else if (IsIdentifierAt(_pos))
        {
            ParseVariableDeclaration(scope);
        }
        else
        {
            Error($"Unexpected token '{CurText()}' in declaration section", _pos);
            SkipToSemicolon();
        }
    }

    private void ParseVariableDeclaration(ScopeBuilder scope)
    {
        int nameIndex = _pos;
        string name = NameAt(_pos);
        _pos++;

        if (IsKw("exception") && KindAt(_pos + 1) == NzToken.Semicolon)
        {
            scope.Exceptions.Add(name);
            _pos += 2;
            return;
        }

        Consume("constant");
        string typeName = ParseTypeName(["default", "not"]);
        if (IsKw("not") && IsWordAt(_pos + 1, "null"))
        {
            _pos += 2;
        }

        if (CurText() == ":=" || IsKw("default"))
        {
            _pos++;
            SkipToSemicolon();
        }
        else
        {
            ExpectSemicolon();
        }

        scope.Variables.Add(new RawVariable(name, typeName, PosAt(nameIndex), kindOverride: null));
    }

    private void ParseTypeDefinition()
    {
        _pos++; // TYPE
        if (!IsIdentifierAt(_pos))
        {
            Error("Expected type name after TYPE", _pos);
            SkipToSemicolon();
            return;
        }

        string name = NameAt(_pos);
        int nameIndex = _pos;
        _pos++;
        if (!Consume("is"))
        {
            Error("Expected IS in type declaration", _pos);
            SkipToSemicolon();
            return;
        }

        if (IsKw("record") || IsKw("object"))
        {
            _pos++;
            IReadOnlyList<OracleFieldInfo> fields = ParseRecordFields();
            ExpectSemicolon();
            RegisterType(new OracleTypeDefinition(name, OracleTypeKind.Record, fields));
            return;
        }

        if (IsKw("table"))
        {
            _pos++;
            Consume("of");
            _ = ParseTypeName(["index"]);
            if (IsKw("index"))
            {
                _pos++;
                Consume("by");
                _ = ParseTypeName([]);
            }

            ExpectSemicolon();
            RegisterType(new OracleTypeDefinition(name, OracleTypeKind.Collection, []));
            return;
        }

        if (IsWordAt(_pos, "varray") || KindAt(_pos) == NzToken.Varray)
        {
            _pos++;
            if (CurText() == "(")
            {
                SkipBalancedParens();
            }

            Consume("of");
            _ = ParseTypeName([]);
            ExpectSemicolon();
            RegisterType(new OracleTypeDefinition(name, OracleTypeKind.Collection, []));
            return;
        }

        if (IsKw("ref") && IsWordAt(_pos + 1, "cursor"))
        {
            _pos += 2;
            if (IsKw("return"))
            {
                _pos++;
                _ = ParseTypeName([]);
            }

            ExpectSemicolon();
            RegisterType(new OracleTypeDefinition(name, OracleTypeKind.Scalar, []));
            return;
        }

        // Any other TYPE name IS <type>; shape: register as scalar.
        _ = ParseTypeName([]);
        ExpectSemicolon();
        RegisterType(new OracleTypeDefinition(name, OracleTypeKind.Scalar, []));
        _ = nameIndex;
    }

    private IReadOnlyList<OracleFieldInfo> ParseRecordFields()
    {
        var fields = new List<OracleFieldInfo>();
        if (CurText() != "(")
        {
            Error("Expected '(' in RECORD type declaration", _pos);
            SkipToSemicolon();
            return fields;
        }

        _pos++; // '('
        var partStart = _pos;
        var depth = 0;
        while (!AtEnd)
        {
            string text = CurText();
            if (depth == 0 && text == ")")
            {
                AddRecordField(fields, partStart, _pos);
                _pos++;
                return fields;
            }

            if (depth == 0 && KindAt(_pos) == NzToken.Comma)
            {
                AddRecordField(fields, partStart, _pos);
                _pos++;
                partStart = _pos;
                continue;
            }

            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                depth--;
            }

            _pos++;
        }

        Error("Unterminated RECORD type declaration", partStart);
        return fields;
    }

    private void AddRecordField(List<OracleFieldInfo> fields, int start, int endExclusive)
    {
        int nameIndex = start;
        while (nameIndex < endExclusive && !IsIdentifierAt(nameIndex))
        {
            nameIndex++;
        }

        if (nameIndex >= endExclusive)
        {
            return;
        }

        int typeEnd = nameIndex + 1;
        while (typeEnd < endExclusive
            && TextAt(typeEnd) != ":="
            && !IsWordAt(typeEnd, "default")
            && !IsWordAt(typeEnd, "not"))
        {
            typeEnd++;
        }

        fields.Add(new OracleFieldInfo(NameAt(nameIndex), JoinTypeTexts(nameIndex + 1, typeEnd)));
    }

    private void ParseSubtypeDefinition()
    {
        _pos++; // SUBTYPE
        if (!IsIdentifierAt(_pos))
        {
            Error("Expected subtype name after SUBTYPE", _pos);
            SkipToSemicolon();
            return;
        }

        string name = NameAt(_pos);
        _pos++;
        Consume("is");
        string baseType = ParseTypeName(["range", "check"]);
        if (IsKw("range"))
        {
            _pos++;
            SkipToSemicolon();
        }
        else if (IsKw("check"))
        {
            _pos++;
            if (CurText() == "(")
            {
                SkipBalancedParens();
            }

            ExpectSemicolon();
        }
        else
        {
            ExpectSemicolon();
        }

        _subtypes[name] = baseType;
        _subtypeList.Add(new OracleSubtypeDefinition(name, baseType));
    }

    private void ParseCursorDeclaration(ScopeBuilder scope)
    {
        int nameIndex = _pos;
        _pos++; // CURSOR
        string name = IsIdentifierAt(_pos) ? NameAt(_pos) : string.Empty;
        if (IsIdentifierAt(_pos))
        {
            _pos++;
        }

        if (CurText() == "(")
        {
            SkipBalancedParens();
        }

        if (IsKw("is"))
        {
            _pos++;
            int queryStart = _pos;
            int semi = ScanToSemicolonIndex();
            if (semi > queryStart)
            {
                scope.Embedded.Add(new OracleEmbeddedSql(
                    _tokens[queryStart..semi], PosAt(queryStart), IsStandaloneSelect: false));
            }

            _pos = semi < _tokens.Length ? semi + 1 : semi;
        }
        else
        {
            // Spec form CURSOR c RETURN type; (and lenient fallbacks).
            SkipToSemicolon();
        }

        if (name.Length > 0)
        {
            scope.Cursors.Add(new OracleCursorInfo(name, PosAt(nameIndex)));
        }
    }

    private void RegisterType(OracleTypeDefinition definition)
    {
        _types[definition.Name] = definition;
        _typeList.Add(definition);
    }

    // ====== Statements ======

    private void ParseStatements(ScopeBuilder scope, string[] stopWords)
    {
        while (!AtEnd)
        {
            if (stopWords.Any(w => IsKw(w)))
            {
                return;
            }

            int before = _pos;
            ParseSingleStatement(scope);
            if (_pos == before)
            {
                _pos++;
            }
        }
    }

    private void ParseSingleStatement(ScopeBuilder scope)
    {
        SkipLabels();
        if (AtEnd)
        {
            return;
        }

        if (IsKw("begin") || IsKw("declare"))
        {
            ParseNestedBlock(scope);
            return;
        }

        if (IsKw("if"))
        {
            ParseIf(scope);
            return;
        }

        if (IsKw("loop"))
        {
            _pos++;
            ParseStatements(scope, ["end"]);
            ConsumeBlockEnd();
            return;
        }

        if (IsKw("while"))
        {
            _pos++;
            SkipUntilWord("loop");
            Consume("loop");
            ParseStatements(scope, ["end"]);
            ConsumeBlockEnd();
            return;
        }

        if (IsKw("for"))
        {
            ParseFor(scope);
            return;
        }

        if (IsKw("forall"))
        {
            ParseForall(scope);
            return;
        }

        if (IsKw("case"))
        {
            ParseCaseStatement(scope);
            return;
        }

        if (IsKw("exit") || IsKw("continue"))
        {
            ParseExitContinue();
            return;
        }

        if (IsKw("goto"))
        {
            int at = _pos;
            _pos++;
            if (!IsIdentifierAt(_pos))
            {
                Error("GOTO requires a label", at);
            }
            else
            {
                _pos++;
            }

            SkipToSemicolon();
            return;
        }

        if (IsKw("return"))
        {
            scope.HasReturn = true;
            SkipToSemicolon();
            return;
        }

        if (IsKw("open") || IsKw("fetch") || IsKw("close"))
        {
            ParseCursorStatement(scope);
            return;
        }

        if (IsKw("select") || IsKw("insert") || IsKw("update") || IsKw("delete") || IsKw("merge") || IsKw("with"))
        {
            ParseEmbeddedStatement(scope, standaloneEligible: true);
            return;
        }

        if (IsKw("null") || IsKw("commit") || IsKw("rollback") || IsKw("savepoint") || IsKw("lock") || IsKw("raise"))
        {
            SkipToSemicolon();
            return;
        }

        if (IsIdentifierAt(_pos) || KindAt(_pos) == NzToken.OracleQualifiedFunction)
        {
            ParseIdentifierStatement(scope);
            return;
        }

        Error($"Unexpected token '{CurText()}' in PL/SQL statement", _pos);
        SkipToSemicolon();
    }

    private void ParseNestedBlock(ScopeBuilder parentScope)
    {
        ScopeBuilder scope = parentScope;
        if (IsKw("declare"))
        {
            _pos++;
            scope = NewScope(parentScope.IsFunction);
            ParseDeclarations(scope);
        }

        if (!Consume("begin"))
        {
            Error("Expected BEGIN in nested block", _pos);
            SkipToSemicolon();
            return;
        }

        scope.BodyStart = _pos;
        ParseBlockRest(scope);
        if (!ReferenceEquals(scope, parentScope) && scope.HasReturn)
        {
            // A RETURN in a nested block returns from the enclosing routine.
            parentScope.HasReturn = true;
        }
    }

    private void ParseIf(ScopeBuilder scope)
    {
        _pos++; // IF
        int conditionStart = _pos;
        bool foundThen = SkipUntilWord("then");
        if (!foundThen || _pos == conditionStart)
        {
            Error("IF requires a condition followed by THEN", conditionStart);
        }

        Consume("then");
        ParseStatements(scope, ["elsif", "else", "end"]);

        while (IsKw("elsif"))
        {
            _pos++;
            int elsifConditionStart = _pos;
            if (!SkipUntilWord("then") || _pos == elsifConditionStart)
            {
                Error("ELSIF requires a condition followed by THEN", elsifConditionStart);
            }

            Consume("then");
            ParseStatements(scope, ["elsif", "else", "end"]);
        }

        if (IsKw("else"))
        {
            _pos++;
            ParseStatements(scope, ["end"]);
        }

        ConsumeBlockEnd();
    }

    private void ParseFor(ScopeBuilder scope)
    {
        _pos++; // FOR
        var child = NewScope(scope.IsFunction);

        string loopVar = string.Empty;
        int loopVarIndex = _pos;
        OracleTypeKind loopVarKind = OracleTypeKind.Scalar;
        if (IsIdentifierAt(_pos))
        {
            loopVar = NameAt(_pos);
            _pos++;
        }

        Consume("in");
        if (IsKw("select") || IsKw("with"))
        {
            loopVarKind = OracleTypeKind.CursorRecord;
            int queryStart = _pos;
            SkipUntilWord("loop");
            if (queryStart < _pos)
            {
                child.Embedded.Add(new OracleEmbeddedSql(
                    _tokens[queryStart.._pos], PosAt(queryStart), IsStandaloneSelect: false));
            }
        }
        else if (IsIdentifierAt(_pos) && IsWordAt(_pos + 1, "loop"))
        {
            // FOR r IN cursor LOOP — r is a cursor record.
            loopVarKind = OracleTypeKind.CursorRecord;
            _pos++;
        }
        else
        {
            SkipUntilWord("loop");
        }

        if (loopVar.Length > 0)
        {
            child.Variables.Add(new RawVariable(loopVar, string.Empty, PosAt(loopVarIndex), loopVarKind));
        }

        Consume("loop");
        child.BodyStart = _pos;
        ParseStatements(child, ["end"]);
        child.BodyEnd = _pos;
        ConsumeBlockEnd();
        if (child.HasReturn)
        {
            scope.HasReturn = true;
        }
    }

    private void ParseForall(ScopeBuilder scope)
    {
        _pos++; // FORALL
        var child = NewScope(scope.IsFunction);
        if (IsIdentifierAt(_pos))
        {
            child.Variables.Add(new RawVariable(NameAt(_pos), "NUMBER", PosAt(_pos), OracleTypeKind.Scalar));
            _pos++;
        }

        Consume("in");
        // Bounds (and optional SAVE EXCEPTIONS) until the DML statement starts.
        while (!AtEnd
            && !IsKw("insert") && !IsKw("update") && !IsKw("delete") && !IsKw("merge")
            && KindAt(_pos) != NzToken.Semicolon)
        {
            if (CurText() == "(")
            {
                SkipBalancedParens();
            }
            else
            {
                _pos++;
            }
        }

        child.BodyStart = _pos;
        if (IsKw("insert") || IsKw("update") || IsKw("delete") || IsKw("merge"))
        {
            ParseEmbeddedStatement(child, standaloneEligible: false);
        }
        else
        {
            SkipToSemicolon();
        }

        child.BodyEnd = _pos;
    }

    private void ParseCaseStatement(ScopeBuilder scope)
    {
        _pos++; // CASE
        SkipUntilWord("when");

        while (IsKw("when"))
        {
            _pos++;
            SkipUntilWord("then");
            Consume("then");
            ParseStatements(scope, ["when", "else", "end"]);
        }

        if (IsKw("else"))
        {
            _pos++;
            ParseStatements(scope, ["end"]);
        }

        if (IsKw("end"))
        {
            _pos++;
            _skipNextCaseIncrement = false;
            Consume("case");
            ExpectSemicolon();
        }
        else
        {
            Error("Unterminated CASE statement", _pos);
        }
    }

    private void ParseExitContinue()
    {
        int at = _pos;
        string keyword = CurText();
        _pos++;
        if (IsIdentifierAt(_pos)
            && (IsWordAt(_pos + 1, "when") || KindAt(_pos + 1) == NzToken.Semicolon))
        {
            _pos++; // optional loop label
        }

        if (IsKw("when"))
        {
            _pos++;
            int conditionStart = _pos;
            SkipToSemicolon(consumeSemicolon: false);
            if (_pos == conditionStart)
            {
                Error($"{keyword} WHEN requires a condition", at);
            }
        }

        ExpectSemicolon();
    }

    private void ParseCursorStatement(ScopeBuilder scope)
    {
        int start = _pos;
        int semi = ScanToSemicolonIndex();
        // OPEN cursor FOR <query> — the query is validated as embedded SQL.
        for (int i = start; i < semi; i++)
        {
            if (IsWordAt(i, "select") || IsWordAt(i, "with"))
            {
                scope.Embedded.Add(new OracleEmbeddedSql(
                    _tokens[i..semi], PosAt(i), IsStandaloneSelect: false));
                break;
            }
        }

        _pos = semi < _tokens.Length ? semi + 1 : semi;
    }

    private void ParseEmbeddedStatement(ScopeBuilder scope, bool standaloneEligible)
    {
        int start = _pos;
        string firstWord = CurText();
        int semi = ScanToSemicolonIndex();

        if (firstWord.Equals("select", StringComparison.OrdinalIgnoreCase) && standaloneEligible)
        {
            if (semi <= start + 1 || IsWordAt(start + 1, "from") || IsWordAt(start + 1, "where"))
            {
                Error("Broken SELECT statement (missing select list)", start);
            }
        }

        bool hasInto = false;
        var depth = 0;
        for (int i = start; i < semi; i++)
        {
            string text = TextAt(i);
            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                depth--;
            }
            else if (depth == 0 && IsWordAt(i, "into"))
            {
                hasInto = true;
                break;
            }
        }

        scope.Embedded.Add(new OracleEmbeddedSql(
            _tokens[start..semi],
            PosAt(start),
            IsStandaloneSelect: standaloneEligible
                && firstWord.Equals("select", StringComparison.OrdinalIgnoreCase)
                && !hasInto));
        _pos = semi < _tokens.Length ? semi + 1 : semi;
    }

    private void ParseIdentifierStatement(ScopeBuilder scope)
    {
        int start = _pos;
        string firstName = NameAt(_pos);
        ConsumeQualifiedName();

        string next = CurText();
        if (next == "(")
        {
            if (!SkipBalancedParens())
            {
                Error("Unterminated procedure call", start);
                return;
            }

            if (CurText() == ":=")
            {
                _pos++;
                SkipToSemicolon();
            }
            else if (KindAt(_pos) == NzToken.Semicolon)
            {
                _pos++;
            }
            else
            {
                Error($"Unexpected token after call to '{firstName}'", _pos);
                SkipToSemicolon();
            }

            return;
        }

        if (KindAt(_pos) == NzToken.Assign || next == ":=")
        {
            _pos++;
            SkipToSemicolon();
            return;
        }

        if (KindAt(_pos) == NzToken.Semicolon)
        {
            _pos++;
            return;
        }

        if (next == "%")
        {
            SkipToSemicolon();
            return;
        }

        Error($"Unexpected statement starting with '{firstName}'", start);
        SkipToSemicolon();
    }

    // ====== Token cursor helpers ======

    private bool AtEnd => _pos >= _tokens.Length;

    private string CurText() => TextAt(_pos);

    private string TextAt(int index)
        => index >= 0 && index < _tokens.Length ? _tokens[index].ToStringValue() : string.Empty;

    private NzToken? KindAt(int index)
        => index >= 0 && index < _tokens.Length ? _tokens[index].Kind : null;

    private bool IsWordAt(int index, string word)
        => index >= 0 && index < _tokens.Length
            && TextAt(index).Equals(word, StringComparison.OrdinalIgnoreCase);

    private bool IsKw(string word) => IsWordAt(_pos, word);

    private bool Consume(string word)
    {
        if (!IsKw(word))
        {
            return false;
        }

        _pos++;
        return true;
    }

    private bool IsIdentifierAt(int index)
    {
        if (index < 0 || index >= _tokens.Length)
        {
            return false;
        }

        return _tokens[index].Kind is NzToken.Identifier or NzToken.QuotedIdentifier or NzToken.OracleQualifiedFunction
            or NzToken.Value or NzToken.Public or NzToken.Owner or NzToken.Hash or NzToken.Start
            or NzToken.Replace or NzToken.Out or NzToken.Inout or NzToken.Perform or NzToken.Reverse
            or NzToken.Warning or NzToken.Within or NzToken.Outer;
    }

    private string NameAt(int index)
    {
        string text = TextAt(index);
        return text.Length >= 2 && text[0] == '"' && text[^1] == '"'
            ? text[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal)
            : text;
    }

    private SourcePosition PosAt(int index)
    {
        if (_tokens.Length == 0)
        {
            return new SourcePosition(1, 1, 0);
        }

        int clamped = Math.Clamp(index, 0, _tokens.Length - 1);
        return SourcePosition.FromToken(_tokens[clamped]);
    }

    private void Error(string message, int tokenIndex)
    {
        if (_strict)
        {
            _errors.Add((message, Math.Clamp(tokenIndex, 0, Math.Max(0, _tokens.Length - 1))));
        }
    }

    private void SkipLabels()
    {
        while (!AtEnd)
        {
            if (CurText() == "<<")
            {
                _pos++;
            }
            else if (CurText() == "<" && TextAt(_pos + 1) == "<")
            {
                _pos += 2;
            }
            else
            {
                return;
            }

            while (!AtEnd && CurText() != ">>" && CurText() != ">")
            {
                _pos++;
            }

            if (CurText() == ">>")
            {
                _pos++;
            }
            else if (CurText() == ">")
            {
                _pos++;
                if (CurText() == ">")
                {
                    _pos++;
                }
            }
        }
    }

    private void SkipCreateHeader()
    {
        Consume("create");
        if (IsKw("or"))
        {
            _pos++;
            Consume("replace");
        }

        if (IsKw("editionable") || IsKw("noneditionable"))
        {
            _pos++;
        }

        // The kind keyword itself (PACKAGE BODY is two words).
        if (!AtEnd)
        {
            _pos++;
        }

        if (IsWordAt(_pos, "body"))
        {
            _pos++;
        }
    }

    private string ConsumeName()
    {
        int start = _pos;
        if (!IsIdentifierAt(_pos))
        {
            return string.Empty;
        }

        string name = NameAt(_pos);
        _pos++;
        while (KindAt(_pos) == NzToken.Dot && IsIdentifierAt(_pos + 1))
        {
            name = NameAt(_pos + 1);
            _pos += 2;
        }

        _ = start;
        return name;
    }

    private void ConsumeQualifiedName()
    {
        if (KindAt(_pos) == NzToken.OracleQualifiedFunction)
        {
            _pos++;
            return;
        }

        if (IsIdentifierAt(_pos))
        {
            _pos++;
        }

        while (KindAt(_pos) == NzToken.Dot && IsIdentifierAt(_pos + 1))
        {
            _pos += 2;
        }
    }

    private bool SkipBalancedParens()
    {
        if (CurText() != "(")
        {
            return false;
        }

        var depth = 0;
        while (!AtEnd)
        {
            string text = CurText();
            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                depth--;
                _pos++;
                if (depth == 0)
                {
                    return true;
                }

                continue;
            }

            _pos++;
        }

        return false;
    }

    private int ScanToSemicolonIndex()
    {
        var depth = 0;
        for (int i = _pos; i < _tokens.Length; i++)
        {
            string text = TextAt(i);
            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                depth--;
            }
            else if (depth == 0 && KindAt(i) == NzToken.Semicolon)
            {
                return i;
            }
        }

        return _tokens.Length;
    }

    private void SkipToSemicolon(bool consumeSemicolon = true)
    {
        int semi = ScanToSemicolonIndex();
        _pos = consumeSemicolon && semi < _tokens.Length ? semi + 1 : semi;
    }

    private void ExpectSemicolon()
    {
        if (KindAt(_pos) == NzToken.Semicolon)
        {
            _pos++;
        }
        else if (!AtEnd)
        {
            Error("Expected ';'", _pos);
        }
    }

    // Advances until the current token is one of <paramref name="words"/> at
    // paren depth 0 (tracking nested CASE expressions so their WHEN/THEN do
    // not stop the search). Returns false at EOF.
    private bool SkipUntilWord(params string[] words)
    {
        var parenDepth = 0;
        var caseDepth = 0;
        while (!AtEnd)
        {
            string text = CurText();
            if (parenDepth == 0 && caseDepth == 0 && words.Any(w => IsKw(w)))
            {
                return true;
            }

            if (text == "(")
            {
                parenDepth++;
            }
            else if (text == ")")
            {
                parenDepth = Math.Max(0, parenDepth - 1);
            }
            else if (IsKw("case"))
            {
                if (_skipNextCaseIncrement)
                {
                    _skipNextCaseIncrement = false;
                }
                else
                {
                    caseDepth++;
                }
            }
            else if (IsKw("end"))
            {
                if (IsWordAt(_pos + 1, "case"))
                {
                    _skipNextCaseIncrement = true;
                }

                if (caseDepth > 0)
                {
                    caseDepth--;
                }
            }

            _pos++;
        }

        return false;
    }

    private string ParseTypeName(string[] stopWords)
    {
        var parts = new List<string>();
        var depth = 0;
        while (!AtEnd)
        {
            string text = CurText();
            if (depth == 0)
            {
                if (KindAt(_pos) == NzToken.Semicolon || KindAt(_pos) == NzToken.Comma
                    || text == ":=" || stopWords.Any(w => IsKw(w)))
                {
                    break;
                }
            }

            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }

            parts.Add(text);
            _pos++;
        }

        return JoinTypeTexts(parts);
    }

    private string JoinTypeTexts(int start, int endExclusive)
    {
        var parts = new List<string>();
        for (int i = start; i < endExclusive && i < _tokens.Length; i++)
        {
            parts.Add(TextAt(i));
        }

        return JoinTypeTexts(parts);
    }

    private static string JoinTypeTexts(IReadOnlyList<string> parts)
    {
        var builder = new System.Text.StringBuilder();
        foreach (string part in parts)
        {
            if (builder.Length > 0
                && part is not ("(" or ")" or "," or "." or "%")
                && !builder[^1].Equals('(') && builder[^1] != '.' && builder[^1] != '%')
            {
                builder.Append(' ');
            }

            builder.Append(part);
        }

        return builder.ToString().Trim();
    }

    // ====== Analysis assembly / type resolution ======

    private static readonly HashSet<string> BuiltinScalarTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NUMBER", "VARCHAR2", "NVARCHAR2", "CHAR", "NCHAR", "DATE", "TIMESTAMP", "BOOLEAN",
        "PLS_INTEGER", "BINARY_INTEGER", "SIMPLE_INTEGER", "NATURAL", "POSITIVE", "NATURALN",
        "POSITIVEN", "SIGNTYPE", "FLOAT", "BINARY_FLOAT", "BINARY_DOUBLE", "DOUBLE", "BLOB",
        "CLOB", "NCLOB", "RAW", "LONG", "ROWID", "UROWID", "XMLTYPE", "JSON",
    };

    internal static (OracleTypeKind Kind, IReadOnlyList<OracleFieldInfo> Fields) ResolveTypeName(
        string typeName,
        IReadOnlyDictionary<string, OracleTypeDefinition> types,
        IReadOnlyDictionary<string, string> subtypes)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ResolveTypeName(typeName, types, subtypes, seen);
    }

    private static (OracleTypeKind Kind, IReadOnlyList<OracleFieldInfo> Fields) ResolveTypeName(
        string typeName,
        IReadOnlyDictionary<string, OracleTypeDefinition> types,
        IReadOnlyDictionary<string, string> subtypes,
        HashSet<string> seen)
    {
        string trimmed = typeName.Trim();
        if (trimmed.EndsWith("%TYPE", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("%ROWTYPE", StringComparison.OrdinalIgnoreCase))
        {
            return (OracleTypeKind.Unknown, []);
        }

        string baseName = BaseTypeName(trimmed);
        if (baseName.Length == 0)
        {
            return (OracleTypeKind.Unknown, []);
        }

        if (types.TryGetValue(baseName, out OracleTypeDefinition? definition))
        {
            return (definition.Kind, definition.Fields);
        }

        if (subtypes.TryGetValue(baseName, out string? baseType) && seen.Add(baseName))
        {
            return ResolveTypeName(baseType, types, subtypes, seen);
        }

        if (BuiltinScalarTypes.Contains(baseName) || baseName.Equals("INTERVAL", StringComparison.OrdinalIgnoreCase))
        {
            return (OracleTypeKind.Scalar, []);
        }

        return (OracleTypeKind.Unknown, []);
    }

    private static string BaseTypeName(string typeName)
    {
        string trimmed = typeName.Trim();
        int paren = trimmed.IndexOf('(');
        if (paren >= 0)
        {
            trimmed = trimmed[..paren];
        }

        int space = trimmed.IndexOf(' ');
        return space >= 0 ? trimmed[..space] : trimmed;
    }

    private OraclePlSqlAnalysis BuildAnalysis()
    {
        var scopes = new List<OraclePlSqlScope>();
        foreach (ScopeBuilder scope in _scopes)
        {
            var variables = new List<OracleVariableInfo>();
            foreach (RawVariable raw in scope.Variables)
            {
                if (raw.KindOverride is { } kindOverride)
                {
                    variables.Add(new OracleVariableInfo(raw.Name, raw.TypeName, kindOverride, raw.Position, []));
                    continue;
                }

                (OracleTypeKind kind, IReadOnlyList<OracleFieldInfo> fields) = ResolveTypeName(raw.TypeName, _types, _subtypes);
                variables.Add(new OracleVariableInfo(raw.Name, raw.TypeName, kind, raw.Position, fields));
            }

            int bodyStart = scope.BodyStart < 0 ? _tokens.Length : Math.Clamp(scope.BodyStart, 0, _tokens.Length);
            int bodyEnd = Math.Clamp(scope.BodyEnd, bodyStart, _tokens.Length);
            scopes.Add(new OraclePlSqlScope(
                Parameters: scope.Parameters,
                Variables: variables,
                Cursors: scope.Cursors,
                Exceptions: scope.Exceptions,
                EmbeddedSql: scope.Embedded,
                BodyTokens: _tokens[bodyStart..bodyEnd],
                IsFunction: scope.IsFunction,
                HasReturnStatement: scope.HasReturn,
                Position: scope.Position));
        }

        return new OraclePlSqlAnalysis(scopes, _typeList, _subtypeList);
    }
}
