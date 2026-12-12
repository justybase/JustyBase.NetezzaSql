using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace JustyBase.Core.Results;

/// <summary>
/// Row storage for one result set. Rows stay in memory up to a threshold
/// (default 200k rows / ~512 MB estimated); beyond that they spill to a temp
/// NDJSON file (one JSON array per line) that is streamed on read and deleted
/// on <see cref="Dispose"/>. Values are wire scalars (null/string/long/double/
/// bool), so the JSON round-trip is faithful for everything the grid can display.
///
/// Thread-safe: the query thread appends while the IPC thread pages through
/// the same result. Readers only see fully flushed lines (a byte high-water
/// mark is taken under the lock), so a half-written line is never parsed.
/// Spill-file range reads start at byte checkpoints (every 1024 rows), so
/// paging one grid page never scans the whole file.
/// </summary>
public class ResultRows : IList<object?[]>, IReadOnlyList<object?[]>, IDisposable
{
    public const int DefaultMemoryRowLimit = 200_000;
    public const long DefaultMemoryByteLimit = 512L * 1024 * 1024;
    private const int WriteBufferBytes = 1 << 20;
    private const int CheckpointEvery = 1024;

    private readonly object _gate = new();
    private readonly List<object?[]> _memory = [];
    private readonly List<long> _checkpoints = [];
    private readonly int _memoryRowLimit;
    private readonly long _memoryByteLimit;

    private FileStream? _spillStream;
    private readonly MemoryStream _writeBuffer = new();
    private string? _spillPath;
    private long _spillLength;
    private long _spillCount;
    private long _estimatedBytes;
    private bool _disposed;

    public ResultRows(int memoryRowLimit = DefaultMemoryRowLimit, long memoryByteLimit = DefaultMemoryByteLimit)
    {
        _memoryRowLimit = Math.Max(memoryRowLimit, 1);
        _memoryByteLimit = Math.Max(memoryByteLimit, 1);
    }

    public bool IsSpilled
    {
        get { lock (_gate) return _spillPath is not null; }
    }

    public string? SpillPath
    {
        get { lock (_gate) return _spillPath; }
    }

    public long EstimatedBytes => Interlocked.Read(ref _estimatedBytes);

    public int Count
    {
        get
        {
            lock (_gate) return _spillPath is not null ? checked((int)_spillCount) : _memory.Count;
        }
    }

    public bool IsReadOnly => false;

    public object?[] this[int index]
    {
        get
        {
            var row = ReadRange(index, 1).FirstOrDefault();
            if (row is null) throw new ArgumentOutOfRangeException(nameof(index));
            return row;
        }
        set
        {
            lock (_gate)
            {
                if (_spillPath is null)
                {
                    _memory[index] = value;
                    return;
                }
                FlushBufferLocked();
                var lines = ReadLineStrings(_spillPath, _spillLength);
                if (index < 0 || index >= lines.Count) throw new ArgumentOutOfRangeException(nameof(index));
                lines[index] = Encode(value);
                RewriteLocked(lines);
            }
        }
    }

