using JustyBase.Core.Results;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>
/// Shared grouping plan (both hosts): ordering, boundaries, window cut, header-budget
/// level trimming and changed-level scans, over plain object rows. Key scenarios mirror
/// the Avalonia grid's contract tests.
/// </summary>
public sealed class ResultGroupPlanTests
{
    private static readonly object NullKey = new();

    private static object? Key(object?[] row, int column) =>
        column < row.Length && row[column] is { } value && value != DBNull.Value ? value : NullKey;

    private static Func<object?[], object?> Sel(int column) => row => Key(row, column);

    private static readonly IComparer<object?> Ascending = Comparer<object?>.Create((a, b) =>
        ReferenceEquals(a, b) ? 0 :
        a is null || ReferenceEquals(a, NullKey) ? -1 :
        b is null || ReferenceEquals(b, NullKey) ? 1 :
        string.CompareOrdinal(a.ToString(), b.ToString()));

    private static object?[][] Rows(params object?[][] rows) => rows;

    [Fact]
    public void OrderAndCompute_CountsEachGroup()
    {
        var rows = Rows(["B", 1], ["A", 2], ["B", 3], ["C", 4]);

        var ordered = ResultGroupPlan.OrderRows(rows, [Sel(0)], [Ascending]);
        var plan = ResultGroupPlan.Compute(ordered, [Sel(0)], groupLimit: 0, headerLimit: 0);

        Assert.Equal(["A", "B", "B", "C"], ordered.Select(r => r[0]));
        Assert.Equal(["A", "B", "C"], plan.Groups.Select(g => g.KeyValues[0]));
        Assert.Equal([1, 2, 1], plan.Groups.Select(g => g.Count));
        Assert.Equal([0, 1, 3], plan.Groups.Select(g => g.StartRow));
        Assert.Equal(3, plan.VisibleGroups);
        Assert.Equal(4, plan.WindowRows);
        Assert.Equal(1, plan.AppliedLevelCount);
    }

    [Fact]
    public void OrderRows_InnermostComparerSortsInsideGroups()
    {
        var rows = Rows(["B", 1], ["A", 4], ["B", 3], ["A", 2]);
        var descending = Comparer<object?[]>.Create((a, b) => ((int)b[1]!).CompareTo((int)a[1]!));

        var ordered = ResultGroupPlan.OrderRows(rows, [Sel(0)], [Ascending], descending);

        Assert.Equal(["A:4", "A:2", "B:3", "B:1"], ordered.Select(r => $"{r[0]}:{r[1]}"));
    }

    [Fact]
    public void Window_CutsWholeTopLevelGroupsOnly()
    {
        var rows = Rows(["A", 1], ["A", 2], ["A", 3], ["B", 4], ["B", 5], ["C", 6]);

        var plan = ResultGroupPlan.Compute(rows, [Sel(0)], groupLimit: 2, headerLimit: 0);

        Assert.Equal(3, plan.Groups.Count);
        Assert.Equal(2, plan.VisibleGroups);
        Assert.Equal(5, plan.WindowRows);
    }

    [Fact]
    public void HeaderBudget_DropsDeepestLevelButKeepsEveryTopLevelGroup()
    {
        var rows = Rows(["EU", "PAID"], ["EU", "HOLD"], ["US", "PAID"], ["US", "PAID"]);

        var plan = ResultGroupPlan.Compute(rows, [Sel(0), Sel(1)], groupLimit: 0, headerLimit: 4);

        Assert.Equal(1, plan.AppliedLevelCount);
        Assert.Equal(2, plan.Groups.Count);
        Assert.Equal(2, plan.VisibleGroups);
        Assert.Equal(4, plan.WindowRows);
        Assert.Equal([2, 3], plan.VisibleHeadersPerLevel); // per requested level; adapter sums the applied prefix (2)
    }

    [Fact]
    public void HeaderBudget_AboveNestedHeadersKeepsAllLevels()
    {
        var rows = Enumerable.Range(0, 50).Select(i => new object?[] { i % 5, i }).ToArray();
        var ordered = ResultGroupPlan.OrderRows(rows, [Sel(0), Sel(1)], [Ascending, Ascending]);

        var plan = ResultGroupPlan.Compute(ordered, [Sel(0), Sel(1)], groupLimit: 0, headerLimit: 100);

        Assert.Equal(2, plan.AppliedLevelCount);
        Assert.Equal(55, plan.VisibleHeadersPerLevel.Sum());
    }

