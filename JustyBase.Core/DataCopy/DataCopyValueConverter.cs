using System.Globalization;
using JustyBase.Core.Database;
using JustyBase.Core.Execution;

namespace JustyBase.Core.DataCopy;

/// <summary>
/// Per-cell conversion for explicit data-copy mappings (the desktop dialog's
/// conversion vocabulary). The raw value is wire-shaped first
/// (<see cref="DbValueConvert.ToWire(object?)"/>), then converted per the
/// requested conversion; unknown/null conversions pass the wire value through.
/// </summary>
public static class DataCopyValueConverter
{
    public static object? Convert(object? value, string? conversion, EngineKind targetKind)
    {
        if (value is null) return null;
        var wire = DbValueConvert.ToWire(value);
        return conversion?.ToLowerInvariant() switch
        {
            "text" => wire?.ToString(),
            "integer" => long.TryParse(wire?.ToString(), out var l) ? l : wire,
            "decimal" => decimal.TryParse(wire?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : wire,
            "floatingpoint" => double.TryParse(wire?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var f) ? f : wire,
            "boolean" => wire is bool b ? (targetKind == EngineKind.Oracle ? (b ? 1 : 0) : b) : wire,
            "binary" => wire?.ToString(),
            "temporal" => wire?.ToString(),
            _ => wire,
        };
    }
}
