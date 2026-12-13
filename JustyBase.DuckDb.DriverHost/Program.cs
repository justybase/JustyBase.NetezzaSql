using DuckDB.NET.Data;
using JustyBase.DriverIpc;

internal static class Program
{
    private static async Task<int> Main(string[] args) =>
        await DriverHostProgram.RunAsync(() => new DuckDBConnection(), "duckdb", args);
}
