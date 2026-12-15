using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace JustyBase.DriverIpc;

/// <summary>
/// One framed protocol message between a host and a driver sidecar.
/// Requests carry a non-zero <see cref="Id"/> and expect exactly one response
/// with the same id; fire-and-forget messages (cancel, close) use id 0 and
/// get no response. All sidecar-to-host traffic is request responses, which
/// keeps the dispatch loop trivial: match by id, route payload by kind.
/// </summary>
public sealed class DriverMessage
{
    /// <summary>Message kind: ping/pong, open, close, begin_tx, commit, rollback,
    /// change_database, execute_reader, read_batch, next_result (sidecar-internal
    /// meta frames reuse read_batch responses), execute_nonquery, execute_scalar,
    /// cancel/ok, batch/end/meta/error/cancelled (responses).</summary>
    [JsonPropertyName("k")]
    public string Kind { get; set; } = "";

    /// <summary>Request/response correlation id; 0 = fire-and-forget.</summary>
    [JsonPropertyName("id")]
    public long Id { get; set; }

    /// <summary>Session (connection) id allocated by the host client.</summary>
    [JsonPropertyName("session")]
    public long Session { get; set; }

    /// <summary>Execution id allocated by the host client.</summary>
    [JsonPropertyName("exec")]
    public long Exec { get; set; }

    /// <summary>Transaction id (0 = none).</summary>
    [JsonPropertyName("tx")]
    public long Tx { get; set; }

    /// <summary>Connection string for open/change_database.</summary>
    [JsonPropertyName("cs")]
    public string? ConnectionString { get; set; }

    /// <summary>Database name for change_database.</summary>
    [JsonPropertyName("db")]
    public string? Database { get; set; }

    /// <summary>Isolation level name for begin_tx.</summary>
    [JsonPropertyName("iso")]
    public string? Isolation { get; set; }

    /// <summary>SQL text for execute_*.</summary>
    [JsonPropertyName("sql")]
    public string? Sql { get; set; }

    /// <summary>Command parameters for execute_*.</summary>
    [JsonPropertyName("params")]
    public List<DriverParam>? Params { get; set; }

    /// <summary>Command timeout in seconds (0 = provider default).</summary>
    [JsonPropertyName("timeout")]
    public int Timeout { get; set; }

    /// <summary>SchemaOnly behavior requested from the provider.</summary>
    [JsonPropertyName("schemaOnly")]
    public bool SchemaOnly { get; set; }

    /// <summary>Maximum rows per read_batch response.</summary>
    [JsonPropertyName("max")]
    public int Max { get; set; }

    /// <summary>Driver name reported by pong.</summary>
    [JsonPropertyName("driver")]
    public string? Driver { get; set; }

    /// <summary>Driver host version reported by pong.</summary>
    [JsonPropertyName("version")]
    public string? Version { get; set; }

    /// <summary>Error code for error responses (session_closed, cancelled, busy, open_failed, error).</summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    /// <summary>Human-readable error message.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>Column metadata of the current result set.</summary>
    [JsonPropertyName("cols")]
    public List<DriverColumn>? Cols { get; set; }

    /// <summary>Rows of a batch response (tagged values per column).</summary>
    [JsonPropertyName("rows")]
    public List<List<DriverValue>>? Rows { get; set; }

    /// <summary>Rows affected reported at end of a result/execution (-1 = unknown).</summary>
    [JsonPropertyName("affected")]
    public int? Affected { get; set; }

    /// <summary>Scalar value for execute_scalar responses.</summary>
    [JsonPropertyName("value")]
    public DriverValue? Value { get; set; }

    /// <summary>True when a zero-field result was drained and finished at execute time.</summary>
    [JsonPropertyName("done")]
    public bool Done { get; set; }

    /// <summary>Server version reported by the provider connection at open (DbConnection.ServerVersion).</summary>
    [JsonPropertyName("srv")]
    public string? ServerVersion { get; set; }

    /// <summary>Request named binding (provider-specific; applied by the sidecar command hook, e.g. Oracle BindByName).</summary>
    [JsonPropertyName("bbn")]
    public bool BindByName { get; set; }

    /// <summary>Provider initial LONG fetch size hint (0 = provider default; e.g. Oracle InitialLONGFetchSize).</summary>
    [JsonPropertyName("ilfs")]
    public int InitialLongFetchSize { get; set; }

    /// <summary>Output parameter values (in parameter order) returned after execute_nonquery/execute_scalar.</summary>
    [JsonPropertyName("outs")]
    public List<DriverValue>? Outs { get; set; }
}

/// <summary>One command parameter: name + tagged value (+ optional size/db-type hints).</summary>
public sealed class DriverParam
{
    [JsonPropertyName("n")]
    public string Name { get; set; } = "";

    [JsonPropertyName("v")]
    public DriverValue? Value { get; set; }

    [JsonPropertyName("dbt")]
    public string? DbType { get; set; }

    [JsonPropertyName("size")]
    public int? Size { get; set; }

    /// <summary>Parameter direction: "Input" (default), "Output" or "InputOutput".</summary>
    [JsonPropertyName("dir")]
    public string? Direction { get; set; }
}

/// <summary>Column metadata sent by the sidecar for each result set.</summary>
public sealed class DriverColumn
{
    /// <summary>Column name.</summary>
    [JsonPropertyName("n")]
    public string Name { get; set; } = "";

