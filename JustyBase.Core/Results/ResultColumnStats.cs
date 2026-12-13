using System.Globalization;

namespace JustyBase.Core.Results;

/// <summary>Exact decimal statistics over one result column.</summary>
/// <param name="Sum">Exact decimal sum (zero when the column is not numeric or has no values).</param>
/// <param name="NotNullCount">Non-null cell count.</param>
/// <param name="DistinctCount">Distinct non-null values by their text form.</param>
/// <param name="Min">Exact decimal minimum, when the column is numeric and has values.</param>
/// <param name="Max">Exact decimal maximum, when the column is numeric and has values.</param>
public sealed record ResultColumnStats(decimal Sum, int NotNullCount, int DistinctCount, decimal? Min, decimal? Max);

/// <summary>
/// Decimal-exact per-column statistics shared by the hosts (group-header aggregates,
/// selection summaries). Distinctness is by cell text, mirroring the grid's historical
/// grouping semantics. When the column is not numeric the numeric
/// accumulation is skipped entirely (sum stays zero, min/max stay null) — callers pass
/// the declared column type knowledge they already have; values themselves are never
/// type-sniffed, so a provider returning an <c>int</c> for a declared-string column does
/// not silently turn into a numeric column.
/// </summary>
public static class ResultColumnStatsCalculator
{
    public static ResultColumnStats Compute(IEnumerable<object?[]> rows, int column, bool numericColumn)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(column);

        decimal sum = 0;
        int notNullCount = 0;
        decimal min = decimal.MaxValue;
        decimal max = decimal.MinValue;
        var distinct = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var value = column < row.Length ? row[column] : null;
            if (value is null || value == DBNull.Value)
                continue;

            notNullCount++;
            if (numericColumn)
            {
                decimal numeric = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                sum += numeric;
                if (numeric < min) min = numeric;
                if (numeric > max) max = numeric;
            }
            distinct.Add(value.ToString() ?? string.Empty);
        }

        return new ResultColumnStats(
            sum,
            notNullCount,
            distinct.Count,
            numericColumn && min != decimal.MaxValue ? min : null,
            numericColumn && max != decimal.MinValue ? max : null);
    }
}
