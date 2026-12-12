using JustyBase.Core.Results;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Pure result-row operations shared by both hosts.</summary>
public sealed class ResultOperationsTests
{
    private static readonly List<object?[]> Rows =
    [
        [2, "bob", null],
        [1, "ala", true],
        [10, "cy", true],
        [null, "ala", null],
    ];

    [Fact]
    public void CompareValues_NullsFirstNumbersThenText()
    {
        Assert.True(ResultOperations.CompareValues(null, 1) < 0);
        Assert.True(ResultOperations.CompareValues(2, "10") < 0);
        Assert.True(ResultOperations.CompareValues("b", "A") > 0);
        Assert.Equal(0, ResultOperations.CompareValues(null, null));
    }

    [Fact]
    public void FilterSortAggregate_WorkTogether()
    {
        var filtered = ResultOperations.FilterRows(Rows, "al", null);
        Assert.Equal(2, filtered.Count);

        var positive = ResultOperations.FilterRows(Rows, null,
            [new ResultColumnFilter(0, "greaterthan", "1", [], null)]);
        Assert.Equal(2, positive.Count);

        var sorted = Rows.ToList();
        ResultOperations.SortRows(sorted, [new ResultSortKey(0, false)]);
        Assert.Null(sorted[0][0]);
        Assert.Equal(1, sorted[1][0]);
        Assert.Equal(10, sorted[3][0]);

        Assert.Equal("13", ResultOperations.Aggregate(Rows, 0, "sum"));
        Assert.Equal("4", ResultOperations.Aggregate(Rows, 0, "count"));
        Assert.Equal("3", ResultOperations.Aggregate(Rows, 1, "countdistinct"));
        Assert.Null(ResultOperations.Aggregate(Rows, 1, "sum"));
    }

    [Fact]
    public void DistinctCounts_OrdersByCountThenKey()
    {
        var distinct = ResultOperations.DistinctCounts(Rows, 1, null);
        Assert.Equal(3, distinct.Count);
        Assert.Equal("ala", distinct[0].Value);

        var searched = ResultOperations.DistinctCounts(Rows, 1, "BO");
        Assert.Single(searched);
        Assert.Equal("bob", searched[0].Value);
    }

    [Fact]
    public void Profile_ClassifiesAndSummarizes()
    {
        var profile = ResultOperations.ComputeProfile(Rows, 3);
        Assert.Equal(4, profile.TotalRows);
        Assert.False(profile.Sampled);

        var numbers = profile.Columns[0];
        Assert.Equal("number", numbers.Kind);
        Assert.Equal(3, numbers.Count);
        Assert.Equal(1, numbers.Nulls);
        Assert.Equal("1", numbers.Min);
        Assert.Equal("10", numbers.Max);

        Assert.Equal("boolean", profile.Columns[2].Kind);
        Assert.Equal("text", profile.Columns[1].Kind);
        Assert.Equal(2, profile.Columns[1].TopValues[0].Count);
    }

    [Fact]
    public void GroupPivotChart_ComputeShapes()
    {
        var groups = ResultOperations.GroupRows(Rows, [1]);
        Assert.Equal(3, groups.Count);
        Assert.Equal("bob", groups[0].KeyValues[0]);
        Assert.Equal(2, groups[1].Rows.Count);

        var pivot = ResultOperations.ComputePivot(Rows, [1], 0, 0, "sum", 200, 50);
        Assert.Equal(["(null)", "1", "10", "2"], pivot.PivotValues);
        Assert.Equal(3, pivot.Rows.Count);
        Assert.Equal("13", pivot.GrandTotal);
        Assert.False(pivot.TruncatedRows);

        var chart = ResultOperations.ComputeChart(Rows, "bar", 1, [0], "sum", 0);
        Assert.Equal(["cy", "bob", "ala"], chart.Categories);
        Assert.Equal(0, chart.Series[0].Column);
        Assert.Equal(10.0, chart.Series[0].Values[0]);

        var scatter = ResultOperations.ComputeChart(Rows, "scatter", 1, [0, 0], "sum", 0);
        Assert.Equal(3, scatter.Points.Count);
    }
}
