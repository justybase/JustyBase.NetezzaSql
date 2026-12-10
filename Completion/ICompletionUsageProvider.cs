namespace JustyBase.NetezzaSqlParser.Completion;

/// <summary>
/// Optional host-supplied usage signal for completion ranking. Returning a
/// higher value for an item breaks ties inside the same semantic priority and
/// match-quality tier; it never lifts an item above a higher-priority kind.
/// </summary>
public interface ICompletionUsageProvider
{
    /// <summary>Number of recorded uses for the item, or 0 when unknown.</summary>
    int GetUsageRank(CompletionKind kind, string label);
}
