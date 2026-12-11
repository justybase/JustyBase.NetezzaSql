using JustyBase.NetezzaSqlParser.Ast;
using JustyBase.NetezzaSqlParser.Lexer;
using JustyBase.NetezzaSqlParser.Parser;
using Superpower.Model;

namespace JustyBase.NetezzaSqlParser.Visitor;

/// <summary>
/// Oracle PL/SQL scope validation over the structured
/// <see cref="OraclePlSqlAnalysis"/> attached by the Oracle parser.
/// Reuses the NZPLSQL procedure-scope machinery (unused variables SQL039,
/// unassigned OUT parameters SQL040, standalone SELECT SQL037); record-field
/// and subscript checks use ORA006/ORA007 because SQL042/SQL043 already mean
/// UPDATE/DELETE-without-WHERE in this codebase.
/// </summary>
public partial class NzSqlVisitor
{
    public void Visit(OracleAnonymousBlockStatement stmt) => VisitOraclePlSql(stmt.Analysis);

    public void Visit(OracleProgramUnitStatement stmt) => VisitOraclePlSql(stmt.Analysis);

    private void VisitOraclePlSql(OraclePlSqlAnalysis? analysis)
    {
        if (analysis is null)
        {
            return;
        }

        var types = new Dictionary<string, OracleTypeDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (OracleTypeDefinition definition in analysis.TypeDefinitions)
        {
            types[definition.Name] = definition;
        }

        var subtypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (OracleSubtypeDefinition subtype in analysis.Subtypes)
        {
            subtypes[subtype.Name] = subtype.BaseType;
        }

        _scope.EnterScope();
        foreach (OraclePlSqlScope scope in analysis.Scopes)
        {
            VisitOracleScope(scope, types, subtypes);
        }

        _scope.ExitScope();
    }

    private void VisitOracleScope(
        OraclePlSqlScope scope,
        Dictionary<string, OracleTypeDefinition> types,
        Dictionary<string, string> subtypes)
    {
        var previousProcedureScope = _procedureScope;
        bool previousInProcedureContext = _inProcedureContext;
        _procedureScope = new ProcedureScopeBuilder();

        foreach (OracleParameterInfo parameter in scope.Parameters)
        {
            _procedureScope.RegisterParameter(new ProcedureParameter(
                parameter.Position, parameter.Name, parameter.Mode));
        }

        foreach (OracleVariableInfo variable in scope.Variables)
        {
            _procedureScope.RegisterVariable(new VariableDeclaration(
                variable.Position,
                variable.Name,
                new DataTypeInfo(variable.Position, variable.TypeName, null),
                Alias: false,
                Constant: false,
                AliasFor: null));
        }

        _inProcedureContext = true;

        var usedCursors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MarkOracleBodyTokensUsed(scope, types, subtypes, usedCursors);

        foreach (OracleCursorInfo cursor in scope.Cursors)
        {
            if (!usedCursors.Contains(cursor.Name))
            {
                AddError(
                    $"Cursor '{cursor.Name.ToUpperInvariant()}' is declared but never used",
                    "information", "SQL039", cursor.Position);
            }
        }

        foreach (OracleEmbeddedSql embedded in scope.EmbeddedSql)
        {
            if (embedded.IsStandaloneSelect)
            {
                AddError(
                    "Possibly standalone SELECT in PL/SQL block should use INTO or BULK COLLECT if the result is expected to be consumed",
                    "information", "SQL037", embedded.Position);
            }

            var subParser = new OracleSqlParser(embedded.Tokens.ToArray());
            Statement? embeddedStatement = subParser.Parse();
            if (embeddedStatement is not null)
            {
                // Embedded SQL gets real column validation (SQL004), unlike
                // NZPLSQL bodies where every name may be a variable. Declared
                // PL/SQL names are lent to the column checker as known scalar
                // names so parameters/variables do not false-positive.
                var savedAccessParameters = _accessParameterNames.ToArray();
                foreach (OracleVariableInfo variable in scope.Variables)
                {
                    _accessParameterNames.Add(variable.Name);
                }

                foreach (OracleParameterInfo parameter in scope.Parameters)
                {
                    _accessParameterNames.Add(parameter.Name);
                }

                _inProcedureContext = false;
                try
                {
                    Visit(embeddedStatement);
                }
                finally
                {
                    _inProcedureContext = true;
                    _accessParameterNames.Clear();
                    foreach (string saved in savedAccessParameters)
                    {
                        _accessParameterNames.Add(saved);
                    }
                }
            }
        }

        if (scope.IsFunction && !scope.HasReturnStatement)
        {
            AddError(
                "Function body has no RETURN statement",
                "warning", "SQL038", scope.Position);
        }

        foreach (ValidationError diagnostic in _procedureScope.Finalize())
        {
            AddError(diagnostic.Message, diagnostic.Severity, diagnostic.Code, diagnostic.Position,
                diagnostic.EndLine, diagnostic.EndColumn);
        }

        _procedureScope = previousProcedureScope;
        _inProcedureContext = previousInProcedureContext;
    }

