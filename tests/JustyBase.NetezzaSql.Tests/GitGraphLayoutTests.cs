using JustyBase.Core.Git;

namespace JustyBase.NetezzaSql.Tests;

public sealed class GitGraphLayoutTests
{
    private static GitCommitInfo Commit(string hash, params string[] parents) => new(
        Hash: hash,
        ShortHash: hash,
        Author: "Alice",
        AuthorDate: DateTimeOffset.UnixEpoch,
        Subject: hash)
    {
        Parents = parents,
    };

    [Fact]
    public void Compute_linear_history_uses_single_lane()
    {
        IReadOnlyList<GitGraphRow> rows = GitGraphLayout.Compute(
        [
            Commit("C", "B"),
            Commit("B", "A"),
            Commit("A"),
        ]);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(0, row.Lane));
        Assert.All(rows, row => Assert.Equal(1, row.LaneCount));
        Assert.All(rows, row => Assert.Empty(row.PassingLanes));
        Assert.All(rows, row => Assert.Empty(row.IncomingEdges));
        Assert.Equal([new GitGraphEdge(0, 0)], rows[0].OutgoingEdges);
        Assert.Equal([new GitGraphEdge(0, 0)], rows[1].OutgoingEdges);
        Assert.Empty(rows[2].OutgoingEdges);
        Assert.All(rows, row => Assert.False(row.IsMerge));
    }

    [Fact]
    public void Compute_merge_opens_second_lane_and_rejoins()
    {
        // Topo order: M -> A (main) and B (side), both parents of BASE.
        IReadOnlyList<GitGraphRow> rows = GitGraphLayout.Compute(
        [
            Commit("M", "A", "B"),
            Commit("A", "BASE"),
            Commit("B", "BASE"),
            Commit("BASE"),
        ]);

        GitGraphRow merge = rows[0];
        Assert.Equal(0, merge.Lane);
        Assert.Equal(2, merge.LaneCount);
        Assert.True(merge.IsMerge);
        Assert.Equal([new GitGraphEdge(0, 0), new GitGraphEdge(0, 1)], merge.OutgoingEdges);

        GitGraphRow main = rows[1];
        Assert.Equal(0, main.Lane);
        Assert.Equal([1], main.PassingLanes);
        Assert.Equal([new GitGraphEdge(0, 0)], main.OutgoingEdges);

        GitGraphRow side = rows[2];
        Assert.Equal(1, side.Lane);
        Assert.Equal([new GitGraphEdge(1, 0)], side.OutgoingEdges);
        Assert.Empty(side.IncomingEdges);
        Assert.False(side.IsMerge);

        GitGraphRow baseRow = rows[3];
        Assert.Equal(0, baseRow.Lane);
        Assert.Empty(baseRow.OutgoingEdges);
    }

    [Fact]
    public void Compute_parent_outside_page_keeps_edge_down()
    {
        IReadOnlyList<GitGraphRow> rows = GitGraphLayout.Compute(
        [
            Commit("B", "A"),
            Commit("A", "OUTSIDE"),
        ]);

        Assert.Equal([new GitGraphEdge(0, 0)], rows[1].OutgoingEdges);
        Assert.Equal(0, rows[1].Lane);
    }

    [Fact]
    public void Compute_empty_input_returns_empty()
    {
        Assert.Empty(GitGraphLayout.Compute([]));
    }
}
