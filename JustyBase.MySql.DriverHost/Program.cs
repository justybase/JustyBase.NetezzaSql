using JustyBase.DriverIpc;
using MySqlConnector;

internal static class Program
{
    private static async Task<int> Main(string[] args) =>
        await DriverHostProgram.RunAsync(() => new MySqlConnection(), "mysql", args);
}
