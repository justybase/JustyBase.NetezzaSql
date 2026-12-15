using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace JustyBase.DriverIpc;

/// <summary>One installable driver extension (catalog entry).</summary>
public sealed record DatabaseExtensionEntry(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> EngineKinds,
    string Version,
    string SidecarBaseName,
    IReadOnlyDictionary<string, string>? PackageSha256ByRid);

/// <summary>Installed state of one extension.</summary>
public sealed record DatabaseExtensionState(
    string Id,
    bool Installed,
    string? ExePath,
    string? Version);

/// <summary>
/// The built-in catalog of installable driver extensions. Packages are
/// published as GitHub release assets of the libraries repository
/// (<c>extensions-v&lt;version&gt;</c> tag); entries without a published
/// package report a null URL and the UI explains the situation instead of
/// failing. Heavy native/multimegabyte drivers (DuckDB, Oracle later) are
/// delivered this way instead of being linked into the host installers.
/// </summary>
public static class DatabaseExtensionCatalog
{
    /// <summary>Catalog version; also the release tag infix for package URLs.</summary>
    public const string CatalogVersion = "0.9.0";

    private const string ReleaseBaseUrl =
        "https://github.com/justybase/JustyBase.NetezzaSql/releases/download/v" + CatalogVersion + "/";

    /// <summary>All catalog entries (MySQL and DuckDB available; Oracle planned).</summary>
    public static IReadOnlyList<DatabaseExtensionEntry> Entries { get; } =
    [
        new("mysql", "MySQL", "MySQL 8 driver host (MySqlConnector) — runs out-of-process, installed on demand.",
            ["mysql"], CatalogVersion, "justybase-driver-host-mysql",
            new Dictionary<string, string> { ["win-x64"] = "59ee454bfdce3c0c660b642b4a55e4985d1b90ad29d93f3c994aa15c6f333fd1" }),
        new("duckdb", "DuckDB", "DuckDB driver host (DuckDB.NET + native engine) — about 40 MB, installed on demand.",
            ["duckdb"], CatalogVersion, "justybase-driver-host-duckdb",
            new Dictionary<string, string> { ["win-x64"] = "a5bae462e32bcaba59a2d5ad977fc32608b3d49fe6302014528a1d37b9e6aeeb" }),
        new("oracle", "Oracle", "Oracle driver host (ODP.NET) — runs out-of-process, installed on demand.",
            ["oracle"], CatalogVersion, "justybase-driver-host-oracle",
            new Dictionary<string, string> { ["win-x64"] = "980ef63461271aa220b33db1ad6374c0f598107cec6e81dd3d35fe92ef8bf9ea" }),
    ];

    /// <summary>Finds an entry by id (case-insensitive), or null.</summary>
    public static DatabaseExtensionEntry? Get(string id) =>
        Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Current runtime identifier used in package file names (win-x64, linux-x64, osx-arm64, ...).</summary>
    public static string CurrentRid =>
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") +
        "-" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    /// <summary>Sidecar executable file name for the current OS.</summary>
    public static string ExeFileName(DatabaseExtensionEntry entry) =>
        OperatingSystem.IsWindows() ? entry.SidecarBaseName + ".exe" : entry.SidecarBaseName;

    /// <summary>Package (zip) file name for an entry on the current RID.</summary>
    public static string PackageFileName(DatabaseExtensionEntry entry) =>
        $"JustyBase-{Pascal(entry.Id)}Extension-{entry.Version}-{CurrentRid}.zip";

    /// <summary>Download URL of the entry package, or null when not published for this RID.</summary>
    public static string? PackageUrl(DatabaseExtensionEntry entry) =>
        entry.Id is "mysql" or "duckdb" or "oracle"
            ? ReleaseBaseUrl + PackageFileName(entry)
            : null;

    private static string Pascal(string id) => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..];
}

/// <summary>
/// Resolves and installs driver extensions under a host-owned root:
/// <c>&lt;root&gt;/&lt;engine-id&gt;/&lt;sidecar-exe&gt;</c> (+ native payloads shipped
/// next to the exe). Installation downloads the catalog zip, verifies its
/// SHA-256 when the catalog pins one, extracts atomically-ish (temp dir,
/// then swap) and marks executables on Unix.
/// </summary>
public sealed class DatabaseExtensionService(string extensionsRoot)
{
    private readonly string _root = extensionsRoot;

    /// <summary>Extensions root directory.</summary>
    public string Root => _root;

    /// <summary>Directory of one installed extension.</summary>
    public string GetExtensionDir(string id) => Path.Combine(_root, id);

