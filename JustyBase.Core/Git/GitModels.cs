namespace JustyBase.Core.Git;

public enum GitChangeKind
{
    Modified,
    Added,
    Deleted,
    Renamed,
    Copied,
    Untracked,
    Ignored,
    Unmerged,
    Unknown
}

public sealed record GitCommandResult(
    bool Succeeded,
    int ExitCode,
    string StandardOutput,
    string StandardError)
{
    public string CombinedOutput =>
        string.IsNullOrWhiteSpace(StandardError)
            ? StandardOutput
            : string.IsNullOrWhiteSpace(StandardOutput)
                ? StandardError
                : StandardOutput + Environment.NewLine + StandardError;

    public static GitCommandResult Success(string stdout = "", string stderr = "") =>
        new(true, 0, stdout, stderr);

    public static GitCommandResult Failure(int exitCode, string stdout, string stderr) =>
        new(false, exitCode, stdout, stderr);
}

public sealed record GitFileStatus(
    string Path,
    string? OriginalPath,
    GitChangeKind Kind,
    bool IsStaged,
    bool IsUnstaged,
    string IndexStatus,
    string WorkTreeStatus)
{
    public string DisplayStatus
    {
        get
        {
            if (Kind == GitChangeKind.Untracked)
                return "?";
            if (IsStaged && !IsUnstaged)
                return IndexStatus.Trim();
            if (!IsStaged && IsUnstaged)
                return WorkTreeStatus.Trim();
            return $"{IndexStatus}{WorkTreeStatus}".Trim();
        }
    }
}

public sealed record GitCommitInfo(
    string Hash,
    string ShortHash,
    string Author,
    DateTimeOffset AuthorDate,
    string Subject)
{
    /// <summary>Parent commit hashes (empty for root commits).</summary>
    public IReadOnlyList<string> Parents { get; init; } = [];

    /// <summary>Raw <c>%d</c> decorations (trimmed), e.g. "HEAD -> main, origin/main, tag: v1.0".</summary>
    public string Decorations { get; init; } = string.Empty;

    /// <summary>Signature verification status from <c>%G?</c>.</summary>
    public GitSignatureStatus SignatureStatus { get; init; } = GitSignatureStatus.None;

    /// <summary>Author email (<c>%ae</c>); empty for legacy log lines without the field.</summary>
    public string Email { get; init; } = string.Empty;
}

/// <summary>Verification result of a commit signature (<c>git log --format=%G?</c>).</summary>
public enum GitSignatureStatus
{
    None,
    Good,
    GoodUnknownSigner,
    Bad,
    Expired,
    ExpiredKey,
    Revoked,
    CannotCheck,
    Unknown
}

public enum GitDecorationKind
{
    Head,
    Branch,
    RemoteBranch,
    Tag,
    Other
}

public sealed record GitDecorationItem(string Label, GitDecorationKind Kind);

/// <summary>One line of <c>git blame --porcelain</c> output.</summary>
public sealed record GitBlameLine(
    int LineNumber,
    int OriginalLineNumber,
    string CommitHash,
    string ShortHash,
    string Author,
    DateTimeOffset AuthorDate,
    string Summary,
    string Text,
    bool IsBoundary);

public sealed record GitBranchInfo(
    string Name,
    bool IsCurrent);

public sealed record GitRepoStatus(
    string RepoPath,
    string BranchName,
    bool IsDetached,
    IReadOnlyList<GitFileStatus> Files)
{
    /// <summary>Upstream tracking branch (e.g. <c>origin/main</c>), or null when unset.</summary>
    public string? Upstream { get; init; }

    /// <summary>Commits ahead of upstream.</summary>
    public int Ahead { get; init; }

    /// <summary>Commits behind upstream.</summary>
    public int Behind { get; init; }
}

public sealed record GitFileContents(
    string RelativePath,
    string Title,
    string OldText,
    string NewText);

public sealed record GitCommitFile(
    string Path,
    string? OriginalPath,
    string StatusCode);

public sealed record GitCommitTooltipInfo(
    string Body,
    int FilesChanged,
    int Insertions,
    int Deletions);

public sealed record GitUserIdentity(
    string? Name,
    string? Email,
    bool NameIsLocal,
    bool EmailIsLocal);

public enum GitResetMode
{
    Mixed,
    Hard,
    Soft
}

public sealed record GitStashInfo(
    string Ref,
    string Message);

/// <summary>One configured remote (<c>git remote -v</c>, fetch URL).</summary>
/// <param name="Name">Remote name.</param>
/// <param name="Url">Fetch URL.</param>
public sealed record GitRemoteInfo(string Name, string Url);
