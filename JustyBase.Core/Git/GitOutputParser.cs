using System.Globalization;

namespace JustyBase.Core.Git;

/// <summary>Parses porcelain status and custom log formats from system git output.</summary>
public static class GitOutputParser
{
    public const string LogFormat = "%H%x09%h%x09%P%x09%an%x09%ae%x09%aI%x09%d%x09%G?%x09%s";

    public static IReadOnlyList<GitFileStatus> ParsePorcelainStatus(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var results = new List<GitFileStatus>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 3 || line.StartsWith("## ", StringComparison.Ordinal))
                continue;

            char x = line[0];
            char y = line[1];
            string remainder = line.Length > 3 ? line[3..] : string.Empty;

            if (x == '?' && y == '?')
            {
                results.Add(new GitFileStatus(
                    Path: NormalizePath(remainder),
                    OriginalPath: null,
                    Kind: GitChangeKind.Untracked,
                    IsStaged: false,
                    IsUnstaged: true,
                    IndexStatus: "?",
                    WorkTreeStatus: "?"));
                continue;
            }

            if (x == '!' && y == '!')
            {
                results.Add(new GitFileStatus(
                    Path: NormalizePath(remainder),
                    OriginalPath: null,
                    Kind: GitChangeKind.Ignored,
                    IsStaged: false,
                    IsUnstaged: false,
                    IndexStatus: "!",
                    WorkTreeStatus: "!"));
                continue;
            }