    [Fact]
    public void NullAndDbNullKeysShareOneGroup()
    {
        var rows = Rows([null], [DBNull.Value], ["A"]);

        var plan = ResultGroupPlan.Compute(rows, [Sel(0)], groupLimit: 0, headerLimit: 0);

        Assert.Equal(2, plan.Groups.Count);
        Assert.Same(NullKey, plan.Groups[0].KeyValues[0]);
        Assert.Equal(2, plan.Groups[0].Count);
    }

    [Fact]
    public void ComputeChangedLevels_MarksFirstChangedLevelPerRow()
    {
        var rows = Rows(["EU", "PAID"], ["EU", "PAID"], ["EU", "HOLD"], ["US", "PAID"]);

        var changed = ResultGroupPlan.ComputeChangedLevels(rows, [Sel(0), Sel(1)]);

        Assert.Equal([0, 2, 1, 0], changed);
        var plan = ResultGroupPlan.Compute(rows, [Sel(0), Sel(1)], groupLimit: 0, headerLimit: 0);
        Assert.Equal(changed, plan.ChangedLevels);
        Assert.Equal([3, 2], plan.Groups.Select(g => g.HeadersPerLevel.Sum()));
    }

    [Fact]
    public void Compute_WithoutLevelsKeepsEverything()
    {
        var rows = Rows(["A"], ["B"]);

        var plan = ResultGroupPlan.Compute<object?[]>(rows, [], groupLimit: 5, headerLimit: 5);

        Assert.Empty(plan.Groups);
        Assert.Equal(0, plan.VisibleGroups);
        Assert.Equal(2, plan.WindowRows);
        Assert.Equal(0, plan.AppliedLevelCount);
    }

    [Fact]
    public void OrderRows_WithCancelledToken_Throws()
    {
        var rows = Rows(["A"], ["B"]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            ResultGroupPlan.OrderRows(rows, [Sel(0)], [Ascending], cancellationToken: cts.Token));
    }

    [Fact]
    public void TrimLevels_AlwaysKeepsFirstLevel()
    {
        Assert.Equal(1, ResultGroupPlan.TrimLevels(3, [100, 100, 100], headerLimit: 10));
        Assert.Equal(3, ResultGroupPlan.TrimLevels(3, [100, 100, 100], headerLimit: 0));
        Assert.Equal(2, ResultGroupPlan.TrimLevels(3, [5, 5, 5], headerLimit: 10));
    }
}

public sealed class ResultColumnStatsTests
{
    [Fact]
    public void Compute_NumericColumnSumsExactlyAndTracksDistinct()
    {
        List<object?[]> rows =
        [
            [1.10m, "a"],
            [2.20m, "a"],
            [null, "b"],
            [DBNull.Value, null],
        ];

        var stats = ResultColumnStatsCalculator.Compute(rows, 0, numericColumn: true);

        Assert.Equal(3.30m, stats.Sum);
        Assert.Equal(2, stats.NotNullCount);
        Assert.Equal(2, stats.DistinctCount);
        Assert.Equal(1.10m, stats.Min);
        Assert.Equal(2.20m, stats.Max);
    }

    [Fact]
    public void Compute_TextColumnSkipsNumericAccumulation()
    {
        List<object?[]> rows = [["1.5"], ["2.5"], ["1.5"]];

        var stats = ResultColumnStatsCalculator.Compute(rows, 0, numericColumn: false);

        Assert.Equal(0m, stats.Sum);
        Assert.Null(stats.Min);
        Assert.Null(stats.Max);
        Assert.Equal(3, stats.NotNullCount);
        Assert.Equal(2, stats.DistinctCount);
    }

    [Fact]
    public void Compute_EmptyNumericColumnHasNoMinMax()
    {
        List<object?[]> rows = [[null], [DBNull.Value]];

        var stats = ResultColumnStatsCalculator.Compute(rows, 0, numericColumn: true);

        Assert.Equal(0, stats.NotNullCount);
        Assert.Null(stats.Min);
        Assert.Null(stats.Max);
    }
}
