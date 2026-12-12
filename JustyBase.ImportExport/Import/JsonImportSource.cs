using System.Data;
using System.Text;
using System.Text.Json;

namespace JustyBase.ImportExport.Import;

/// <summary>
/// Shared JSON import source: a JSON array of objects (or scalars) or NDJSON
/// (one object per line). Headers are the union of object keys in first-seen
/// order; cell values are canonical text (numbers keep their raw form, nested
/// values keep their JSON text). Hosts feed it to <see cref="TabularImportScanner"/>
/// or read <see cref="Headers"/>/<see cref="Rows"/> directly.
/// </summary>
public sealed class JsonImportSource : IImportSource
{
    private readonly List<string> _headers;
    private readonly List<string?[]> _rows;
    private int _position = -1;

    public JsonImportSource(string filePath, Encoding? encoding = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
        var text = File.ReadAllText(filePath, encoding ?? Encoding.UTF8);
        (_headers, _rows) = Parse(text);
    }

    public string? FilePath { get; }

    public bool IsCsvSource => false;

    public bool IsExclusiveOpen => false;

    public string? ActualSheetName { get; set; }

    public bool TreatAllColumnsAsText { get; set; }

    public int FieldCount => _headers.Count;

    public IReadOnlyList<string> Headers => _headers;

    public IReadOnlyList<string?[]> Rows => _rows;

    public double ReadProgress => _rows.Count == 0 ? 1d : Math.Max(0d, (double)(_position + 1) / _rows.Count);

    public IReadOnlyList<string> GetSheetNames() => ["data"];

    public string? GetName(int column) => column >= 0 && column < _headers.Count ? _headers[column] : null;

    public bool Read()
    {
        _position++;
        return _position < _rows.Count;
    }

    public string? GetCellText(int column)
    {
        if (_position < 0 || _position >= _rows.Count) return null;
        var row = _rows[_position];
        return column >= 0 && column < row.Length ? row[column] : null;
    }

    public int GetRawLength(int column) => GetCellText(column)?.Length ?? 0;

    public IDataReader CreateTypedReader(IReadOnlyList<ImportColumnKind> kinds, IReadOnlyList<string> normalizedHeaders)
    {
        var columns = normalizedHeaders
            .Select((name, i) => (IImportColumn)new ImportColumn(name, i < kinds.Count ? kinds[i] : ImportColumnKind.NoInfo))
            .ToList();
        var lines = _rows
            .Select(row => row.Select(cell => cell is null ? null! : new OneCellValue { OriginalValue = cell }).ToArray())
            .ToArray();
        return new DataReaderFromLines(lines, columns);
    }

    public void Dispose()
    {
        // Rows are fully materialized at open; nothing to release.
    }

    internal static (List<string> Headers, List<string?[]> Rows) Parse(string text)
    {
        var headers = new List<string>();
        var headerIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<string?[]>();
        var objects = new List<JsonElement>();

        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.StartsWith("["))
        {
            using var doc = JsonDocument.Parse(text);
            foreach (var element in doc.RootElement.EnumerateArray())
                objects.Add(element.Clone());
        }
        else
        {
            foreach (var line in text.Split('\n'))
            {
                var trimmedLine = line.Trim();
                if (trimmedLine.Length == 0) continue;
                using var doc = JsonDocument.Parse(trimmedLine);
                objects.Add(doc.RootElement.Clone());
            }
        }

        var scalarOnly = objects.All(o => o.ValueKind != JsonValueKind.Object);
        if (scalarOnly)
        {
            headers.Add("Value");
            foreach (var obj in objects)
                rows.Add([CellText(obj)]);
            return (headers, rows);
        }

        foreach (var obj in objects)
        {
            var cells = new Dictionary<int, string?>();
            if (obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    if (!headerIndex.TryGetValue(prop.Name, out var index))
                    {
                        index = headers.Count;
                        headerIndex[prop.Name] = index;
                        headers.Add(prop.Name);
                    }
                    cells[index] = CellText(prop.Value);
                }
            }
            var row = new string?[headers.Count];
            foreach (var (index, value) in cells) row[index] = value;
            rows.Add(row);
        }

        // Keys discovered in later objects widen earlier rows.
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Length < headers.Count)
            {
                var widened = new string?[headers.Count];
                Array.Copy(rows[i], widened, rows[i].Length);
                rows[i] = widened;
            }
        }

        return (headers, rows);
    }

    private static string? CellText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };
}

/// <summary>
/// Opens JSON files through <see cref="JsonImportSource"/>; other extensions are
/// left to the host factory (CSV/Excel are host-backed).
/// </summary>
public sealed class JsonImportSourceFactory : IImportSourceFactory
{
    public IImportSource OpenSource(string filePath, Encoding? encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            !filePath.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"JsonImportSourceFactory cannot open '{filePath}'. Use the host factory for non-JSON files.");
        return new JsonImportSource(filePath, encoding);
    }

    public bool IsExclusiveOpen(string filePath) => false;
}