            string? originalPath = null;
            string path = remainder;
            int arrow = remainder.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0)
            {
                originalPath = NormalizePath(remainder[..arrow]);
                path = NormalizePath(remainder[(arrow + 4)..]);
            }
            else
            {
                path = NormalizePath(path);
            }

            bool isStaged = x is not ' ' and not '?';
            bool isUnstaged = y is not ' ' and not '?';
            GitChangeKind kind = MapKind(x, y);

            results.Add(new GitFileStatus(
                Path: path,
                OriginalPath: originalPath,
                Kind: kind,
                IsStaged: isStaged,
                IsUnstaged: isUnstaged || (x == ' ' && y != ' '),
                IndexStatus: x == ' ' ? string.Empty : x.ToString(),
                WorkTreeStatus: y == ' ' ? string.Empty : y.ToString()));
        }

        return results;
    }

    public static IReadOnlyList<GitCommitFile> ParseNameStatus(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var results = new List<GitCommitFile>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('\t');
            if (parts.Length < 2)
                continue;

            string status = parts[0].Trim();
            if (status.Length == 0)
                continue;

            if ((status[0] is 'R' or 'C') && parts.Length >= 3)
            {
                results.Add(new GitCommitFile(
                    Path: NormalizePath(parts[2]),
                    OriginalPath: NormalizePath(parts[1]),
                    StatusCode: status));
            }
            else
            {
                results.Add(new GitCommitFile(
                    Path: NormalizePath(parts[1]),
                    OriginalPath: null,
                    StatusCode: status.Length > 0 ? status[..1] : status));
            }
        }

        return results;
    }

    public static IReadOnlyList<GitCommitInfo> ParseLog(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var results = new List<GitCommitInfo>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('\t');
            if (parts.Length < 5)
                continue;

            // Current format: %H %h %P %an %ae %aI %d %G? %s. The legacy 5-field format
            // (%H %h %an %aI %s) is still accepted for robustness.
            bool legacy = parts.Length == 5;
            if (!legacy && parts.Length < 9)
                continue;
            string parentsField = legacy ? string.Empty : parts[2];
            string author = legacy ? parts[2] : parts[3];
            string email = legacy ? string.Empty : parts[4];
            string dateField = legacy ? parts[3] : parts[5];
            string decorations = legacy ? string.Empty : parts[6].Trim();
            GitSignatureStatus signature = legacy || parts[7].Length == 0
                ? GitSignatureStatus.None
                : MapSignatureStatus(parts[7][0]);
            string subject = legacy
                ? parts[4]
                : string.Join('\t', parts.Skip(8));

            if (!DateTimeOffset.TryParse(dateField, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset date))
                date = DateTimeOffset.MinValue;

            results.Add(new GitCommitInfo(
                Hash: parts[0],
                ShortHash: parts[1],
                Author: author,
                AuthorDate: date,
                Subject: subject)
            {
                Parents = parentsField.Length == 0
                    ? []
                    : parentsField.Split(' ', StringSplitOptions.RemoveEmptyEntries),
                Decorations = decorations,
                SignatureStatus = signature,
                Email = email,
            });
        }

        return results;
    }

    /// <summary>Maps the <c>%G?</c> verification letter to a <see cref="GitSignatureStatus"/>.</summary>
    public static GitSignatureStatus MapSignatureStatus(char code) => code switch
    {
        'G' => GitSignatureStatus.Good,
        'U' => GitSignatureStatus.GoodUnknownSigner,
        'B' => GitSignatureStatus.Bad,
        'X' => GitSignatureStatus.Expired,
        'Y' => GitSignatureStatus.ExpiredKey,
        'R' => GitSignatureStatus.Revoked,
        'E' => GitSignatureStatus.CannotCheck,
        'N' => GitSignatureStatus.None,
        _ => GitSignatureStatus.Unknown,
    };

    /// <summary>Parses a raw <c>%d</c> decoration list such as "(HEAD -> main, origin/main, tag: v1.0)".</summary>
    public static IReadOnlyList<GitDecorationItem> ParseDecorations(string? decorations)
    {
        string trimmed = (decorations ?? string.Empty).Trim().TrimStart('(').TrimEnd(')');
        if (trimmed.Length == 0)
            return [];

        var results = new List<GitDecorationItem>();
        foreach (string rawPart in trimmed.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            string part = rawPart.Trim();
            if (part.StartsWith("HEAD -> ", StringComparison.Ordinal))
            {
                results.Add(new GitDecorationItem(part["HEAD -> ".Length..], GitDecorationKind.Head));
            }
            else if (part == "HEAD")
            {
                results.Add(new GitDecorationItem(part, GitDecorationKind.Head));
            }
            else if (part.StartsWith("tag: ", StringComparison.Ordinal))
            {
                results.Add(new GitDecorationItem(part["tag: ".Length..], GitDecorationKind.Tag));
            }
            else if (part.Contains('/'))
            {
                results.Add(new GitDecorationItem(part, GitDecorationKind.RemoteBranch));
            }
            else if (part.Length > 0)
            {
                results.Add(new GitDecorationItem(part, GitDecorationKind.Branch));
            }
        }

        return results;
    }

    /// <summary>Parses <c>git blame --porcelain</c> output into per-line attribution.</summary>
    public static IReadOnlyList<GitBlameLine> ParseBlame(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var results = new List<GitBlameLine>();
        var metadata = new Dictionary<string, (string Author, long Time, string Tz, string Summary, bool Boundary)>(StringComparer.Ordinal);
        string hash = string.Empty;
        int originalLine = 0;
        int finalLine = 0;
        string author = string.Empty;
        long authorTime = 0;
        string authorTz = string.Empty;
        string summary = string.Empty;
        bool boundary = false;

        void RememberMetadata()
        {
            if (hash.Length > 0)
            {
                metadata[hash] = (author, authorTime, authorTz, summary, boundary);
            }
        }

        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length > 0 && line[0] == '\t')
            {
                results.Add(new GitBlameLine(
                    LineNumber: finalLine,
                    OriginalLineNumber: originalLine,
                    CommitHash: hash,
                    ShortHash: hash.Length >= 7 ? hash[..7] : hash,
                    Author: author,
                    AuthorDate: ParseBlameDate(authorTime, authorTz),
                    Summary: summary,
                    Text: line[1..],
                    IsBoundary: boundary));
                continue;
            }

            if (TryParseBlameHeader(line, out string parsedHash, out int parsedOriginal, out int parsedFinal))
            {
                hash = parsedHash;
                originalLine = parsedOriginal;
                finalLine = parsedFinal;
                // Commit metadata is emitted once per commit, not for every continuation
                // group of the same commit; restore it instead of showing blank authors.
                if (metadata.TryGetValue(hash, out var cached))
                {
                    author = cached.Author;
                    authorTime = cached.Time;
                    authorTz = cached.Tz;
                    summary = cached.Summary;
                    boundary = cached.Boundary;
                }
                else
                {
                    author = string.Empty;
                    authorTime = 0;
                    authorTz = string.Empty;
                    summary = string.Empty;
                    boundary = false;
                }

                continue;
            }

            if (line.StartsWith("author ", StringComparison.Ordinal))
            {
                author = line["author ".Length..];
                RememberMetadata();
            }
            else if (line.StartsWith("author-time ", StringComparison.Ordinal))
            {
                long.TryParse(line["author-time ".Length..], out authorTime);
                RememberMetadata();
            }
            else if (line.StartsWith("author-tz ", StringComparison.Ordinal))
            {
                authorTz = line["author-tz ".Length..];
                RememberMetadata();
            }
            else if (line.StartsWith("summary ", StringComparison.Ordinal))
            {
                summary = line["summary ".Length..];
                RememberMetadata();
            }
            else if (line == "boundary")
            {
                boundary = true;
                RememberMetadata();
            }
        }

        return results;
    }

    private static bool TryParseBlameHeader(string line, out string hash, out int originalLine, out int finalLine)
    {
        hash = string.Empty;
        originalLine = 0;
        finalLine = 0;

        string[] parts = line.Split(' ');
        // The first group of a commit carries a 4th field (line count); continuation
        // groups inside the same commit repeat only "<sha> <original> <final>".
        if (parts.Length is not (3 or 4) || parts[0].Length == 0 || !parts[0].All(Uri.IsHexDigit))
        {
            return false;
        }

        if (!int.TryParse(parts[1], out originalLine) || !int.TryParse(parts[2], out finalLine))
        {
            return false;
        }

        hash = parts[0];
        return true;
    }

    private static DateTimeOffset ParseBlameDate(long unixSeconds, string tz)
    {
        TimeSpan offset = TimeSpan.Zero;
        if (tz.Length == 5 && int.TryParse(tz[1..3], out int hours) && int.TryParse(tz[3..5], out int minutes))
        {
            var magnitude = new TimeSpan(hours, minutes, 0);
            offset = tz[0] == '-' ? -magnitude : magnitude;
        }

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToOffset(offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    public static IReadOnlyList<GitBranchInfo> ParseBranches(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var results = new List<GitBranchInfo>();
        using var reader = new StringReader(output);
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            bool isCurrent = trimmed.StartsWith('*');
            string name = isCurrent ? trimmed[1..].Trim() : trimmed;
            if (name.StartsWith("(HEAD detached", StringComparison.Ordinal))
                name = "HEAD";

            results.Add(new GitBranchInfo(name, isCurrent));
        }

        return results;
    }

    public static string FormatRelativeDate(DateTimeOffset date, DateTimeOffset? now = null)
    {
        if (date == DateTimeOffset.MinValue)
            return string.Empty;

        DateTimeOffset reference = now ?? DateTimeOffset.Now;
        TimeSpan delta = reference - date;
        if (delta < TimeSpan.Zero)
            delta = TimeSpan.Zero;

        if (delta.TotalMinutes < 1)
            return "now";
        if (delta.TotalMinutes < 60)
            return $"{(int)delta.TotalMinutes}m";
        if (delta.TotalHours < 24)
            return $"{(int)delta.TotalHours}h";
        if (delta.TotalDays < 14)
            return $"{(int)delta.TotalDays}d";
        if (delta.TotalDays < 60)
            return $"{(int)(delta.TotalDays / 7)} wks";
        if (delta.TotalDays < 365)
            return $"{(int)(delta.TotalDays / 30)} mo";
        return $"{(int)(delta.TotalDays / 365)} yr";
    }

    /// <summary>Human-readable relative time for tooltips, e.g. "13 hours ago".</summary>
    public static string FormatRelativeDateLong(DateTimeOffset date, DateTimeOffset? now = null)
    {
        if (date == DateTimeOffset.MinValue)
            return string.Empty;

        DateTimeOffset reference = now ?? DateTimeOffset.Now;
        TimeSpan delta = reference - date;
        if (delta < TimeSpan.Zero)
            delta = TimeSpan.Zero;

        if (delta.TotalSeconds < 45)
            return "just now";
        if (delta.TotalMinutes < 1)
            return "1 minute ago";
        if (delta.TotalMinutes < 60)
        {
            int m = (int)delta.TotalMinutes;
            return m == 1 ? "1 minute ago" : $"{m} minutes ago";
        }

        if (delta.TotalHours < 24)
        {
            int h = (int)delta.TotalHours;
            return h == 1 ? "1 hour ago" : $"{h} hours ago";
        }

        if (delta.TotalDays < 30)
        {
            int d = (int)delta.TotalDays;
            return d == 1 ? "1 day ago" : $"{d} days ago";
        }

        if (delta.TotalDays < 365)
        {
            int mo = Math.Max(1, (int)(delta.TotalDays / 30));
            return mo == 1 ? "1 month ago" : $"{mo} months ago";
        }

        int y = Math.Max(1, (int)(delta.TotalDays / 365));
        return y == 1 ? "1 year ago" : $"{y} years ago";
    }

    public static GitCommitTooltipInfo ParseCommitTooltip(string bodyOutput, string shortstatOutput)
    {
        string body = (bodyOutput ?? string.Empty).Trim();
        int files = 0, insertions = 0, deletions = 0;

        if (!string.IsNullOrWhiteSpace(shortstatOutput))
        {
            foreach (string raw in shortstatOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!raw.Contains("changed", StringComparison.OrdinalIgnoreCase))
                    continue;

                files = MatchInt(raw, @"(\d+)\s+files?\s+changed");
                insertions = MatchInt(raw, @"(\d+)\s+insertions?\(\+\)");
                deletions = MatchInt(raw, @"(\d+)\s+deletions?\(-\)");
                break;
            }
        }

        return new GitCommitTooltipInfo(body, files, insertions, deletions);
    }

    private static int MatchInt(string text, string pattern)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out int value) ? value : 0;
    }

    private static GitChangeKind MapKind(char x, char y)
    {
        char code = y != ' ' ? y : x;
        return code switch
        {
            'M' => GitChangeKind.Modified,
            'A' => GitChangeKind.Added,
            'D' => GitChangeKind.Deleted,
            'R' => GitChangeKind.Renamed,
            'C' => GitChangeKind.Copied,
            'U' => GitChangeKind.Unmerged,
            _ => GitChangeKind.Unknown
        };
    }

    private static string NormalizePath(string path) =>
        path.Trim().Trim('"').Replace('\\', '/');
}
