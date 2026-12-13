using System.Data.Common;
using System.Globalization;

namespace JustyBase.Core.Execution;

/// <summary>
/// Value shaping shared by the hosts: converts a raw ADO.NET cell value into a
/// plain, JSON-friendly wire value (numbers widened to long/double, byte arrays
/// base64, temporals as invariant text). Hosts that stream rows over IPC pass
/// <see cref="ToWire(object?)"/> as the backend value converter.
/// </summary>
public static class DbValueConvert
{
    public static object? ToWire(object? value) => value switch
    {
        null => null,
        DBNull => null,
        string s => s,
        bool b => b,
        byte or sbyte or short or ushort or int or uint => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        long l => l,
        ulong ul => ul <= long.MaxValue ? (long)ul : ul.ToString(CultureInfo.InvariantCulture),
        float f => double.IsFinite(f) ? f : f.ToString(CultureInfo.InvariantCulture),
        double d => double.IsFinite(d) ? d : d.ToString(CultureInfo.InvariantCulture),
        decimal m => (double)m,
        DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture),
        TimeSpan ts => ts.ToString(),
        Guid g => g.ToString(),
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => value.ToString(),
    };

    /// <summary>Provider type name for a column, falling back to the CLR field type name.</summary>
    public static string TypeName(DbDataReader reader, int ordinal)
    {
        try { return reader.GetDataTypeName(ordinal); }
        catch { return reader.GetFieldType(ordinal)?.Name ?? string.Empty; }
    }
}