    /// <summary>CLR field type full name (reader.GetFieldType), or empty when unknown.</summary>
    [JsonPropertyName("t")]
    public string Type { get; set; } = "";

    /// <summary>Provider type name (reader.GetDataTypeName).</summary>
    [JsonPropertyName("dbt")]
    public string DbTypeName { get; set; } = "";

    /// <summary>Nullable when the provider reports it.</summary>
    [JsonPropertyName("nullable")]
    public bool? Nullable { get; set; }

    /// <summary>Numeric scale when the provider reports it (schema table).</summary>
    [JsonPropertyName("scale")]
    public short? Scale { get; set; }
}

/// <summary>
/// One tagged value. Exactly one payload property is set per <see cref="T"/>:
/// null (none), bool (B), i64/ts (I), u64 (U), str/dec/f64/bytes/dt/dto/date/time/guid (S,
/// invariant text; bytes is base64), dt also carries the DateTime kind in K.
/// f64 is stored as round-trip text so NaN/Infinity survive JSON.
/// </summary>
public sealed class DriverValue
{
    /// <summary>Type tag: null, bool, i64, u64, f64, dec, str, bytes, dt, dto, date, time, ts, guid.</summary>
    [JsonPropertyName("t")]
    public string T { get; set; } = "null";

    /// <summary>Text payload (see class summary).</summary>
    [JsonPropertyName("s")]
    public string? S { get; set; }

    /// <summary>Integer payload (i64, ts ticks).</summary>
    [JsonPropertyName("i")]
    public long? I { get; set; }

    /// <summary>Unsigned 64-bit payload.</summary>
    [JsonPropertyName("u")]
    public ulong? U { get; set; }

    /// <summary>Boolean payload.</summary>
    [JsonPropertyName("b")]
    public bool? B { get; set; }

    /// <summary>DateTime kind name for dt values (Utc/Local/Unspecified).</summary>
    [JsonPropertyName("k")]
    public string? K { get; set; }

    /// <summary>Shared null value.</summary>
    public static readonly DriverValue Null = new() { T = "null" };
}

/// <summary>Source-generated JSON metadata for the driver protocol (NativeAOT-safe).</summary>
[JsonSerializable(typeof(DriverMessage))]
[JsonSerializable(typeof(DriverParam))]
[JsonSerializable(typeof(DriverColumn))]
[JsonSerializable(typeof(DriverValue))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
public sealed partial class DriverJsonContext : JsonSerializerContext;

/// <summary>
/// Length-framed transport: [4-byte LE payload length][UTF-8 JSON payload].
/// Works over any duplex stream (process stdio pipes, TCP, anonymous pipes).
/// </summary>
public static class DriverFraming
{
    /// <summary>Maximum accepted frame payload (64 MiB).</summary>
    public const int MaxFrameBytes = 64 * 1024 * 1024;

    private static readonly JsonTypeInfo<DriverMessage> Info = DriverJsonContext.Default.DriverMessage;

    /// <summary>Reads one frame; returns null on clean EOF between frames.</summary>
    public static async Task<DriverMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        var read = 0;
        while (read < header.Length)
        {
            var n = await stream.ReadAsync(header.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return null;
                throw new InvalidDataException("Driver host stream ended inside a frame header.");
            }
            read += n;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"Invalid driver frame length {length}.");

        var payload = new byte[length];
        read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(payload.AsMemory(read, length - read), cancellationToken).ConfigureAwait(false);
            if (n == 0) throw new InvalidDataException("Driver host stream ended inside a frame payload.");
            read += n;
        }

        try
        {
            return JsonSerializer.Deserialize(payload, Info)
                ?? throw new InvalidDataException("Empty driver frame payload.");
        }
        catch (JsonException ex)
        {
            var snippet = Encoding.UTF8.GetString(payload, 0, Math.Min(payload.Length, 220));
            var hex = Convert.ToHexString(payload.AsSpan(0, Math.Min(payload.Length, 160)));
            throw new InvalidDataException(
                $"Bad driver frame ({payload.Length} bytes): {snippet} [{ex.Message}] hex={hex}", ex);
        }
    }

    /// <summary>
    /// Serializes and writes one frame, then flushes it to the wire.
    /// Deliberately synchronous: <c>Process.StandardInput.BaseStream</c> is a
    /// buffered <c>FileStream</c>. Mixing sync <c>Write</c>
    /// (fire-and-forget paths) with async <c>WriteAsync</c> (request path)
    /// let async frames bypass bytes still sitting in the sync buffer, splicing
    /// frames mid-payload (observed live as torn <c>close_exec</c> frames with the
    /// next header inside the previous payload). Write + Flush uses one consistent
    /// path and guarantees the whole frame is on the wire before the caller's
    /// write gate is released. The token intentionally does NOT apply to the write
    /// itself — cancelling mid-frame would desynchronize the stream; callers may
    /// cancel while waiting for the write gate, before any byte is emitted.
    /// </summary>
    public static Task WriteAsync(Stream stream, DriverMessage message, CancellationToken cancellationToken = default)
    {
        Write(stream, message);
        return Task.CompletedTask;
    }

    /// <summary>Synchronous frame write (all write paths route here: build, write, flush).</summary>
    public static void Write(Stream stream, DriverMessage message)
    {
        stream.Write(BuildFrame(message));
        stream.Flush();
    }

    private static byte[] BuildFrame(DriverMessage message)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, Info);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        return frame;
    }
}
