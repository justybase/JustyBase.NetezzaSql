using System.Data;
using System.Data.Common;
using System.Globalization;

namespace JustyBase.DriverIpc;

/// <summary>
/// Streaming reader fed by sidecar batches. The host pulls up to 500 rows at
/// a time (<c>read_batch</c>); result boundaries arrive as meta frames that
/// surface through <see cref="NextResult"/> without an extra round trip.
/// </summary>
public sealed class RemoteDbDataReader : DbDataReader
{
    private const int BatchSize = 500;

#pragma warning disable IL2111 // Corelib primitive Types only; always present under trimming.
    private static readonly Dictionary<string, Type> ClrTypes = new(StringComparer.Ordinal)
    {
        [typeof(string).FullName!] = typeof(string),
        [typeof(bool).FullName!] = typeof(bool),
        [typeof(byte).FullName!] = typeof(byte),
        [typeof(sbyte).FullName!] = typeof(sbyte),
        [typeof(short).FullName!] = typeof(short),
        [typeof(ushort).FullName!] = typeof(ushort),
        [typeof(int).FullName!] = typeof(int),
        [typeof(uint).FullName!] = typeof(uint),
        [typeof(long).FullName!] = typeof(long),
        [typeof(ulong).FullName!] = typeof(ulong),
        [typeof(float).FullName!] = typeof(float),
        [typeof(double).FullName!] = typeof(double),
        [typeof(decimal).FullName!] = typeof(decimal),
        [typeof(DateTime).FullName!] = typeof(DateTime),
        [typeof(DateTimeOffset).FullName!] = typeof(DateTimeOffset),
        [typeof(DateOnly).FullName!] = typeof(DateOnly),
        [typeof(TimeOnly).FullName!] = typeof(TimeOnly),
        [typeof(TimeSpan).FullName!] = typeof(TimeSpan),
        [typeof(Guid).FullName!] = typeof(Guid),
        [typeof(byte[]).FullName!] = typeof(byte[]),
        [typeof(char).FullName!] = typeof(char),
    };

    private readonly SidecarClient _client;
    private readonly long _sessionId;
    private readonly long _execId;
    private readonly Action<long> _onDispose;

    private IReadOnlyList<DriverColumn> _cols;
    private Type[] _fieldTypes;
    private List<List<DriverValue>> _batch = [];
    private object?[]? _decodedRow;
    private int _rowIndex = -1;
    private bool _ended;
    private bool _disposed;
    private int _recordsAffected;
    private List<DriverColumn>? _pendingCols;

    internal RemoteDbDataReader(
        SidecarClient client, long sessionId, long execId,
        List<DriverColumn> cols, int recordsAffected, bool done, Action<long> onDispose)
    {
        _client = client;
        _sessionId = sessionId;
        _execId = execId;
        _cols = cols;
        _fieldTypes = cols.Select(MapType).ToArray();
        _recordsAffected = recordsAffected;
        _ended = done;
        _onDispose = onDispose;
    }

    private static Type MapType(DriverColumn col) =>
        ClrTypes.TryGetValue(col.Type, out var t) ? t : typeof(object);
#pragma warning restore IL2111

    private void ApplyCols(List<DriverColumn> cols)
    {
        _cols = cols;
        _fieldTypes = cols.Select(MapType).ToArray();
        _batch = [];
        _decodedRow = null;
        _rowIndex = -1;
    }

    /// <inheritdoc/>
    public override int Depth => 0;

    /// <inheritdoc/>
    public override int FieldCount => _cols.Count;

    /// <inheritdoc/>
    public override bool HasRows => _batch.Count > 0 || !_ended;

    /// <inheritdoc/>
    public override bool IsClosed => _disposed;

    /// <inheritdoc/>
    public override int RecordsAffected => _recordsAffected;

    /// <inheritdoc/>
    public override object this[int ordinal] => GetValue(ordinal);

    /// <inheritdoc/>
    public override object this[string name] => GetValue(GetOrdinal(name));

