namespace JustyBase.Core.Database;

/// <summary>
/// Host-neutral database engine identity shared by both JustyBase hosts
/// (Avalonia maps its <c>DatabaseTypeEnum</c> onto this; the desktop host keeps
/// the string form for profile persistence and IPC). Distinct from the
/// import-rendering kind in <c>JustyBase.ImportExport</c>, which collapses
/// Excel/Access onto their materialization engines.
/// </summary>
public enum EngineKind
{
    NotSupported,
    Netezza,
    PostgreSql,
    Sqlite,
    MySql,
    MsSql,
    Access,
    DuckDb,
    Oracle,
    Db2,
    Excel,
}

/// <summary>String conversions for <see cref="EngineKind"/> (canonical lowercase kind strings).</summary>
public static class EngineKinds
{
    /// <summary>Canonical persisted/IPC kind string (e.g. <c>"netezza"</c>, <c>"mssql"</c>).</summary>
    public static string ToKindString(EngineKind kind) => kind switch
    {
        EngineKind.Netezza => "netezza",
        EngineKind.PostgreSql => "postgresql",
        EngineKind.Sqlite => "sqlite",
        EngineKind.MySql => "mysql",
        EngineKind.MsSql => "mssql",
        EngineKind.Access => "access",
        EngineKind.DuckDb => "duckdb",
        EngineKind.Oracle => "oracle",
        EngineKind.Db2 => "db2",
        EngineKind.Excel => "excel",
        _ => "notsupported",
    };

    /// <summary>
    /// Parses a canonical kind string (case-insensitive); also accepts the Avalonia
    /// enum spellings (<c>NetezzaSQL</c>, <c>MsSqlTrusted</c>, <c>PostgreSql</c>,
    /// <c>DuckDB</c>, <c>DB2</c>, …) and common aliases.
    /// </summary>
    public static bool TryParse(string? value, out EngineKind kind)
    {
        kind = value?.Trim().ToLowerInvariant() switch
        {
            "netezza" or "netezzasql" => EngineKind.Netezza,
            "postgresql" or "postgres" => EngineKind.PostgreSql,
            "sqlite" => EngineKind.Sqlite,
            "mysql" => EngineKind.MySql,
            "mssql" or "mssqltrusted" or "sqlserver" or "sql server" => EngineKind.MsSql,
            "access" => EngineKind.Access,
            "duckdb" => EngineKind.DuckDb,
            "oracle" => EngineKind.Oracle,
            "db2" => EngineKind.Db2,
            "excel" => EngineKind.Excel,
            "notsupported" or "notsupporteddatabase" or "" or null => EngineKind.NotSupported,
            _ => EngineKind.NotSupported,
        };
        return value is not null && value.Trim().Length > 0 && kind != EngineKind.NotSupported;
    }

    /// <summary>Parses a kind string, returning <see cref="EngineKind.NotSupported"/> for unknown values.</summary>
    public static EngineKind Parse(string? value) =>
        TryParse(value, out var kind) ? kind : EngineKind.NotSupported;
}
