using System.Globalization;

namespace JustyBase.Core.Results;

/// <summary>Sort key for <see cref="ResultOperations.SortRows"/>.</summary>
/// <param name="Column">Zero-based column index.</param>
/// <param name="Descending">True for descending order.</param>
public sealed record ResultSortKey(int Column, bool Descending);

/// <summary>Column filter for <see cref="ResultOperations.MatchFilter"/>.</summary>
/// <param name="Column">Zero-based column index.</param>
/// <param name="Operator">contains/startswith/endswith/equals/notequals/greaterthan/greaterthanorequal/lessthan/lessthanorequal/in/isnull/isnotnull.</param>
/// <param name="Value">Comparison value (unused for in/isnull/isnotnull).</param>
/// <param name="Values">Candidate values for the <c>in</c> operator.</param>
/// <param name="Exclude">True to invert the match.</param>
public sealed record ResultColumnFilter(
    int Column,
    string Operator,
    string Value,
    IReadOnlyList<string> Values,
    bool? Exclude);

/// <summary>One distinct value with its occurrence count.</summary>
/// <param name="Value">First-seen cell value.</param>
/// <param name="Count">Occurrences in the filtered rows.</param>
public sealed record ResultDistinctValue(object? Value, int Count);

/// <summary>Per-column profile statistics over the filtered rows.</summary>
/// <param name="Column">Zero-based column index.</param>
/// <param name="Kind">unknown/number/boolean/temporal/text.</param>
/// <param name="Count">Non-null value count.</param>
/// <param name="Nulls">Null value count.</param>
/// <param name="Distinct">Distinct non-null value count (ordinal).</param>
/// <param name="Min">Formatted minimum (numeric invariant or ordinal string), when computable.</param>
/// <param name="Max">Formatted maximum, when computable.</param>
/// <param name="Mean">Formatted numeric mean, when numeric.</param>
/// <param name="Stddev">Formatted numeric population stddev, when numeric.</param>
/// <param name="TopValues">Most frequent values (up to 10), keyed by display text.</param>
public sealed record ResultColumnProfile(
    int Column,
    string Kind,
    int Count,
    int Nulls,
    int Distinct,
    string? Min,
    string? Max,
    string? Mean,
    string? Stddev,
    IReadOnlyList<ResultDistinctValue> TopValues);

/// <summary>Profile computation outcome including scope counters.</summary>
/// <param name="TotalRows">Rows before sampling.</param>
/// <param name="ExaminedRows">Rows actually scanned (after sampling).</param>
/// <param name="Sampled">True when sampling truncated the scan.</param>
/// <param name="Columns">Per-column profiles.</param>
public sealed record ResultProfile(
    int TotalRows,
    int ExaminedRows,
    bool Sampled,
    IReadOnlyList<ResultColumnProfile> Columns);

/// <summary>One grouping row set produced by <see cref="ResultOperations.GroupRows"/>.</summary>
/// <param name="KeyValues">First-row values of the group-by columns.</param>
/// <param name="Rows">Member rows in encounter order.</param>
public sealed record ResultGroup(IReadOnlyList<object?> KeyValues, IReadOnlyList<object?[]> Rows);

/// <summary>One pivot output row.</summary>
/// <param name="KeyValues">First-row values of the row columns.</param>
/// <param name="Display">Joined display text of the row key.</param>
/// <param name="Cells">Aggregate per pivot value.</param>
/// <param name="Total">Aggregate over the whole group.</param>
public sealed record ResultPivotRow(
    IReadOnlyList<object?> KeyValues,
    string Display,
    IReadOnlyList<string?> Cells,
    string? Total);

