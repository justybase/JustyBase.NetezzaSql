using System.IO.Compression;
using System.Security.Cryptography;

namespace JustyBase.DriverIpc.Tests;

public sealed class ExtensionServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"jb-ext-test-{Guid.NewGuid():N}");
    private readonly DatabaseExtensionService _service;

    public ExtensionServiceTests() => _service = new DatabaseExtensionService(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private string MakeZip(string engineId)
    {
        var entry = DatabaseExtensionCatalog.Get(engineId)!;
        var exeName = DatabaseExtensionCatalog.ExeFileName(entry);
        var zipPath = Path.Combine(Path.GetTempPath(), $"jb-ext-{Guid.NewGuid():N}.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exe = archive.CreateEntry(exeName);
            using (var s = exe.Open())
                s.Write([0x4D, 0x5A, 1, 2, 3]);
            var manifest = archive.CreateEntry("extension.json");
            using var w = new StreamWriter(manifest.Open());
            w.Write($$"""{"id":"{{entry.Id}}","version":"{{entry.Version}}"}""");
        }
        return zipPath;
    }

    private static string Sha256Hex(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    [Fact]
    public async Task InstallFromZipVerifiesAndInstalls()
    {
        var zip = MakeZip("mysql");
        try
        {
            var before = _service.GetState("mysql");
            Assert.False(before.Installed);

            await _service.InstallFromZipAsync("mysql", zip, Sha256Hex(zip));

            var after = _service.GetState("mysql");
            Assert.True(after.Installed);
            Assert.Equal("0.9.0", after.Version);
            Assert.True(File.Exists(after.ExePath));

            _service.Remove("mysql");
            Assert.False(_service.GetState("mysql").Installed);
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public async Task InstallRejectsShaMismatch()
    {
        var zip = MakeZip("mysql");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                _service.InstallFromZipAsync("mysql", zip, new string('0', 64)));
            Assert.False(_service.GetState("mysql").Installed);
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public void CatalogHasMysqlDuckdbAndOraclePackages()
    {
        var mysql = DatabaseExtensionCatalog.Get("mysql")!;
        Assert.NotNull(DatabaseExtensionCatalog.PackageUrl(mysql));
        Assert.Contains("justybase-driver-host-mysql", DatabaseExtensionCatalog.ExeFileName(mysql));
        var duckdb = DatabaseExtensionCatalog.Get("duckdb")!;
        Assert.NotNull(DatabaseExtensionCatalog.PackageUrl(duckdb));
        var oracle = DatabaseExtensionCatalog.Get("oracle")!;
        Assert.NotNull(DatabaseExtensionCatalog.PackageUrl(oracle));
        Assert.Contains("justybase-driver-host-oracle", DatabaseExtensionCatalog.ExeFileName(oracle));
    }
}
