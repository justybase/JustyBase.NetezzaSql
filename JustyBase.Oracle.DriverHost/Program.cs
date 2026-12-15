using JustyBase.DriverIpc;
using Oracle.ManagedDataAccess.Client;

internal static class Program
{
    private static async Task<int> Main(string[] args) =>
        await DriverHostProgram.RunAsync(() => new OracleConnection(), "oracle", args);
}