/// <summary>Pivot computation outcome.</summary>
/// <param name="PivotValues">Distinct pivot display values (capped).</param>
/// <param name="Rows">Output rows (capped).</param>
/// <param name="ColumnTotals">Aggregate per pivot value over all filtered rows.</param>
/// <param name="GrandTotal">Aggregate over all filtered rows.</param>
/// <param name="TruncatedRows">True when row groups exceed the cap.</param>
public sealed record ResultPivot(
    IReadOnlyList<string> PivotValues,
    IReadOnlyList<ResultPivotRow> Rows,
    IReadOnlyList<string?> ColumnTotals,
    string? GrandTotal,
    bool TruncatedRows);

/// <summary>One chart series (values aligned with categories; null where not numeric).</summary>
/// <param name="Column">Source column index.</param>
/// <param name="Values">Numeric values per category.</param>
public sealed record ResultChartSeries(int Column, IReadOnlyList<double?> Values);

/// <summary>Chart computation outcome (bar-like categories/series or scatter points).</summary>
/// <param name="Kind">Chart kind as requested.</param>
/// <param name="Categories">Kept category labels in rank order.</param>
/// <param name="Series">Per-value-column series.</param>
/// <param name="Points">Scatter points (first two value columns).</param>
/// <param name="OmittedCategories">Categories dropped by topN ranking.</param>
/// <param name="TruncatedPoints">True when scatter input exceeds the point cap.</param>
public sealed record ResultChartData(
    string Kind,
    IReadOnlyList<string> Categories,
    IReadOnlyList<ResultChartSeries> Series,
    IReadOnlyList<(double X, double Y)> Points,
    int OmittedCategories,
    bool TruncatedPoints);

/// <summary>
/// Pure row operations over materialized or streaming result rows (filter, sort,
/// aggregate, distinct, profile, grouping, pivot, chart data). Hosts keep only
/// JSON shaping and paging over these computations.
/// </summary>
public static class ResultOperations
{
    public const int ProfileSampleLimit = 1_000_000;
    public const int ChartScatterLimit = 5000;

    /// <summary>Cell accessor tolerant of short rows and negative indexes.</summary>
    public static object? Cell(object?[] row, int column) =>
        column >= 0 && column < row.Length ? row[column] : null;

