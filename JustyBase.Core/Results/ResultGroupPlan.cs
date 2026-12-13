namespace JustyBase.Core.Results;

/// <summary>One top-level group found by <see cref="ResultGroupPlan"/>.</summary>
/// <param name="KeyValues">Group key of every level, taken from the group's first row.</param>
/// <param name="StartRow">Index of the group's first row in the ordered rows.</param>
/// <param name="Count">Number of rows in the group.</param>
/// <param name="HeadersPerLevel">Group headers this group opens on each level (the full chain at its first row, deeper changes inside the group).</param>
public sealed record ResultGroupBoundary(
    IReadOnlyList<object?> KeyValues,
    int StartRow,
    int Count,
    IReadOnlyList<int> HeadersPerLevel);

/// <summary>
/// Outcome of <see cref="ResultGroupPlan.Compute{T}"/>: the ordered rows, every top-level
/// group boundary, the row window that fits the group budget, and how many grouping
/// levels fit the header budget.
/// </summary>
/// <param name="OrderedRows">Rows in grouping order (the input list, not copied).</param>
/// <param name="Groups">Every top-level group of the result, in view order.</param>
/// <param name="AppliedLevelCount">Prefix of the requested levels that fits the header budget (level 0 is always kept).</param>
/// <param name="VisibleGroups">Top-level groups inside the row window.</param>
/// <param name="WindowRows">Rows handed to the view; always cuts on a top-level group boundary.</param>
/// <param name="VisibleHeadersPerLevel">Headers opened by the visible groups, per requested level.</param>
/// <param name="ChangedLevels">Per row: the first level whose key differs from the previous row (0 for the first row).</param>
public sealed record ResultGroupPlanComputation<T>(
    IReadOnlyList<T> OrderedRows,
    IReadOnlyList<ResultGroupBoundary> Groups,
    int AppliedLevelCount,
    int VisibleGroups,
    int WindowRows,
    IReadOnlyList<int> VisibleHeadersPerLevel,
    IReadOnlyList<int> ChangedLevels);

/// <summary>
/// Pure grouping-plan computation shared by the hosts: ordering rows by group keys,
/// scanning top-level group boundaries, cutting a bounded row window, and fitting the
/// requested levels into a header budget. Hosts supply only key selectors, an ordering
/// comparer per level and a key-equality comparer; rendering/virtualization stays local.
/// <para>
/// Semantics (kept identical to the Avalonia grid's long-standing behavior):
/// the row window is decided by the top-level group budget alone and always cuts on a
/// top-level boundary; when nesting the requested levels would exceed the header budget,
/// the deepest levels are dropped instead of top-level groups (hiding a whole group
/// would look like lost data); the scan always covers the whole result so totals stay real.
/// </para>
/// </summary>
public static class ResultGroupPlan
{
    /// <summary>Default cap on top-level groups handed to a view.</summary>
    public const int DefaultGroupLimit = 5_000;

    /// <summary>Default cap on group headers handed to a view across all levels.</summary>
    public const int DefaultHeaderLimit = 250_000;

    /// <summary>
    /// Orders rows by the grouping keys level by level (each level with its own comparer),
    /// then by <paramref name="innermostComparer"/> when supplied. Equal keys stay adjacent
    /// because each level comparer is expected to be a total order consistent with the
    /// key equality used by <see cref="Compute{T}"/>.
    /// </summary>
    public static List<T> OrderRows<T>(
        IReadOnlyList<T> rows,
        IReadOnlyList<Func<T, object?>> levelKeys,
        IReadOnlyList<IComparer<object?>> levelComparers,
        IComparer<T>? innermostComparer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(levelKeys);
        ArgumentNullException.ThrowIfNull(levelComparers);
        if (levelComparers.Count != levelKeys.Count)
        {
            throw new ArgumentException("A comparer is required for every grouping level.", nameof(levelComparers));
        }

        List<T> source = rows as List<T> ?? rows.ToList();
        if (levelKeys.Count == 0)
        {
            return source;
        }

        IOrderedEnumerable<T>? ordered = null;
        for (int level = 0; level < levelKeys.Count; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ordered = ordered is null
                ? source.OrderBy(levelKeys[level], levelComparers[level])
                : ordered.ThenBy(levelKeys[level], levelComparers[level]);
        }

        if (innermostComparer is not null)
        {
            ordered = ordered!.ThenBy(static row => row, innermostComparer);
        }

        return ordered!.ToList();
    }

    /// <summary>
    /// Computes the full plan over rows already ordered by every grouping level:
    /// top-level boundaries, the group-budget window, and the header-budget level prefix.
    /// </summary>
    /// <param name="orderedRows">Rows ordered by all requested levels.</param>
    /// <param name="levelKeys">Key selector per level, outermost first.</param>
    /// <param name="equality">Key equality; defaults to <see cref="EqualityComparer{T}.Default"/> semantics (<c>object.Equals</c>).</param>
    /// <param name="groupLimit">Maximum top-level groups in the window; zero/negative means no limit.</param>
    /// <param name="headerLimit">Maximum group headers across levels; zero/negative means no limit.</param>
    /// <param name="cancellationToken">Checked while scanning; a cancelled computation never returns a plan.</param>
    public static ResultGroupPlanComputation<T> Compute<T>(
        IReadOnlyList<T> orderedRows,
        IReadOnlyList<Func<T, object?>> levelKeys,
        IEqualityComparer<object?>? equality = null,
        int groupLimit = DefaultGroupLimit,
        int headerLimit = DefaultHeaderLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderedRows);
        ArgumentNullException.ThrowIfNull(levelKeys);