    private void MarkOracleBodyTokensUsed(
        OraclePlSqlScope scope,
        Dictionary<string, OracleTypeDefinition> types,
        Dictionary<string, string> subtypes,
        HashSet<string> usedCursors)
    {
        var cursorNames = new HashSet<string>(scope.Cursors.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var variablesByName = new Dictionary<string, OracleVariableInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (OracleVariableInfo variable in scope.Variables)
        {
            variablesByName[variable.Name] = variable;
        }

        var parametersByName = new Dictionary<string, OracleParameterInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (OracleParameterInfo parameter in scope.Parameters)
        {
            parametersByName[parameter.Name] = parameter;
        }

        IReadOnlyList<Token<NzToken>> tokens = scope.BodyTokens;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!TryGetNameToken(tokens[i], out string name))
            {
                continue;
            }

            bool precededByDot = i > 0 && tokens[i - 1].ToStringValue() == ".";
            if (precededByDot)
            {
                continue;
            }

            _procedureScope?.MarkNameUsed(name);
            if (cursorNames.Contains(name))
            {
                usedCursors.Add(name);
            }

            if (variablesByName.TryGetValue(name, out OracleVariableInfo? variable))
            {
                CheckOracleAccessChain(tokens, i, variable.TypeKind, variable.RecordFields, variable.TypeName, name, types, subtypes);
            }
            else if (parametersByName.TryGetValue(name, out OracleParameterInfo? parameter))
            {
                (OracleTypeKind kind, IReadOnlyList<OracleFieldInfo> fields, _) =
                    ResolveOracleType(parameter.TypeName, types, subtypes);
                CheckOracleAccessChain(tokens, i, kind, fields, parameter.TypeName, name, types, subtypes);
            }
        }
    }

    private void CheckOracleAccessChain(
        IReadOnlyList<Token<NzToken>> tokens,
        int nameIndex,
        OracleTypeKind kind,
        IReadOnlyList<OracleFieldInfo> fields,
        string typeName,
        string variableName,
        Dictionary<string, OracleTypeDefinition> types,
        Dictionary<string, string> subtypes)
    {
        string currentDisplay = ResolveOracleType(typeName, types, subtypes).DisplayName;
        OracleTypeKind currentKind = kind;
        IReadOnlyList<OracleFieldInfo> currentFields = fields;
        int j = nameIndex + 1;

        while (j + 1 < tokens.Count
            && tokens[j].ToStringValue() == "."
            && TryGetNameToken(tokens[j + 1], out string field))
        {
            if (currentKind == OracleTypeKind.Record)
            {
                OracleFieldInfo? fieldDef = currentFields.FirstOrDefault(
                    f => string.Equals(f.Name, field, StringComparison.OrdinalIgnoreCase));
                if (fieldDef is null)
                {
                    AddError(
                        $"Unknown field '{field.ToUpperInvariant()}' on RECORD type '{currentDisplay.ToUpperInvariant()}'",
                        "error", "ORA006", SourcePosition.FromToken(tokens[j + 1]));
                    return;
                }

                (OracleTypeKind nextKind, IReadOnlyList<OracleFieldInfo> nextFields, string nextDisplay) =
                    ResolveOracleType(fieldDef.TypeName, types, subtypes);
                if (nextKind != OracleTypeKind.Record)
                {
                    // Scalar/unknown member: deeper accesses are not checked
                    // (builtin-typed values are only subscript-checked).
                    return;
                }

                currentKind = nextKind;
                currentFields = nextFields;
                currentDisplay = nextDisplay;
                j += 2;
                continue;
            }

            if (currentKind == OracleTypeKind.Collection)
            {
                AddError(
                    $"Invalid field access '{field.ToUpperInvariant()}' on collection '{variableName.ToUpperInvariant()}'",
                    "error", "ORA007", SourcePosition.FromToken(tokens[j + 1]));
                return;
            }

            // Scalar / cursor record / unknown: field access is not checked.
            return;
        }

        if (j == nameIndex + 1 && j < tokens.Count && tokens[j].ToStringValue() == "(")
        {
            if (currentKind is OracleTypeKind.Scalar or OracleTypeKind.Record)
            {
                AddError(
                    $"Invalid subscript access on '{variableName.ToUpperInvariant()}' of type '{currentDisplay.ToUpperInvariant()}'",
                    "error", "ORA007", SourcePosition.FromToken(tokens[nameIndex]));
            }
        }
    }

    private static bool TryGetNameToken(Token<NzToken> token, out string name)
    {
        string text = token.ToStringValue();
        if (text.Length == 0)
        {
            name = string.Empty;
            return false;
        }

        if (text[0] == '"')
        {
            name = text.Trim('"');
            return name.Length > 0;
        }

        name = text;
        return char.IsLetter(text[0]) || text[0] == '_';
    }

    private sealed record ResolvedOracleType(OracleTypeKind Kind, IReadOnlyList<OracleFieldInfo> Fields, string DisplayName);

    private static readonly HashSet<string> OracleBuiltinScalarTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NUMBER", "VARCHAR2", "NVARCHAR2", "CHAR", "NCHAR", "DATE", "TIMESTAMP", "BOOLEAN",
        "PLS_INTEGER", "BINARY_INTEGER", "SIMPLE_INTEGER", "NATURAL", "POSITIVE", "NATURALN",
        "POSITIVEN", "SIGNTYPE", "FLOAT", "BINARY_FLOAT", "BINARY_DOUBLE", "DOUBLE", "BLOB",
        "CLOB", "NCLOB", "RAW", "LONG", "ROWID", "UROWID", "XMLTYPE", "JSON", "INTERVAL",
    };

    private static ResolvedOracleType ResolveOracleType(
        string typeName,
        Dictionary<string, OracleTypeDefinition> types,
        Dictionary<string, string> subtypes)
        => ResolveOracleType(typeName, types, subtypes, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private static ResolvedOracleType ResolveOracleType(
        string typeName,
        Dictionary<string, OracleTypeDefinition> types,
        Dictionary<string, string> subtypes,
        HashSet<string> seen)
    {
        string trimmed = typeName.Trim();
        if (trimmed.EndsWith("%TYPE", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("%ROWTYPE", StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedOracleType(OracleTypeKind.Unknown, [], trimmed);
        }

        string baseName = BaseTypeName(trimmed);
        if (baseName.Length == 0)
        {
            return new ResolvedOracleType(OracleTypeKind.Unknown, [], trimmed);
        }

        if (types.TryGetValue(baseName, out OracleTypeDefinition? definition))
        {
            return new ResolvedOracleType(definition.Kind, definition.Fields, definition.Name);
        }

        if (subtypes.TryGetValue(baseName, out string? baseType) && seen.Add(baseName))
        {
            return ResolveOracleType(baseType, types, subtypes, seen);
        }

        return OracleBuiltinScalarTypes.Contains(baseName)
            ? new ResolvedOracleType(OracleTypeKind.Scalar, [], baseName)
            : new ResolvedOracleType(OracleTypeKind.Unknown, [], baseName);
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
}
