using System.Text.RegularExpressions;
using JustyBase.Core.Risk;
using JustyBase.NetezzaSqlParser.Dialects;
using JustyBase.NetezzaSqlParser.Scripts;

namespace JustyBase.NetezzaSqlParser.Linter;

/// <summary>
/// Bridges the shared <see cref="SqlRiskAnalysisService"/> policy into lint
/// diagnostics with statement-level ranges, so every host (Avalonia editor,
/// desktop IDE) reports identical risk warnings during authoring.
/// </summary>
public static class RiskLintRules
{
    /// <summary>
    /// Registers the risk rules for <paramref name="dialect"/> into a host-owned
    /// registry. Dialect registries stay pure (dialect-prefixed rules only);
    /// hosts that want execution-risk diagnostics opt in via this helper.
    /// </summary>
    public static void AddTo(QualityRuleRegistry registry, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddRules(ForDialect(dialect));
    }

    /// <summary>Runs the risk checks directly (host merge point for analyze pipelines).</summary>
    public static IReadOnlyList<LintIssue> Check(string sql, SqlDialect dialect) =>
        ForDialect(dialect).SelectMany(rule => rule.Check(sql)).ToList();

    public static IReadOnlyList<LintRule> ForDialect(SqlDialect dialect) =>
    [
        new RiskRule(dialect, SqlRiskKind.UnsafeUpdateDelete, "RISK001", "Update/Delete Without Where",
            "UPDATE/DELETE without a WHERE clause may affect all rows."),
        new RiskRule(dialect, SqlRiskKind.MissingDistribute, "RISK002", "Create Table Without Distribute",
            "CREATE TABLE without a DISTRIBUTE option (Netezza)."),
        new RiskRule(dialect, SqlRiskKind.SelectInto, "RISK003", "Select Into",
            "SELECT INTO may cause table distribution problems."),
        new RiskRule(dialect, SqlRiskKind.UnsafeDrop, "RISK004", "Drop Statement",
            "DROP statement destroys database objects."),
    ];

    private sealed class RiskRule(SqlDialect dialect, SqlRiskKind kind, string id, string name, string description) : LintRule
    {
        private static readonly Regex IntoPattern = new(@"\bINTO\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CreateTablePattern = new(@"^CREATE\s+(TEMPORARY\s+|TEMP\s+|UNLOGGED\s+)*TABLE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        public override string Id => id;
        public override string Name => name;
        public override string Description => description;
        public override LintSeverity DefaultSeverity => LintSeverity.Warning;
        public override RuleCost Cost => RuleCost.Cheap;

        public override IEnumerable<LintIssue> Check(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) yield break;

            var driverName = dialect == SqlDialect.Netezza ? "Netezza" : dialect.ToString();
            var risks = new SqlRiskAnalysisService().Analyze(sql, driverName)
                .Where(r => r.Kind == kind)
                .ToList();
            if (risks.Count == 0) yield break;

            var masked = SqlTextMasker.MaskLiteralsAndComments(sql);
            var spans = SqlStatementScanner.Scan(sql, dialect).Statements;
            var used = new HashSet<int>();

            foreach (var risk in risks)
            {
                var span = FindSpan(masked, spans, used, kind);
                if (span is { } found)
                {
                    yield return new LintIssue(Id, risk.Message, DefaultSeverity, found.Start, found.End);
                }
                else
                {
                    yield return new LintIssue(Id, risk.Message, DefaultSeverity, 0, Math.Min(sql.Length, 1));
                }
            }
        }

        private static SqlStatementSpan? FindSpan(
            string masked, IReadOnlyList<SqlStatementSpan> spans, HashSet<int> used, SqlRiskKind kind)
        {
            for (var i = 0; i < spans.Count; i++)
            {
                if (used.Contains(i)) continue;
                var text = masked.Substring(spans[i].Start, spans[i].Length).TrimStart();
                var matches = kind switch
                {
                    SqlRiskKind.UnsafeUpdateDelete =>
                        text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) ||
                        text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase),
                    SqlRiskKind.UnsafeDrop =>
                        text.StartsWith("DROP", StringComparison.OrdinalIgnoreCase),
                    SqlRiskKind.SelectInto =>
                        IntoPattern.IsMatch(text),
                    SqlRiskKind.MissingDistribute =>
                        CreateTablePattern.IsMatch(text),
                    _ => false,
                };
                if (!matches) continue;
                used.Add(i);
                return spans[i];
            }
            return null;
        }
    }
}
