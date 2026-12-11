using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace JustyBase.ImportExport.Export;

/// <summary>
/// <see cref="IDataReader"/> over already-materialized rows (column names plus
/// boxed values), for hosts whose result sets live in memory rather than in a
/// live database reader.
/// </summary>
/// <remarks>
/// Field types are inferred from the first non-null value in each column
/// (string when a column is entirely null). Typed getters convert across the
/// usual numeric/string representations, which is what the shared writers
/// (<see cref="ParquetExportWriter"/>, <see cref="CsvExportWriter"/>) expect.
/// Extracted from the NeoAstra desktop host, whose result store needed the
/// same adapter for the shared Parquet/Excel writers.
/// </remarks>
public sealed class InMemoryDataReader : IDataReader
{
    private enum ColumnKind
    {
        Text,
        Int64,
        Int32,
        Int16,
        Byte,
        Double,
        Float,
        Decimal,
        Boolean,
        DateTime,
        Guid,
        Bytes,
    }

    private readonly IReadOnlyList<string> _columnNames;
    private readonly IReadOnlyList<object?[]> _rows;
    private readonly ColumnKind[] _kinds;
    private int _position = -1;

    public InMemoryDataReader(IReadOnlyList<string> columnNames, IReadOnlyList<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(columnNames);
        ArgumentNullException.ThrowIfNull(rows);
        _columnNames = columnNames;
        _rows = rows;
        _kinds = new ColumnKind[columnNames.Count];
        for (var i = 0; i < columnNames.Count; i++)
        {
            _kinds[i] = ColumnKind.Text;
            foreach (var row in rows)
            {
                var value = i < row.Length ? row[i] : null;
                if (value is not null && value is not DBNull)
                {
                    _kinds[i] = KindOf(value);
                    break;
                }
            }
        }
    }

    private static ColumnKind KindOf(object value) => value switch
    {
        long => ColumnKind.Int64,
        int => ColumnKind.Int32,
        short => ColumnKind.Int16,
        byte => ColumnKind.Byte,
        double => ColumnKind.Double,
        float => ColumnKind.Float,
        decimal => ColumnKind.Decimal,
        bool => ColumnKind.Boolean,
        DateTime => ColumnKind.DateTime,
        Guid => ColumnKind.Guid,
        byte[] => ColumnKind.Bytes,
        _ => ColumnKind.Text,
    };

    public int FieldCount => _columnNames.Count;

    public int Depth => 0;

    public bool IsClosed => false;

    public int RecordsAffected => -1;

    public object this[int i] => GetValue(i);

    public object this[string name] => GetValue(GetOrdinal(name));

    public string GetName(int i) => _columnNames[i];

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)]
    public Type GetFieldType(int i) => _kinds[i] switch
    {
        ColumnKind.Int64 => typeof(long),
        ColumnKind.Int32 => typeof(int),
        ColumnKind.Int16 => typeof(short),
        ColumnKind.Byte => typeof(byte),
        ColumnKind.Double => typeof(double),
        ColumnKind.Float => typeof(float),
        ColumnKind.Decimal => typeof(decimal),
        ColumnKind.Boolean => typeof(bool),
        ColumnKind.DateTime => typeof(DateTime),
        ColumnKind.Guid => typeof(Guid),
        ColumnKind.Bytes => typeof(byte[]),
        _ => typeof(string),
    };

    public string GetDataTypeName(int i) => _kinds[i] switch
    {
        ColumnKind.Int64 => "INT64",
        ColumnKind.Int32 => "INT32",
        ColumnKind.Int16 => "INT16",
        ColumnKind.Byte => "BYTE",
        ColumnKind.Double => "DOUBLE",
        ColumnKind.Float => "FLOAT",
        ColumnKind.Decimal => "DECIMAL",
        ColumnKind.Boolean => "BOOLEAN",
        ColumnKind.DateTime => "TIMESTAMP",
        ColumnKind.Guid => "UUID",
        ColumnKind.Bytes => "BLOB",
        _ => "TEXT",
    };

    public int GetOrdinal(string name)
    {
        for (var i = 0; i < _columnNames.Count; i++)
        {
            if (string.Equals(_columnNames[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new IndexOutOfRangeException(name);
    }

    public bool Read()
    {
        _position++;
        return _position < _rows.Count;
    }

    public bool NextResult() => false;

    public void Close()
    {
    }

    public void Dispose()
    {
    }

    public bool IsDBNull(int i) => CurrentValue(i) is null or DBNull;

    public object GetValue(int i) => CurrentValue(i) ?? DBNull.Value;

    public int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++)
        {
            values[i] = GetValue(i);
        }

        return count;
    }

    public string GetString(int i) =>
        CurrentValue(i)?.ToString() ?? throw new InvalidOperationException("Cannot get string from a null value.");

    public bool GetBoolean(int i) =>
        CurrentValue(i) is bool b ? b : Convert.ToBoolean(CurrentValue(i), CultureInfo.InvariantCulture);

    public byte GetByte(int i) => Convert.ToByte(CurrentValue(i), CultureInfo.InvariantCulture);

    public char GetChar(int i) => Convert.ToChar(CurrentValue(i), CultureInfo.InvariantCulture);

    public DateTime GetDateTime(int i) => CurrentValue(i) switch
    {
        DateTime dt => dt,
        string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.RoundtripKind, out var parsed) => parsed,
        { } v => Convert.ToDateTime(v, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Cannot get DateTime from a null value."),
    };

    public decimal GetDecimal(int i) => CurrentValue(i) switch
    {
        decimal d => d,
        string s => decimal.Parse(s, CultureInfo.InvariantCulture),
        { } v => Convert.ToDecimal(v, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Cannot get decimal from a null value."),
    };

    public double GetDouble(int i) => Convert.ToDouble(CurrentValue(i), CultureInfo.InvariantCulture);

    public float GetFloat(int i) => Convert.ToSingle(CurrentValue(i), CultureInfo.InvariantCulture);

    public Guid GetGuid(int i) => CurrentValue(i) is Guid g ? g : Guid.Parse(GetString(i));

    public short GetInt16(int i) => Convert.ToInt16(CurrentValue(i), CultureInfo.InvariantCulture);

    public int GetInt32(int i) => Convert.ToInt32(CurrentValue(i), CultureInfo.InvariantCulture);

    public long GetInt64(int i) => Convert.ToInt64(CurrentValue(i), CultureInfo.InvariantCulture);

    /// <summary>Schema table is not synthesized for in-memory rows.</summary>
    public DataTable? GetSchemaTable() => null;

    public IDataReader GetData(int i) => throw new NotSupportedException();

    public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferOffset, int length) =>
        throw new NotSupportedException();

    public long GetChars(int i, long fieldOffset, char[]? buffer, int bufferOffset, int length) =>
        throw new NotSupportedException();

    private object? CurrentValue(int i)
    {
        if (_position < 0 || _position >= _rows.Count)
        {
            throw new InvalidOperationException("No current row. Call Read() first.");
        }

        var row = _rows[_position];
        return i < row.Length ? row[i] : null;
    }
}
