using JustyBase.DriverIpc;
using Oracle.ManagedDataAccess.Client;

internal static class Program
{
    private static async Task<int> Main(string[] args) =>
        await DriverHostProgram.RunAsync(
            () => new OracleConnection(),
            "oracle",
            args,
            configureCommand: static (command, message) =>
            {
                // NOTE: InitialLongFetchSize is deliberately NOT applied here:
                // its setter throws NullReferenceException inside ODP.NET under
                // NativeAOT trimming (verified live against the stack trace).
                // LONG columns (e.g. DATA_DEFAULT) therefore arrive empty over
                // IPC; DBMS_METADATA-based DDL generation is unaffected.
                if (command is OracleCommand oracleCommand && message.BindByName)
                    oracleCommand.BindByName = true;
            });
}