    /// <summary>Resolved sidecar exe path of an installed extension, or null.</summary>
    public string? GetInstalledExePath(string id)
    {
        var entry = DatabaseExtensionCatalog.Get(id) ?? throw new InvalidOperationException($"Unknown database extension '{id}'.");
        var exe = Path.Combine(GetExtensionDir(id), DatabaseExtensionCatalog.ExeFileName(entry));
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>State of one extension (installed or not, exe path, version).</summary>
    public DatabaseExtensionState GetState(string id)
    {
        var exe = GetInstalledExePath(id);
        string? version = null;
        var manifest = Path.Combine(GetExtensionDir(id), "extension.json");
        if (exe is not null && File.Exists(manifest))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
                if (doc.RootElement.TryGetProperty("version", out var v))
                    version = v.GetString();
            }
            catch
            {
                // Corrupt manifest: fall back to the catalog version below.
            }
        }
        version ??= DatabaseExtensionCatalog.Get(id)?.Version;
        return new DatabaseExtensionState(id, exe is not null, exe, exe is null ? null : version);
    }

    /// <summary>States of all catalog entries.</summary>
    public IReadOnlyList<DatabaseExtensionState> GetStates() =>
        DatabaseExtensionCatalog.Entries.Select(e => GetState(e.Id)).ToList();

    /// <summary>Downloads and installs a catalog extension package.</summary>
    public async Task InstallAsync(string id, CancellationToken cancellationToken = default, IProgress<string>? progress = null)
    {
        var entry = DatabaseExtensionCatalog.Get(id) ?? throw new InvalidOperationException($"Unknown database extension '{id}'.");
        var url = DatabaseExtensionCatalog.PackageUrl(entry)
            ?? throw new InvalidOperationException($"The {entry.DisplayName} extension package is not published yet.");
        progress?.Report($"Downloading {DatabaseExtensionCatalog.PackageFileName(entry)}…");
        var tempZip = Path.Combine(Path.GetTempPath(), $"jb-ext-{id}-{Guid.NewGuid():N}.zip");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"JustyBase-DriverExtensions/{DatabaseExtensionCatalog.CatalogVersion}");
            using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(tempZip);
                await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }
            var expectedSha = entry.PackageSha256ByRid is not null
                && entry.PackageSha256ByRid.TryGetValue(DatabaseExtensionCatalog.CurrentRid, out var sha) ? sha : null;
            await InstallFromZipAsync(id, tempZip, expectedSha, cancellationToken).ConfigureAwait(false);
            progress?.Report($"{entry.DisplayName} extension installed.");
        }
        finally
        {
            try { File.Delete(tempZip); } catch { }
        }
    }

    /// <summary>Installs an extension from a local zip file (verifying SHA-256 when given).</summary>
    public async Task InstallFromZipAsync(string id, string zipPath, string? expectedSha256, CancellationToken cancellationToken = default)
    {
        var entry = DatabaseExtensionCatalog.Get(id) ?? throw new InvalidOperationException($"Unknown database extension '{id}'.");
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var actual = await ComputeSha256HexAsync(zipPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"SHA-256 mismatch for {Path.GetFileName(zipPath)} (expected {expectedSha256}, got {actual}). Refusing to install.");
        }

        Directory.CreateDirectory(_root);
        var destDir = GetExtensionDir(id);
        var tempDir = Path.Combine(_root, $".install-{id}-{Guid.NewGuid():N}");
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var zipEntry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(zipEntry.Name)) continue;
                    var target = Path.GetFullPath(Path.Combine(tempDir, zipEntry.FullName));
                    var root = Path.GetFullPath(tempDir + Path.DirectorySeparatorChar);
                    if (!target.StartsWith(root, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Unsafe zip entry '{zipEntry.FullName}'.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    zipEntry.ExtractToFile(target, overwrite: true);
                }
            }

            var exeName = DatabaseExtensionCatalog.ExeFileName(entry);
            if (!File.Exists(Path.Combine(tempDir, exeName)))
                throw new InvalidOperationException($"Extension package '{Path.GetFileName(zipPath)}' does not contain {exeName}.");

            if (Directory.Exists(destDir)) Directory.Delete(destDir, recursive: true);
            Directory.Move(tempDir, destDir);
            MarkExecutable(Path.Combine(destDir, exeName));
        }
        catch
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            throw;
        }
    }

    /// <summary>Removes an installed extension.</summary>
    public void Remove(string id)
    {
        var dir = GetExtensionDir(id);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        SidecarClient.Release(new DriverLaunchInfo(GetInstalledExePath(id) ?? dir));
    }

    private static void MarkExecutable(string exePath)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(exePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch
        {
            // Best effort; the user can chmod manually.
        }
    }

    private static async Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// Process-wide sidecar resolution used by <see cref="RemoteDbConnection.Connect"/>:
/// environment override (<c>JUSTYBASE_DRIVER_HOST_&lt;ENGINE&gt;</c>, exe path or
/// <c>tcp:host:port</c>) first, then the host-provided installed-path resolver
/// (set by the application at startup from its <see cref="DatabaseExtensionService"/>).
/// </summary>
public static class DriverSidecarLocator
{
    /// <summary>Host-provided resolver: engine id → installed sidecar exe path (or null).</summary>
    public static Func<string, string?>? InstalledPathResolver { get; set; }

    /// <summary>Resolves the launch descriptor for an engine, or null when no sidecar is available.</summary>
    public static DriverLaunchInfo? ResolveLaunch(string engineId)
    {
        var envName = "JUSTYBASE_DRIVER_HOST_" + engineId.ToUpperInvariant().Replace('-', '_');
        var envValue = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(envValue))
        {
            return envValue.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)
                ? new DriverLaunchInfo(null, TcpEndpoint: envValue)
                : new DriverLaunchInfo(envValue);
        }

        var installed = InstalledPathResolver?.Invoke(engineId);
        return installed is not null ? new DriverLaunchInfo(installed) : null;
    }
}
