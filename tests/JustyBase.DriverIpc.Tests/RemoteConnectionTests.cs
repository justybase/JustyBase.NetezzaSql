namespace JustyBase.DriverIpc.Tests;

public sealed class RemoteConnectionTests
{
    private static RemoteDbConnection Connection(string cs) =>
        new(SidecarClient.GetOrCreate(new DriverLaunchInfo("/nonexistent/host-test-only")), cs);

    [Theory]
    [InlineData("Server=127.0.0.1;Port=3307;User ID=x;Password=y", "127.0.0.1")]
    [InlineData("Data Source=dbhost:1521/ORCL;User Id=scott", "dbhost:1521/ORCL")]
    [InlineData("Data Source=:memory:", ":memory:")]
    [InlineData("Data Source=\"host;with;semicolons\";Pooling=false", "host;with;semicolons")]
    public void DataSourceParsesConnectionString(string connectionString, string expected)
    {
        using var connection = Connection(connectionString);
        Assert.Equal(expected, connection.DataSource);
    }

    [Fact]
    public void DataSourceEmptyWhenNoServerKey()
    {
        using var connection = Connection("Pooling=false");
        Assert.Equal("", connection.DataSource);
    }
}