    public static bool TryNumber(object? value, out double result)
    {
        result = 0;
        return value switch
        {
            null => false,
            double d => double.IsFinite(d) && (result = d) == d,
            int i => (result = i) == i,
            long l => (result = l) == l,
            decimal m => (result = (double)m) == (double)m,
            string s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out result),
            _ => double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out result),
        };
    }

    public static double? ParseNumber(object? value) => TryNumber(value, out var d) ? d : null;

    /// <summary>Nulls first, then numeric comparison when both sides parse, else ordinal-ignore-case text.</summary>
    public static int CompareValues(object? a, object? b)
    {
        if (a is null && b is null) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        if (TryNumber(a, out var na) && TryNumber(b, out var nb)) return na.CompareTo(nb);
        return string.Compare(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchFilter(object? value, ResultColumnFilter filter)
    {
        var op = filter.Operator.ToLowerInvariant();
        bool result;
        if (op == "isnull") result = value is null;
        else if (op == "isnotnull") result = value is not null;
        else if (value is null) result = false;
        else if (op == "in")
        {
            result = filter.Values.Any(v => string.Equals(value.ToString(), v, StringComparison.OrdinalIgnoreCase));
        }
        else if (op == "contains") result = (value.ToString() ?? "").Contains(filter.Value, StringComparison.OrdinalIgnoreCase);
        else if (op == "startswith") result = (value.ToString() ?? "").StartsWith(filter.Value, StringComparison.OrdinalIgnoreCase);
        else if (op == "endswith") result = (value.ToString() ?? "").EndsWith(filter.Value, StringComparison.OrdinalIgnoreCase);
        else if (op == "equals") result = CompareValues(value, filter.Value) == 0;
        else if (op == "notequals") result = CompareValues(value, filter.Value) != 0;
        else if (op == "greaterthan") result = CompareValues(value, filter.Value) > 0;
        else if (op == "greaterthanorequal") result = CompareValues(value, filter.Value) >= 0;
        else if (op == "lessthan") result = CompareValues(value, filter.Value) < 0;
        else if (op == "lessthanorequal") result = CompareValues(value, filter.Value) <= 0;
        else result = true;
        return filter.Exclude == true ? !result : result;
    }

    /// <summary>Streaming filter: optional any-cell text search, then sequential column filters.</summary>
    public static IEnumerable<object?[]> EnumerateFiltered(
        IEnumerable<object?[]> rows, string? search, IReadOnlyList<ResultColumnFilter>? filters)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            rows = rows.Where(r => r.Any(v => (v?.ToString() ?? "").Contains(search, StringComparison.OrdinalIgnoreCase)));
        }
        if (filters is { Count: > 0 })
        {
            foreach (var f in filters)
            {
                rows = rows.Where(r => MatchFilter(Cell(r, f.Column), f));
            }
        }
        return rows;
    }

    public static List<object?[]> FilterRows(
        IEnumerable<object?[]> rows, string? search, IReadOnlyList<ResultColumnFilter>? filters) =>
        EnumerateFiltered(rows, search, filters).ToList();

    /// <summary>In-place multi-key sort using <see cref="CompareValues"/>.</summary>
    public static void SortRows(List<object?[]> rows, IReadOnlyList<ResultSortKey>? specs)
    {
        if (specs is not { Count: > 0 }) return;
        rows.Sort((a, b) =>
        {
            foreach (var spec in specs)
            {
                var cmp = CompareValues(Cell(a, spec.Column), Cell(b, spec.Column));
                if (cmp != 0) return spec.Descending ? -cmp : cmp;
            }
            return 0;
        });
    }

    /// <summary>Formatted aggregate (count/countdistinct over all rows; numeric functions over parseable cells).</summary>
    public static string? Aggregate(IReadOnlyList<object?[]> rows, int column, string function)
    {
        var fn = function.ToLowerInvariant();
        if (fn == "count") return rows.Count.ToString(CultureInfo.InvariantCulture);
        if (fn == "countdistinct")
        {
            return rows.Select(r => Cell(r, column)?.ToString() ?? "\0")
                .Where(k => k != "\0").Distinct(StringComparer.Ordinal).Count()
                .ToString(CultureInfo.InvariantCulture);
        }
        var nums = rows.Select(r => Cell(r, column)).Where(v => TryNumber(v, out _))
            .Select(v => { TryNumber(v, out var d); return d; }).ToList();
        if (nums.Count == 0) return null;
        return fn switch
        {
            "sum" => nums.Sum().ToString(CultureInfo.InvariantCulture),
            "avg" => nums.Average().ToString(CultureInfo.InvariantCulture),
            "min" => nums.Min().ToString(CultureInfo.InvariantCulture),
            "max" => nums.Max().ToString(CultureInfo.InvariantCulture),
            "stddev" =>
                Math.Sqrt(nums.Sum(n => { var a = nums.Average(); return (n - a) * (n - a); }) / nums.Count).ToString(CultureInfo.InvariantCulture),
            "median" =>
                nums.OrderBy(n => n).ElementAt(nums.Count / 2).ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    /// <summary>Distinct values of one column with counts, ordered by count desc then display text.</summary>
    public static IReadOnlyList<ResultDistinctValue> DistinctCounts(
        IEnumerable<object?[]> rows, int column, string? valueSearch)
    {
        var counts = new Dictionary<string, (object? Value, int Count)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (column < 0 || column >= row.Length) continue;
            var key = row[column]?.ToString() ?? "\0null";
            if (!string.IsNullOrEmpty(valueSearch) &&
                !key.Contains(valueSearch, StringComparison.OrdinalIgnoreCase)) continue;
            if (counts.TryGetValue(key, out var entry)) counts[key] = (entry.Value, entry.Count + 1);
            else counts[key] = (row[column], 1);
        }
        return counts.Values
            .OrderByDescending(e => e.Count)
            .ThenBy(e => e.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(e => new ResultDistinctValue(e.Value, e.Count))
            .ToList();
    }

    /// <summary>Per-column profile over the given rows, sampling past <see cref="ProfileSampleLimit"/>.</summary>
    public static ResultProfile ComputeProfile(IReadOnlyList<object?[]> rows, int columnCount)
    {
        var totalScan = rows.Count;
        var sampled = totalScan > ProfileSampleLimit;
        var scanRows = sampled ? rows.Take(ProfileSampleLimit).ToList() : rows;
        var columns = new List<ResultColumnProfile>(Math.Max(columnCount, 0));
        for (var c = 0; c < columnCount; c++)
        {
            var values = scanRows.Select(r => c < r.Length ? r[c] : null).ToList();
            var nonNull = values.Where(v => v is not null).ToList();
            var distinct = nonNull.Select(v => v!.ToString() ?? "").Distinct(StringComparer.Ordinal).Count();
            var isNumber = nonNull.Count > 0 && nonNull.All(v => TryNumber(v, out _));
            var isBool = nonNull.Count > 0 && nonNull.All(v => v is bool);
            var kind = nonNull.Count == 0 ? "unknown"
                : isNumber ? "number"
                : isBool ? "boolean"
                : nonNull.All(v => v is DateTime or DateTimeOffset) ? "temporal"
                : "text";
            string? min = null, max = null, mean = null, stddev = null;
            if (isNumber)
            {
                var nums = nonNull.Select(v => { TryNumber(v, out var d); return d; }).ToList();
                min = nums.Min().ToString(CultureInfo.InvariantCulture);
                max = nums.Max().ToString(CultureInfo.InvariantCulture);
                mean = nums.Average().ToString(CultureInfo.InvariantCulture);
                var avg = nums.Average();
                stddev = Math.Sqrt(nums.Sum(n => (n - avg) * (n - avg)) / Math.Max(nums.Count, 1))
                    .ToString(CultureInfo.InvariantCulture);
            }
            else if (nonNull.Count > 0)
            {
                var strs = nonNull.Select(v => v!.ToString() ?? "").ToList();
                min = strs.Min(StringComparer.Ordinal);
                max = strs.Max(StringComparer.Ordinal);
            }
            var topValues = nonNull
                .GroupBy(v => v!.ToString() ?? "")
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new ResultDistinctValue(g.Key, g.Count()))
                .ToList();
            columns.Add(new ResultColumnProfile(
                c, kind, nonNull.Count, values.Count - nonNull.Count, distinct,
                min, max, mean, stddev, topValues));
        }
        return new ResultProfile(totalScan, scanRows.Count, sampled, columns);
    }

    /// <summary>Groups rows by the given columns, preserving first-encounter group order.</summary>
    public static IReadOnlyList<ResultGroup> GroupRows(IReadOnlyList<object?[]> rows, IReadOnlyList<int> groupBy)
    {
        var groups = new Dictionary<string, List<object?[]>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var row in rows)
        {
            var key = string.Join("\u001f", groupBy.Select(c => Cell(row, c)?.ToString() ?? "\0"));
            if (!groups.ContainsKey(key)) { groups[key] = []; order.Add(key); }
            groups[key].Add(row);
        }
        var result = new List<ResultGroup>(order.Count);
        foreach (var key in order)
        {
            var groupRows = groups[key];
            var first = groupRows[0];
            result.Add(new ResultGroup(
                groupBy.Select(c => Cell(first, c)).ToList(),
                groupRows));
        }
        return result;
    }

    /// <summary>Two-dimensional pivot aggregation over filtered rows.</summary>
    public static ResultPivot ComputePivot(
        IReadOnlyList<object?[]> rows,
        IReadOnlyList<int> rowColumns,
        int pivotColumn,
        int valueColumn,
        string aggregate,
        int maxRows,
        int maxColumns)
    {
        static string Display(object?[] row, int column) =>
            column < row.Length ? row[column]?.ToString() ?? "(null)" : "(null)";

        var pivotValues = new List<string>();
        if (pivotColumn >= 0)
        {
            pivotValues = rows
                .Select(r => Display(r, pivotColumn))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(maxColumns, 0))
                .ToList();
        }

        var groups = new Dictionary<string, List<object?[]>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var row in rows)
        {
            var key = string.Join("\u001f", rowColumns.Select(c => c < row.Length ? row[c]?.ToString() ?? "\0" : "\0"));
            if (!groups.ContainsKey(key)) { groups[key] = []; order.Add(key); }
            groups[key].Add(row);
        }

        var rowsOut = new List<ResultPivotRow>();
        foreach (var key in order.Take(Math.Max(maxRows, 0)))
        {
            var groupRows = groups[key];
            var first = groupRows[0];
            var display = string.Join(" / ", rowColumns.Select(c => c < first.Length ? first[c]?.ToString() ?? "(null)" : "(null)"));
            var cells = new List<string?>(pivotValues.Count);
            foreach (var pvStr in pivotValues)
            {
                var subset = pivotColumn >= 0
                    ? groupRows.Where(r => string.Equals(Display(r, pivotColumn), pvStr, StringComparison.OrdinalIgnoreCase)).ToList()
                    : groupRows;
                cells.Add(Aggregate(subset, valueColumn, aggregate));
            }
            rowsOut.Add(new ResultPivotRow(
                rowColumns.Select(c => c < first.Length ? first[c] : null).ToList(),
                display,
                cells,
                Aggregate(groupRows, valueColumn, aggregate)));
        }

        var columnTotals = new List<string?>(pivotValues.Count);
        foreach (var pvStr in pivotValues)
        {
            var subset = pivotColumn >= 0
                ? rows.Where(r => string.Equals(Display(r, pivotColumn), pvStr, StringComparison.OrdinalIgnoreCase)).ToList()
                : rows;
            columnTotals.Add(Aggregate(subset, valueColumn, aggregate));
        }

        return new ResultPivot(
            pivotValues,
            rowsOut,
            columnTotals,
            Aggregate(rows, valueColumn, aggregate),
            order.Count > Math.Max(maxRows, 0));
    }

    /// <summary>Chart data preparation: scatter points, or category grouping ranked by first value column.</summary>
    public static ResultChartData ComputeChart(
        IReadOnlyList<object?[]> rows,
        string kind,
        int categoryColumn,
        IReadOnlyList<int> valueColumns,
        string aggregate,
        int topN)
    {
        if (kind == "scatter" && valueColumns.Count >= 2)
        {
            var points = new List<(double X, double Y)>();
            foreach (var row in rows.Take(ChartScatterLimit))
            {
                if (TryNumber(Cell(row, valueColumns[0]), out var x) && TryNumber(Cell(row, valueColumns[1]), out var y))
                {
                    points.Add((x, y));
                }
            }
            return new ResultChartData(kind, [], [], points, 0, rows.Count > ChartScatterLimit);
        }

        var groups = new Dictionary<string, List<object?[]>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var row in rows)
        {
            var key = Cell(row, categoryColumn)?.ToString() ?? "(null)";
            if (!groups.ContainsKey(key)) { groups[key] = []; order.Add(key); }
            groups[key].Add(row);
        }
        var ranked = order
            .OrderByDescending(k => Math.Abs(ParseNumber(Aggregate(groups[k], valueColumns.Count > 0 ? valueColumns[0] : -1, aggregate)) ?? 0))
            .ToList();
        var kept = topN > 0 ? ranked.Take(topN).ToList() : ranked;
        var omitted = ranked.Count - kept.Count;
        var series = valueColumns.Select(vc => new ResultChartSeries(
            vc,
            kept.Select(k => ParseNumber(Aggregate(groups[k], vc, aggregate))).ToList())).ToList();
        return new ResultChartData(kind, kept, series, [], omitted, false);
    }
}
