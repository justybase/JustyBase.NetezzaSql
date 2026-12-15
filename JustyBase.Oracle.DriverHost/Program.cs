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
                if (command is OracleCommand oracleCommand)
                {
                    if (message.BindByName)
                        oracleCommand.BindByName = true;
                    if (message.InitialLongFetchSize > 0)
                        oracleCommand.InitialLONGFetchSize = message.InitialLongFetchSize;
                }
            });
}
