namespace JustyBase.Core.Git;

/// <summary>A connector between two lanes within one commit row.</summary>
/// <param name="FromLane">Lane the connector starts in.</param>
/// <param name="ToLane">Lane the connector ends in.</param>
public sealed record GitGraphEdge(int FromLane, int ToLane);

/// <summary>
/// Graph geometry for one commit row: its own lane, lanes passing straight through,
/// edges arriving from above (<see cref="IncomingEdges"/>, collapsing lanes curve into
/// the node) and edges leaving towards parents (<see cref="OutgoingEdges"/>).
/// </summary>
public sealed record GitGraphRow(
    int Lane,
    int LaneCount,
    IReadOnlyList<int> PassingLanes,
    IReadOnlyList<GitGraphEdge> IncomingEdges,
    IReadOnlyList<GitGraphEdge> OutgoingEdges,
    bool IsMerge);

/// <summary>
/// Pure lane assignment for a topological (parents after children) commit list, as
/// produced by <c>git log --topo-order</c>. Parents outside the list still occupy a
/// lane so edges leaving the bottom of the page render correctly.
/// </summary>
public static class GitGraphLayout
{
    public static IReadOnlyList<GitGraphRow> Compute(IReadOnlyList<GitCommitInfo> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);

        var lanes = new List<string?>();
        var rows = new List<GitGraphRow>(commits.Count);

        foreach (GitCommitInfo commit in commits)
        {
            var incoming = new List<int>();
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == commit.Hash)
                {
                    incoming.Add(i);
                }
            }

            int primary = incoming.Count > 0 ? incoming[0] : FirstFreeLane(lanes, commit.Hash);

            var incomingEdges = new List<GitGraphEdge>();
            var passing = new List<int>();
            for (int i = 0; i < lanes.Count; i++)
            {
                if (i == primary)
                {
                    continue;
                }

                if (incoming.Contains(i))
                {
                    incomingEdges.Add(new GitGraphEdge(i, primary));
                    lanes[i] = null;
                }
                else if (lanes[i] is not null)
                {
                    passing.Add(i);
                }
            }

            var outgoing = new List<GitGraphEdge>();
            var assignedParents = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyList<string> parents = commit.Parents;
            for (int p = 0; p < parents.Count; p++)
            {
                string parent = parents[p];
                if (!assignedParents.Add(parent))
                {
                    continue;
                }
                int existing = lanes.IndexOf(parent);
                int target;
                if (existing >= 0 && existing != primary)
                {
                    target = existing;
                    if (p == 0)
                    {
                        // First parent already expected in another lane: this lane ends here.
                        lanes[primary] = null;
                    }
                }
                else if (p == 0)
                {
                    lanes[primary] = parent;
                    target = primary;
                }
                else
                {
                    target = FirstFreeLane(lanes, parent, except: primary);
                    lanes[target] = parent;
                }

                if (outgoing.All(edge => edge.ToLane != target))
                {
                    outgoing.Add(new GitGraphEdge(primary, target));
                }
            }

            if (parents.Count == 0)
            {
                lanes[primary] = null;
            }

            int laneCount = Math.Max(primary + 1, lanes.Count);
            foreach (int lane in passing)
            {
                laneCount = Math.Max(laneCount, lane + 1);
            }

            foreach (GitGraphEdge edge in incomingEdges)
            {
                laneCount = Math.Max(laneCount, edge.FromLane + 1);
            }

            foreach (GitGraphEdge edge in outgoing)
            {
                laneCount = Math.Max(laneCount, edge.ToLane + 1);
            }

            TrimTrailingFreeLanes(lanes);
            rows.Add(new GitGraphRow(
                Lane: primary,
                LaneCount: laneCount,
                PassingLanes: passing,
                IncomingEdges: incomingEdges,
                OutgoingEdges: outgoing,
                IsMerge: parents.Count > 1));
        }

        return rows;
    }

    private static int FirstFreeLane(List<string?> lanes, string hash, int except = -1)
    {
        for (int i = 0; i < lanes.Count; i++)
        {
            if (i != except && lanes[i] is null)
            {
                lanes[i] = hash;
                return i;
            }
        }

        lanes.Add(hash);
        return lanes.Count - 1;
    }

    private static void TrimTrailingFreeLanes(List<string?> lanes)
    {
        for (int i = lanes.Count - 1; i >= 0 && lanes[i] is null; i--)
        {
            lanes.RemoveAt(i);
        }
    }
}