        if (levelKeys.Count == 0)
        {
            return new ResultGroupPlanComputation<T>(
                orderedRows, [], 0, 0, orderedRows.Count, [], new int[orderedRows.Count]);
        }

        var scan = Scan(orderedRows, levelKeys, equality, cancellationToken);

        // The window closes before the first top-level group that would exceed the group
        // budget; a group's header count is only known once the group is complete, which
        // the scan has already accounted for per group.
        int visibleGroups = 0;
        int windowRows = orderedRows.Count;
        var visibleHeadersPerLevel = new int[levelKeys.Count];
        var windowOpen = true;
        foreach (var group in scan.Groups)
        {
            if (!windowOpen) break;
            if (groupLimit > 0 && visibleGroups + 1 > groupLimit)
            {
                windowOpen = false;
                windowRows = group.StartRow;
                break;
            }

            visibleGroups++;
            for (int level = 0; level < levelKeys.Count; level++)
            {
                visibleHeadersPerLevel[level] += group.HeadersPerLevel[level];
            }
        }

        int appliedLevels = TrimLevels(levelKeys.Count, visibleHeadersPerLevel, headerLimit);

        return new ResultGroupPlanComputation<T>(
            orderedRows,
            scan.Groups,
            appliedLevels,
            visibleGroups,
            windowRows,
            visibleHeadersPerLevel,
            scan.ChangedLevels);
    }

    /// <summary>
    /// Per-row first-changed level over rows ordered by the grouping keys: entry <c>i</c> is
    /// the first level whose key differs from row <c>i-1</c> (0 for the first row, and 0
    /// whenever a new top-level group starts). Feeds index/tree builders that walk the rows
    /// once (e.g. the Avalonia virtual grouping index) without duplicating the walk.
    /// </summary>
    public static int[] ComputeChangedLevels<T>(
        IReadOnlyList<T> orderedRows,
        IReadOnlyList<Func<T, object?>> levelKeys,
        IEqualityComparer<object?>? equality = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderedRows);
        ArgumentNullException.ThrowIfNull(levelKeys);
        if (levelKeys.Count == 0)
        {
            return new int[orderedRows.Count];
        }

        return Scan(orderedRows, levelKeys, equality, cancellationToken).ChangedLevels;
    }

    /// <summary>
    /// Longest prefix of <paramref name="levelCount"/> levels whose visible headers fit
    /// <paramref name="headerLimit"/>. Level 0 is always kept: a grouping with no headers
    /// at all is not a grouping.
    /// </summary>
    public static int TrimLevels(int levelCount, IReadOnlyList<int> visibleHeadersPerLevel, int headerLimit)
    {
        ArgumentNullException.ThrowIfNull(visibleHeadersPerLevel);
        if (levelCount <= 0)
        {
            return 0;
        }

        if (headerLimit <= 0 || levelCount <= 1)
        {
            return levelCount;
        }

        int kept = 0;
        int total = 0;
        while (kept < levelCount)
        {
            int next = total + visibleHeadersPerLevel[kept];
            if (kept > 0 && next > headerLimit)
            {
                break;
            }

            total = next;
            kept++;
        }

        return kept;
    }

    private sealed record ScanResult(List<ResultGroupBoundary> Groups, int[] ChangedLevels);

    /// <summary>
    /// Single walk over the ordered rows recording, per top-level group, its keys, start,
    /// row count and per-level header counts. Because rows are ordered by every level, the
    /// first level whose key differs is where a new group chain starts.
    /// </summary>
    private static ScanResult Scan<T>(
        IReadOnlyList<T> orderedRows,
        IReadOnlyList<Func<T, object?>> levelKeys,
        IEqualityComparer<object?>? equality,
        CancellationToken cancellationToken)
    {
        var eq = equality ?? EqualityComparer<object?>.Default;
        int levels = levelKeys.Count;
        int count = orderedRows.Count;

        var groups = new List<ResultGroupBoundary>();
        var changedLevels = new int[count];
        var headers = new int[levels];
        var previousKeys = new object?[levels];
        var rowKeys = new object?[levels];
        object?[]? groupKeys = null;
        int groupStart = 0;
        bool hasPrevious = false;

        for (int i = 0; i < count; i++)
        {
            if ((i & 0x3FF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            T row = orderedRows[i];
            for (int level = 0; level < levels; level++)
            {
                rowKeys[level] = levelKeys[level](row);
            }

            int firstChanged = 0;
            if (hasPrevious)
            {
                while (firstChanged < levels && eq.Equals(previousKeys[firstChanged], rowKeys[firstChanged]))
                {
                    firstChanged++;
                }
            }

            changedLevels[i] = firstChanged;

            bool startsTopLevelGroup = !hasPrevious || firstChanged == 0;
            if (startsTopLevelGroup)
            {
                if (hasPrevious)
                {
                    groups.Add(new ResultGroupBoundary(groupKeys!, groupStart, i - groupStart, (int[])headers.Clone()));
                }

                groupStart = i;
                groupKeys = (object?[])rowKeys.Clone();
                Array.Clear(headers);
            }

            // A new top level always opens a full chain of headers (one per level); a change
            // deeper inside a top-level group opens only the levels below it.
            if (firstChanged < levels)
            {
                for (int level = firstChanged; level < levels; level++)
                {
                    headers[level]++;
                    previousKeys[level] = rowKeys[level];
                }
            }

            hasPrevious = true;
        }

        if (hasPrevious)
        {
            groups.Add(new ResultGroupBoundary(groupKeys!, groupStart, count - groupStart, (int[])headers.Clone()));
        }

        return new ScanResult(groups, changedLevels);
    }
}