    private void EnsureRow()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RemoteDbDataReader));
        if (_rowIndex < 0 || _rowIndex >= _batch.Count)
            throw new InvalidOperationException("No current row. Call Read() first.");
    }

    private object? Cell(int ordinal)
    {
        EnsureRow();
        return _decodedRow![ordinal];
    }

    /// <inheritdoc/>
    public override bool GetBoolean(int ordinal) => DriverValueCodec.ConvertValue<bool>(Cell(ordinal));

    /// <inheritdoc/>
    public override byte GetByte(int ordinal) => DriverValueCodec.ConvertValue<byte>(Cell(ordinal));

    /// <inheritdoc/>
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var bytes = DriverValueCodec.ConvertValue<byte[]>(Cell(ordinal));
        if (dataOffset < 0 || dataOffset > bytes.Length) throw new IndexOutOfRangeException(nameof(dataOffset));
        var available = bytes.Length - (int)dataOffset;
        if (buffer is null) return available;
        var copy = Math.Min(length, available);
        Array.Copy(bytes, (int)dataOffset, buffer, bufferOffset, copy);
        return copy;
    }

    /// <inheritdoc/>
    public override char GetChar(int ordinal) => DriverValueCodec.ConvertValue<char>(Cell(ordinal));

    /// <inheritdoc/>
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var text = GetString(ordinal);
        if (dataOffset < 0 || dataOffset > text.Length) throw new IndexOutOfRangeException(nameof(dataOffset));
        var available = text.Length - (int)dataOffset;
        if (buffer is null) return available;
        var copy = Math.Min(length, available);
        text.CopyTo((int)dataOffset, buffer, bufferOffset, copy);
        return copy;
    }

    /// <inheritdoc/>
    public override string GetDataTypeName(int ordinal)
    {
        var dbt = _cols[ordinal].DbTypeName;
        return string.IsNullOrEmpty(dbt) ? GetFieldType(ordinal).Name : dbt;
    }

    /// <inheritdoc/>
    public override DateTime GetDateTime(int ordinal) => DriverValueCodec.ConvertValue<DateTime>(Cell(ordinal));

    /// <inheritdoc/>
    public override decimal GetDecimal(int ordinal) => DriverValueCodec.ConvertValue<decimal>(Cell(ordinal));

    /// <inheritdoc/>
    public override double GetDouble(int ordinal) => DriverValueCodec.ConvertValue<double>(Cell(ordinal));

    /// <inheritdoc/>
#pragma warning disable IL2093 // Returned Types are corelib primitives mapped in ClrTypes.
    public override Type GetFieldType(int ordinal) => _fieldTypes[ordinal];
