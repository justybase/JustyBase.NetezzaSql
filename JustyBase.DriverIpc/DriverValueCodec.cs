using System.Globalization;

namespace JustyBase.DriverIpc;

/// <summary>
/// Converts between CLR values (ADO.NET parameter values / reader GetValue
/// results) and the tagged <see cref="DriverValue"/> wire form. All text
/// payloads are invariant-culture; binary data is base64.
/// </summary>
public static class DriverValueCodec
{
    /// <summary>Encodes one CLR value for the wire.</summary>
    public static DriverValue Encode(object? value) => value switch
    {
        null or DBNull => DriverValue.Null,
        bool b => new DriverValue { T = "bool", B = b },
        sbyte v => Int(v),
        byte v => Int(v),
        short v => Int(v),
        ushort v => Int(v),
        int v => Int(v),
        uint v => Int(v),
        long v => Int(v),
        ulong v => v <= long.MaxValue
            ? Int((long)v)
            : new DriverValue { T = "u64", U = v },
        float v => Float(v),
        double v => Float(v),
        decimal v => new DriverValue { T = "dec", S = v.ToString(CultureInfo.InvariantCulture) },
        string s => new DriverValue { T = "str", S = s },
        char c => new DriverValue { T = "str", S = c.ToString() },
        byte[] bytes => new DriverValue { T = "bytes", S = Convert.ToBase64String(bytes) },
        DateTime dt => new DriverValue { T = "dt", S = dt.ToString("o", CultureInfo.InvariantCulture), K = dt.Kind.ToString() },
        DateTimeOffset dto => new DriverValue { T = "dto", S = dto.ToString("o", CultureInfo.InvariantCulture) },
        DateOnly d => new DriverValue { T = "date", S = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
        TimeOnly t => new DriverValue { T = "time", S = t.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture) },
        TimeSpan ts => new DriverValue { T = "ts", I = ts.Ticks },
        Guid g => new DriverValue { T = "guid", S = g.ToString("D") },
        _ => new DriverValue { T = "str", S = Convert.ToString(value, CultureInfo.InvariantCulture) },
    };

    private static DriverValue Int(long v) => new() { T = "i64", I = v };

    private static DriverValue Float(double v) =>
        new() { T = "f64", S = v.ToString("R", CultureInfo.InvariantCulture) };

    /// <summary>Decodes one wire value back to a CLR object (null for the null tag).</summary>
    public static object? Decode(DriverValue? value)
    {
        if (value is null) return null;
        return value.T switch
        {
            "null" => null,
            "bool" => value.B ?? false,
            "i64" => value.I ?? 0L,
            "u64" => value.U ?? 0UL,
            "f64" => double.Parse(value.S ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture),
            "dec" => decimal.Parse(value.S ?? "0", NumberStyles.Number, CultureInfo.InvariantCulture),
            "str" => value.S ?? string.Empty,
            "bytes" => Convert.FromBase64String(value.S ?? string.Empty),
            "dt" => ParseDateTime(value),
            "dto" => DateTimeOffset.Parse(value.S ?? string.Empty, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            "date" => DateOnly.Parse(value.S ?? string.Empty, CultureInfo.InvariantCulture),
            "time" => TimeOnly.Parse(value.S ?? string.Empty, CultureInfo.InvariantCulture),
            "ts" => TimeSpan.FromTicks(value.I ?? 0L),
            "guid" => Guid.Parse(value.S ?? string.Empty),
            _ => value.S,
        };
    }

    private static DateTime ParseDateTime(DriverValue value)
    {
        var dt = DateTime.Parse(value.S ?? string.Empty, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        // "o" already round-trips the kind for Utc/Local; align Unspecified explicitly.
        if (value.K == nameof(DateTimeKind.Unspecified) && dt.Kind != DateTimeKind.Unspecified)
            dt = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
        return dt;
    }

    /// <summary>Converts a decoded value to a reader-style typed getter result.</summary>
    public static T ConvertValue<T>(object? value)
    {
        if (value is null || value is DBNull)
            throw new InvalidOperationException("Cannot convert DBNull to a non-nullable value.");
        if (value is T typed) return typed;
        var target = typeof(T);
        if (target == typeof(string)) return (T)(object)Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (target == typeof(byte[])) return (T)(object)value;
        return (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture)!;
    }
}