    public void Add(object?[] row)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _estimatedBytes += Estimate(row);
            if (_spillPath is null)
            {
                if (_memory.Count >= _memoryRowLimit || _estimatedBytes > _memoryByteLimit)
                {
                    SpillAllLocked();
                }
                else
                {
                    _memory.Add(row);
                    return;
                }
            }
            AppendLineLocked(Encode(row));
        }
    }

    public void AddRange(IEnumerable<object?[]> rows)
    {
        foreach (var row in rows) Add(row);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _memory.Clear();
            _checkpoints.Clear();
            _spillCount = 0;
            _estimatedBytes = 0;
            _writeBuffer.SetLength(0);
            _spillStream?.Dispose();
            _spillStream = null;
            _spillLength = 0;
            if (_spillPath is not null && File.Exists(_spillPath)) File.Delete(_spillPath);
            _spillPath = null;
        }
    }

    public bool Contains(object?[] item) => this.Any(r => ReferenceEquals(r, item) || RowEquals(r, item));

    public int IndexOf(object?[] item)
    {
        var index = 0;
        foreach (var row in this)
        {
            if (ReferenceEquals(row, item) || RowEquals(row, item)) return index;
            index++;
        }
        return -1;
    }

    public void Insert(int index, object?[] item)
    {
        lock (_gate)
        {
            var rows = MaterializeLocked();
            rows.Insert(index, item);
            RewriteLocked(rows.Select(Encode).ToList());
        }
    }

    public bool Remove(object?[] item)
    {
        var index = IndexOf(item);
        if (index < 0) return false;
        RemoveAt(index);
        return true;
    }

    public void RemoveAt(int index)
    {
        lock (_gate)
        {
            var rows = MaterializeLocked();
            rows.RemoveAt(index);
            RewriteLocked(rows.Select(Encode).ToList());
        }
    }

    public void CopyTo(object?[][] array, int arrayIndex)
    {
        foreach (var row in this) array[arrayIndex++] = row;
    }

    public IEnumerator<object?[]> GetEnumerator()
    {
        object?[][] memorySnapshot;
        string? path;
        long length;
        lock (_gate)
        {
            if (_spillPath is null)
            {
                memorySnapshot = _memory.ToArray();
                path = null;
                length = 0;
            }
            else
            {
                FlushBufferLocked();
                memorySnapshot = [];
                path = _spillPath;
                length = _spillLength;
            }
        }
        return Enumerate(memorySnapshot, path, length).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Streams rows without materializing them (spilled file is read line by line).</summary>
    public IEnumerable<object?[]> StreamRows() => this;

    /// <summary>
    /// Reads rows [offset, offset+count). For spilled results the read starts
    /// at the nearest checkpoint, so paging a page of 500 rows is O(page)
    /// instead of scanning the whole file.
    /// </summary>
    public IReadOnlyList<object?[]> ReadRange(int offset, int count)
    {
        if (offset < 0 || count <= 0) return [];
        string? path;
        long length;
        long checkpointStart;
        int skip;
        lock (_gate)
        {
            if (_spillPath is null)
            {
                var start = Math.Min(offset, _memory.Count);
                var take = Math.Min(count, _memory.Count - start);
                return take <= 0 ? [] : _memory.GetRange(start, take);
            }
            FlushBufferLocked();
            if (offset >= _spillCount) return [];
            path = _spillPath;
            length = _spillLength;
            var checkpoint = offset / CheckpointEvery;
            checkpointStart = checkpoint < _checkpoints.Count ? _checkpoints[checkpoint] : 0;
            skip = offset - checkpoint * CheckpointEvery;
        }

        var result = new List<object?[]>(Math.Min(count, CheckpointEvery));
        using var reader = new SpillLineReader(path, checkpointStart);
        while (reader.Consumed < length && reader.TryReadLine(out var line))
        {
            if (skip > 0) { skip--; continue; }
            result.Add(Decode(line));
            if (result.Count >= count) break;
        }
        return result;
    }

    public void FlushSpill()
    {
        lock (_gate) FlushBufferLocked();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _spillStream?.Dispose(); } catch { }
            _spillStream = null;
            _writeBuffer.Dispose();
            try
            {
                if (_spillPath is not null && File.Exists(_spillPath)) File.Delete(_spillPath);
            }
            catch { }
            _spillPath = null;
            _spillLength = 0;
            _spillCount = 0;
            _memory.Clear();
        }
    }

    private IEnumerable<object?[]> Enumerate(object?[][] memory, string? path, long length)
    {
        foreach (var row in memory) yield return row;
        if (path is null) yield break;
        foreach (var row in EnumerateSpillRows(path, 0, length)) yield return row;
    }

    // ReadWrite sharing: the spill writer stays open during execution, and Windows
    // would otherwise reject a concurrent reader with IOException. Only bytes below
    // the flushed high-water mark are read, so a partially written line is never decoded.
    private static IEnumerable<object?[]> EnumerateSpillRows(string path, long startOffset, long length)
    {
        using var reader = new SpillLineReader(path, startOffset);
        while (reader.Consumed < length && reader.TryReadLine(out var line))
            yield return Decode(line);
    }

    private static List<string> ReadLineStrings(string path, long length)
    {
        var lines = new List<string>();
        using var reader = new SpillLineReader(path, 0);
        while (reader.Consumed < length && reader.TryReadLine(out var line))
            lines.Add(Encoding.UTF8.GetString(line));
        return lines;
    }

    private List<object?[]> MaterializeLocked()
    {
        if (_spillPath is null) return [.. _memory];
        FlushBufferLocked();
        return EnumerateSpillRows(_spillPath, 0, _spillLength).ToList();
    }

    private void RewriteLocked(List<string> lines)
    {
        var path = _spillPath;
        if (path is null) return;
        _spillStream?.Dispose();
        _spillStream = null;
        _writeBuffer.SetLength(0);

        var allBytes = lines.SelectMany(l => Encoding.UTF8.GetBytes(l + "\n")).ToArray();
        File.WriteAllBytes(path, allBytes);
        _spillLength = allBytes.Length;
        _spillCount = lines.Count;
        _checkpoints.Clear();
        long offset = 0;
        for (var i = 0; i < lines.Count; i += CheckpointEvery)
        {
            _checkpoints.Add(offset);
            for (var j = i; j < Math.Min(i + CheckpointEvery, lines.Count); j++)
                offset += Encoding.UTF8.GetByteCount(lines[j]) + 1;
        }
        _spillStream = OpenSpillStream(path);
    }

    private void SpillAllLocked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "justybase-desktop-spill");
        Directory.CreateDirectory(dir);
        _spillPath = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".ndjson");
        _spillStream = OpenSpillStream(_spillPath);
        _spillLength = 0;
        _spillCount = 0;
        foreach (var row in _memory) AppendLineLocked(Encode(row));
        _memory.Clear();
        FlushBufferLocked();
    }

    private void AppendLineLocked(string line)
    {
        if (_spillCount % CheckpointEvery == 0)
            _checkpoints.Add(_spillLength + _writeBuffer.Length);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        _writeBuffer.Write(bytes, 0, bytes.Length);
        _spillCount++;
        if (_writeBuffer.Length >= WriteBufferBytes) FlushBufferLocked();
    }

    private void FlushBufferLocked()
    {
        if (_spillStream is null || _writeBuffer.Length == 0) return;
        _writeBuffer.Position = 0;
        _writeBuffer.CopyTo(_spillStream);
        _spillStream.Flush();
        _spillLength += _writeBuffer.Length;
        _writeBuffer.SetLength(0);
    }

    private static FileStream OpenSpillStream(string path) =>
        new(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

    // Manual wire-scalar encoding: no reflection-based serialization (AOT-safe),
    // and string cells are never mistaken for JSON payloads.
    private static string Encode(object?[] row)
    {
        var sb = new StringBuilder();
        sb.Append('[');
        for (var i = 0; i < row.Length; i++)
        {
            if (i > 0) sb.Append(',');
            AppendValue(sb, row[i]);
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static void AppendValue(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case string s:
                sb.Append('"').Append(JsonEncodedText.Encode(s, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)).Append('"');
                break;
            case long l:
                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                break;
            case int i:
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;
            case double d:
                sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                break;
            case float f:
                sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                break;
            case decimal m:
                sb.Append(m.ToString(CultureInfo.InvariantCulture));
                break;
            default:
                sb.Append('"').Append(JsonEncodedText.Encode(value.ToString() ?? string.Empty, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)).Append('"');
                break;
        }
    }

    private static object?[] Decode(ReadOnlySpan<byte> line)
    {
        var reader = new Utf8JsonReader(line);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            throw new InvalidDataException("Corrupt spill row.");

        var values = new List<object?>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.EndArray:
                    return values.ToArray();
                case JsonTokenType.Null:
                    values.Add(null);
                    break;
                case JsonTokenType.True:
                case JsonTokenType.False:
                    values.Add(reader.GetBoolean());
                    break;
                case JsonTokenType.String:
                    values.Add(reader.GetString());
                    break;
                case JsonTokenType.Number:
                    if (reader.TryGetInt64(out var l))
                        values.Add(l);
                    else if (reader.TryGetDouble(out var d))
                        values.Add(d);
                    else
                        values.Add(Encoding.UTF8.GetString(reader.ValueSpan));
                    break;
                default:
                    // Nested containers never occur in our own encoding (scalars only);
                    // keep the raw slice as the fallback value, mirroring the old DOM decode.
                    int start = (int)reader.BytesConsumed - reader.ValueSpan.Length - 1;
                    if (start < 0) start = 0;
                    int depth = 1;
                    while (depth > 0 && reader.Read())
                    {
                        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) depth++;
                        else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) depth--;
                    }
                    int rawLength = (int)reader.BytesConsumed - start;
                    values.Add(Encoding.UTF8.GetString(line.Slice(start, Math.Min(rawLength, line.Length - start))));
                    break;
            }
        }
        throw new InvalidDataException("Corrupt spill row.");
    }

    /// <summary>
    /// Buffered byte-level line reader over the spill file: newline scanning via
    /// span IndexOf over the raw buffer (no per-line string allocations, no UTF-8
    /// re-measurement). The returned span is valid until the next
    /// <see cref="TryReadLine"/> call.
    /// </summary>
    private sealed class SpillLineReader : IDisposable
    {
        private const int BufferSize = 81920;

        private readonly FileStream _stream;
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        private readonly List<byte> _scratch = [];
        private int _pos;
        private int _len;
        private bool _eof;
        private bool _disposed;

        public SpillLineReader(string path, long startOffset)
        {
            // ReadWrite sharing: the spill writer stays open during execution.
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: BufferSize);
            if (startOffset > 0)
                _stream.Seek(startOffset, SeekOrigin.Begin);
            Consumed = startOffset;
        }

        /// <summary>Absolute offset of the next unread byte (start offset + bytes consumed).</summary>
        public long Consumed { get; private set; }

        public bool TryReadLine(out ReadOnlySpan<byte> line)
        {
            _scratch.Clear();
            var any = false;
            while (true)
            {
                if (_pos >= _len && !Fill())
                {
                    if (!any)
                    {
                        line = default;
                        return false;
                    }
                    break;
                }

                var segment = _buffer.AsSpan(_pos, _len - _pos);
                int newline = segment.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    _scratch.AddRange(_buffer[_pos.._len]);
                    Consumed += _len - _pos;
                    any = true;
                    _pos = 0;
                    _len = 0;
                    if (_eof)
                        break;
                    continue;
                }

                Consumed += newline + 1;
                if (_scratch.Count == 0)
                {
                    int length = newline;
                    if (length > 0 && _buffer[_pos + length - 1] == (byte)'\r')
                        length--;
                    line = _buffer.AsSpan(_pos, length);
                    _pos += newline + 1;
                    return true;
                }

                _scratch.AddRange(_buffer[_pos..(_pos + newline)]);
                _pos += newline + 1;
                break;
            }

            var scratchSpan = CollectionsMarshal.AsSpan(_scratch);
            if (scratchSpan.Length > 0 && scratchSpan[^1] == (byte)'\r')
                scratchSpan = scratchSpan[..^1];
            line = scratchSpan;
            return true;
        }

        private bool Fill()
        {
            if (_eof)
                return false;
            if (_pos > 0)
            {
                _buffer.AsSpan(_pos, _len - _pos).CopyTo(_buffer.AsSpan(0));
                _len -= _pos;
                _pos = 0;
            }
            int read = _stream.Read(_buffer, _len, _buffer.Length - _len);
            if (read == 0)
            {
                _eof = true;
                return false;
            }
            _len += read;
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stream.Dispose();
            ArrayPool<byte>.Shared.Return(_buffer);
        }
    }

    private static long Estimate(object?[] row)
    {
        long bytes = 64;
        foreach (var value in row)
        {
            bytes += value switch
            {
                null => 8,
                string s => 32 + 2L * s.Length,
                _ => 32,
            };
        }
        return bytes;
    }

    private static bool RowEquals(object?[] a, object?[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (!Equals(a[i], b[i])) return false;
        return true;
    }
}
