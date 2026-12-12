namespace JustyBase.Core.Git;

public interface IGitService
{
    Task<bool> IsGitAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Walks <paramref name="path"/> and its parents looking for a <c>.git</c> directory or file.
    /// Returns the repository root, or null if none is found.
    /// </summary>
    string? DiscoverRepo(string path);

    Task<GitRepoStatus> GetStatusAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> StageAsync(string repoPath, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    /// <summary>Stages all tracked/untracked changes in the worktree (<c>git add -A</c>).</summary>
    Task<GitCommandResult> StageAllAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> UnstageAsync(string repoPath, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    Task<GitCommandResult> DiscardAsync(string repoPath, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    Task<GitCommandResult> DeleteUntrackedAsync(string repoPath, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    Task<GitCommandResult> CommitAsync(string repoPath, string message, CancellationToken cancellationToken = default);

    /// <summary>Amends HEAD with staged changes and/or a new message (<c>git commit --amend</c>).</summary>
    Task<GitCommandResult> AmendAsync(string repoPath, string? message, CancellationToken cancellationToken = default);

    /// <summary>Undoes the last commit, keeping its changes staged (<c>git reset --soft HEAD~1</c>).</summary>
    Task<GitCommandResult> UndoLastCommitAsync(string repoPath, CancellationToken cancellationToken = default);

    /// <summary>Resets a ref (commit, branch, HEAD) to a target (<c>git reset --mixed/--hard</c>).</summary>
    Task<GitCommandResult> ResetAsync(string repoPath, string target, GitResetMode mode, CancellationToken cancellationToken = default);

    /// <summary>Reverts a commit (<c>git revert --no-edit</c>).</summary>
    Task<GitCommandResult> RevertAsync(string repoPath, string commitHash, CancellationToken cancellationToken = default);

    Task<GitCommandResult> FetchAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> DeleteBranchAsync(string repoPath, string branchName, bool force, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GitStashInfo>> GetStashesAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> StashSaveAsync(string repoPath, string? message, bool includeUntracked, CancellationToken cancellationToken = default);

    Task<GitCommandResult> StashPopAsync(string repoPath, string stashRef, CancellationToken cancellationToken = default);

    Task<GitCommandResult> StashApplyAsync(string repoPath, string stashRef, CancellationToken cancellationToken = default);

    Task<GitCommandResult> StashDropAsync(string repoPath, string stashRef, CancellationToken cancellationToken = default);

    Task<GitCommandResult> PullAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> PushAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GitBranchInfo>> GetBranchesAsync(string repoPath, CancellationToken cancellationToken = default);

    Task<GitCommandResult> CreateBranchAsync(string repoPath, string branchName, bool checkout, CancellationToken cancellationToken = default, string? startPoint = null);

    Task<GitCommandResult> CheckoutAsync(string repoPath, string branchName, CancellationToken cancellationToken = default);

    Task<GitCommandResult> MergeAsync(string repoPath, string branchName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GitCommitInfo>> GetCommitsAsync(string repoPath, int maxCount = 50, CancellationToken cancellationToken = default, int skip = 0);

    Task<IReadOnlyList<GitCommitFile>> GetCommitFilesAsync(string repoPath, string commitHash, CancellationToken cancellationToken = default);

    /// <summary>Body + shortstat for commit hover tooltip.</summary>
    Task<GitCommitTooltipInfo> GetCommitTooltipAsync(string repoPath, string commitHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Upstream tracking branch name (e.g. origin/main), or null if unset.
    /// </summary>
    Task<string?> GetUpstreamBranchAsync(string repoPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads left/right text for a side-by-side diff of a file as changed in <paramref name="commitHash"/>
    /// (parent tree vs that commit).
    /// </summary>
    Task<GitFileContents> GetCommitFileContentsAsync(
        string repoPath,
        string commitHash,
        GitCommitFile file,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GitCommitInfo>> GetFileHistoryAsync(string repoPath, string filePath, int maxCount = 30, CancellationToken cancellationToken = default);

    /// <summary>
    /// Per-line attribution (<c>git blame --porcelain</c>) for a file at
    /// <paramref name="commitHash"/> (HEAD when null). Uncommitted lines carry the
    /// all-zero hash. Works for tracked files; untracked files blame empty.
    /// </summary>
    Task<IReadOnlyList<GitBlameLine>> GetBlameAsync(string repoPath, string filePath, string? commitHash = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads left/right text for a side-by-side diff of <paramref name="file"/>.
    /// </summary>
    Task<GitFileContents> GetFileContentsAsync(string repoPath, GitFileStatus file, CancellationToken cancellationToken = default);

    Task<GitCommandResult> AddToGitIgnoreAsync(string repoPath, string relativePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds a truncated status/diff summary for AI commit-message generation.
    /// Prefers staged (cached) changes; falls back to unstaged worktree diff.
    /// </summary>
    Task<string> GetWorkingTreeChangeSummaryAsync(string repoPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads effective <c>user.name</c> / <c>user.email</c> (local overrides global)
    /// and whether each value is set in the local repo config.
    /// </summary>
    Task<GitUserIdentity> GetUserIdentityAsync(string? repoPath, CancellationToken cancellationToken = default);

    /// <summary>Sets local (repo) <c>user.name</c> and/or <c>user.email</c>.</summary>
    Task<GitCommandResult> SetLocalUserIdentityAsync(
        string repoPath,
        string? name,
        string? email,
        CancellationToken cancellationToken = default);

    /// <summary>Configured remotes (fetch URLs), first occurrence per name.</summary>
    Task<IReadOnlyList<GitRemoteInfo>> GetRemotesAsync(string repoPath, CancellationToken cancellationToken = default);

    /// <summary>Fetches from a named remote (<c>git fetch &lt;remote&gt;</c>).</summary>
    Task<GitCommandResult> FetchRemoteAsync(string repoPath, string remote, CancellationToken cancellationToken = default);

    /// <summary>Pulls a branch from a named remote (<c>git pull &lt;remote&gt; &lt;branch&gt;</c>).</summary>
    Task<GitCommandResult> PullRemoteAsync(string repoPath, string remote, string branch, CancellationToken cancellationToken = default);

    /// <summary>Pushes a branch to a named remote, optionally setting upstream.</summary>
    Task<GitCommandResult> PushRemoteAsync(string repoPath, string remote, string branch, bool setUpstream, CancellationToken cancellationToken = default);

    /// <summary>Merges a branch, optionally fast-forward only.</summary>
    Task<GitCommandResult> MergeBranchAsync(string repoPath, string branchName, bool ffOnly, CancellationToken cancellationToken = default);

    /// <summary>Renames a branch (<c>git branch -m</c>).</summary>
    Task<GitCommandResult> RenameBranchAsync(string repoPath, string oldName, string newName, CancellationToken cancellationToken = default);

    /// <summary>Sets the upstream tracking branch for a local branch.</summary>
    Task<GitCommandResult> SetUpstreamAsync(string repoPath, string remote, string branch, CancellationToken cancellationToken = default);

    /// <summary>Raw unified diff text for one path (working tree or staged).</summary>
    Task<string> GetDiffAsync(string repoPath, string path, bool staged, CancellationToken cancellationToken = default);

    /// <summary>Raw patch text of one commit (<c>git show --format=</c>).</summary>
    Task<string> GetCommitDiffAsync(string repoPath, string commitHash, CancellationToken cancellationToken = default);

    /// <summary>File content at a revision (<c>git show rev:path</c>); null when not present.</summary>
    Task<string?> GetFileContentAsync(string repoPath, string rev, string path, CancellationToken cancellationToken = default);

    /// <summary>Applies a patch to the index and/or worktree (<c>git apply</c> with stdin).</summary>
    Task<GitCommandResult> ApplyPatchAsync(string repoPath, string patch, bool cached, bool reverse, CancellationToken cancellationToken = default);
}
