using JustyBase.Core.Database;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Shared engine identity/capabilities model consumed by both hosts.</summary>
public sealed class CoreEngineModelTests
{
    [Fact]
    public void EngineKinds_RoundTripsCanonicalStrings()
    {
        foreach (var kind in new[]
        {
            EngineKind.Netezza, EngineKind.PostgreSql, EngineKind.Sqlite,
            EngineKind.MySql, EngineKind.MsSql, EngineKind.Access,
            EngineKind.DuckDb, EngineKind.Oracle, EngineKind.Db2, EngineKind.Excel,
        })
        {
            Assert.True(EngineKinds.TryParse(EngineKinds.ToKindString(kind), out var parsed));
            Assert.Equal(kind, parsed);
        }
    }

    [Fact]
    public void EngineKinds_AcceptsAvaloniaSpellings()
    {
        Assert.Equal(EngineKind.Netezza, EngineKinds.Parse("NetezzaSQL"));
        Assert.Equal(EngineKind.MsSql, EngineKinds.Parse("MsSqlTrusted"));
        Assert.Equal(EngineKind.PostgreSql, EngineKinds.Parse("PostgreSql"));
        Assert.Equal(EngineKind.Db2, EngineKinds.Parse("DB2"));
        Assert.Equal(EngineKind.NotSupported, EngineKinds.Parse("nonsense"));
        Assert.False(EngineKinds.TryParse(null, out _));
        Assert.False(EngineKinds.TryParse("", out _));
    }

    [Fact]
    public void EngineCapabilities_DefaultsAreConservative()
    {
        var caps = new EngineCapabilities();
        Assert.False(caps.SupportsDdl);
        Assert.False(caps.SupportsImport);
        Assert.False(caps.SupportsExplain);
        Assert.Null(caps.SupportsPackages);
        Assert.Null(caps.SupportsSessionMonitor);
    }
}