#pragma warning restore IL2093

    /// <inheritdoc/>
    public override float GetFloat(int ordinal) => DriverValueCodec.ConvertValue<float>(Cell(ordinal));

    /// <inheritdoc/>
    public override Guid GetGuid(int ordinal) => DriverValueCodec.ConvertValue<Guid>(Cell(ordinal));

    /// <inheritdoc/>
    public override short GetInt16(int ordinal) => DriverValueCodec.ConvertValue<short>(Cell(ordinal));

    /// <inheritdoc/>
    public override int GetInt32(int ordinal) => DriverValueCodec.ConvertValue<int>(Cell(ordinal));

    /// <inheritdoc/>
    public override long GetInt64(int ordinal) => DriverValueCodec.ConvertValue<long>(Cell(ordinal));

    /// <inheritdoc/>
    public override string GetName(int ordinal) => _cols[ordinal].Name;

    /// <inheritdoc/>
    public override int GetOrdinal(string name)
    {
        for (var i = 0; i < _cols.Count; i++)
            if (string.Equals(_cols[i].Name, name, StringComparison.Ordinal)) return i;
        for (var i = 0; i < _cols.Count; i++)
            if (string.Equals(_cols[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        throw new IndexOutOfRangeException($"Column '{name}' was not found.");
    }

    /// <inheritdoc/>
    public override string GetString(int ordinal) => DriverValueCodec.ConvertValue<string>(Cell(ordinal));

    /// <inheritdoc/>
    public override object GetValue(int ordinal)
    {
        EnsureRow();
        return _decodedRow![ordinal] ?? DBNull.Value;
    }

    /// <inheritdoc/>
    public override int GetValues(object[] values)
    {
        EnsureRow();
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++)
            values[i] = _decodedRow![i] ?? DBNull.Value;
        return count;
    }

    /// <inheritdoc/>
    public override bool IsDBNull(int ordinal)
    {
        EnsureBounds(ordinal);
        return _batch[_rowIndex][ordinal].T == "null";
    }

    private void EnsureBounds(int ordinal)
    {
        if ((uint)ordinal >= (uint)FieldCount)
            throw new IndexOutOfRangeException($"Column ordinal {ordinal} is out of range.");
    }

    /// <inheritdoc/>
#pragma warning disable IL2111 // DataTable Type column holds the same corelib primitive Types.
    public override DataTable? GetSchemaTable()
    {
        var table = new DataTable("SchemaTable");
        table.Columns.Add("ColumnName", typeof(string));
        table.Columns.Add("ColumnOrdinal", typeof(int));
        table.Columns.Add("DataType", typeof(Type));
        table.Columns.Add("DataTypeName", typeof(string));
        table.Columns.Add("AllowDBNull", typeof(bool));
        table.Columns.Add("NumericPrecisionScale", typeof(short));
        for (var i = 0; i < _cols.Count; i++)
        {
            var row = table.NewRow();
            row["ColumnName"] = _cols[i].Name;
            row["ColumnOrdinal"] = i;
            row["DataType"] = _fieldTypes[i];
            row["DataTypeName"] = GetDataTypeName(i);
            row["AllowDBNull"] = _cols[i].Nullable ?? true;
            row["NumericPrecisionScale"] = _cols[i].Scale is { } scale ? (object)scale : DBNull.Value;
            table.Rows.Add(row);
        }
        return table;
    }

    /// <inheritdoc/>
    public override System.Collections.IEnumerator GetEnumerator() => new ReaderEnumerator(this);

    private sealed class ReaderEnumerator(RemoteDbDataReader reader) : System.Collections.IEnumerator
    {
        public object? Current => reader;

        public bool MoveNext() => reader.Read();

        public void Reset() => throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override bool Read() => ReadAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<bool> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (true)
        {
            if (_rowIndex + 1 < _batch.Count)
            {
                _rowIndex++;
                DecodeCurrentRow();
                return true;
            }
            if (_ended) return false;

            DriverMessage response;
            try
            {
                response = await _client.SendAsync(new DriverMessage
                {
                    Kind = "read_batch",
                    Session = _sessionId,
                    Exec = _execId,
                    Max = BatchSize,
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _client.SendNoResponse(new DriverMessage { Kind = "cancel", Session = _sessionId, Exec = _execId });
                throw;
            }

            switch (response.Kind)
            {
                case "batch":
                    _batch = response.Rows ?? [];
                    _rowIndex = -1;
                    _decodedRow = null;
                    if (_batch.Count == 0 && !response.Done) continue;
                    if (_batch.Count == 0) { _ended = true; return false; }
                    break;
                case "meta":
                    _pendingCols = response.Cols ?? [];
                    _ended = true;
                    return false;
                case "end":
                    if (response.Affected is { } affected) _recordsAffected = affected;
                    _ended = true;
                    return false;
                case "cancelled":
                    _ended = true;
                    throw new OperationCanceledException(response.Message ?? "The query was cancelled.");
                case "error":
                    _ended = true;
                    throw new RemoteDbException(response.Code ?? "error", response.Message ?? "Driver host error.");
                default:
                    _ended = true;
                    throw new RemoteDbException($"Unexpected driver response kind '{response.Kind}'.");
            }
        }
    }

    private void DecodeCurrentRow()
    {
        var row = _batch[_rowIndex];
        var decoded = new object?[row.Count];
        for (var i = 0; i < row.Count; i++)
            decoded[i] = DriverValueCodec.Decode(row[i]);
        _decodedRow = decoded;
    }

    /// <inheritdoc/>
    public override bool NextResult() => NextResultAsync(default).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pendingCols is not null)
        {
            ApplyCols(_pendingCols);
            _pendingCols = null;
            _ended = false;
            return Task.FromResult(true);
        }
        if (_ended) return Task.FromResult(false);
        throw new InvalidOperationException("NextResult was called before the current result was consumed.");
    }

    /// <summary>
    /// Ends the execution in the sidecar. Cleanup lives here (not in
    /// Dispose(bool)): the base Dispose implementation calls Close(), and
    /// routing Close() back into Dispose() would recurse forever.
    /// </summary>
    public override void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _client.SendNoResponse(new DriverMessage { Kind = "close_exec", Session = _sessionId, Exec = _execId });
        _onDispose(_execId);
    }

    /// <summary>Invariant text for a cell (diagnostics).</summary>
    internal static string Display(object? value) =>
        value is null || value is DBNull ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
}
