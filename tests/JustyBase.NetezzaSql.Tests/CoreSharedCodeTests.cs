using JustyBase.Core.Networking;
using JustyBase.Core.Results;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Shared host-agnostic infrastructure: SSH tunnel arguments and the spill result store.</summary>
public sealed class CoreSharedCodeTests
{
    [Fact]
    public void SshTunnelArguments_BuildExpectedCommandLine()
    {
        var endpoint = new SshTunnelEndpoint("bastion.example.com", 2222, "alice", @"C:\keys\id_ed25519");
        var args = SshTunnelArguments.Build(endpoint, 15432, "db.internal", 5432);

        Assert.Contains("-N", args);
        Assert.Contains("15432:db.internal:5432", args);
        Assert.Contains("alice@bastion.example.com", args);
        Assert.Contains("2222", args);
        Assert.Contains("-i", args);

        var plain = SshTunnelArguments.Build(new SshTunnelEndpoint("host"), 8080, "db", 5432);
        Assert.DoesNotContain("-p", plain);
        Assert.Equal("host", plain[^1]);
    }

    [Fact]
    public void SshTunnel_StartRejectsEmptyHost()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SshTunnel.Start(new SshTunnelEndpoint(""), "db.internal", 5432));
        Assert.Contains("host is empty", ex.Message);
    }

    [Fact]
    public void ResultRows_SpillsPastThresholdAndRoundTrips()
    {
        using var rows = new ResultRows(memoryRowLimit: 3);
        rows.Add([1L, "one", true, null]);
        rows.Add([2L, "two", false, 2.5]);
        rows.Add([3L, "123", true, "x\"q"]);
        Assert.False(rows.IsSpilled);

        rows.Add([4L, "four", false, null]);
        Assert.True(rows.IsSpilled);
        Assert.Equal(4, rows.Count);

        Assert.Equal("123", rows[2][1]);
        Assert.Equal(2.5, rows[1][3]);
        Assert.Equal("x\"q", rows[2][3]);
        Assert.True((bool)rows[0][2]!);
        Assert.Null(rows[3][3]);

        var range = rows.ReadRange(3, 1);
        Assert.Single(range);
        Assert.Equal("four", range[0][1]);

        var edited = rows[1];
        edited[1] = "TWO";
        rows[1] = edited;
        Assert.Equal("TWO", rows[1][1]);

        var spillPath = rows.SpillPath!;
        rows.Dispose();
        Assert.False(File.Exists(spillPath));
    }
}
