using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using System.Text;

namespace JustyBase.Parquet.Internal;

/// <summary>
/// Typed row-group buffer for a single column. Nulls are tracked in a separate
/// byte array (1 = defined, 0 = null) so no nullable value wrappers are needed.
/// </summary>
internal abstract class ColumnBuffer
{
    protected ColumnBuffer(int capacity, bool preferTypedGetter)
    {
        Nulls = new byte[capacity];
        PreferTypedGetter = preferTypedGetter;
    }

    public byte[] Nulls { get; }

    public bool PreferTypedGetter { get; }

    public static ColumnBuffer Create(ParquetColumnKind kind, int capacity)
    {
        return kind switch
        {
            ParquetColumnKind.Int32 => new Int32ColumnBuffer(capacity),
            ParquetColumnKind.Int64 => new Int64ColumnBuffer(capacity),
            ParquetColumnKind.Decimal => new DecimalColumnBuffer(capacity),
            ParquetColumnKind.Float => new FloatColumnBuffer(capacity),
            ParquetColumnKind.Double => new DoubleColumnBuffer(capacity),
            ParquetColumnKind.DateTime => new DateTimeColumnBuffer(capacity),
            ParquetColumnKind.Boolean => new BooleanColumnBuffer(capacity),
            _ => new StringColumnBuffer(capacity)
        };
    }

    public void AddNull(int index)
    {
        Nulls[index] = 0;
    }

    public void Reset()
    {
        Array.Clear(Nulls, 0, Nulls.Length);
    }

    public abstract void ReadValue(IDataReader reader, int ordinal, int index);

    /// <summary>Appends plain-encoded values for the non-null entries [0, count).</summary>
    public abstract void EncodeValues(PooledBuffer buffer, int count, int decimalScale);

    protected static void WriteInt32(PooledBuffer buffer, int value)
    {
        Span<byte> span = buffer.GetSpan(sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(span, value);
        buffer.Advance(sizeof(int));
    }

    protected static void WriteInt64(PooledBuffer buffer, long value)
    {
        Span<byte> span = buffer.GetSpan(sizeof(long));
        BinaryPrimitives.WriteInt64LittleEndian(span, value);
        buffer.Advance(sizeof(long));
    }

    protected static void WriteSingle(PooledBuffer buffer, float value)
    {
        WriteInt32(buffer, BitConverter.SingleToInt32Bits(value));
    }

    protected static void WriteDouble(PooledBuffer buffer, double value)
    {
        WriteInt64(buffer, BitConverter.DoubleToInt64Bits(value));
    }
}

internal sealed class Int32ColumnBuffer : ColumnBuffer
{
    private readonly int[] _values;

    public Int32ColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new int[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetInt32(ordinal);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] != 0)
            {
                WriteInt32(buffer, _values[i]);
            }
        }
    }
}

internal sealed class Int64ColumnBuffer : ColumnBuffer
{
    private readonly long[] _values;

    public Int64ColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new long[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetInt64(ordinal);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] != 0)
            {
                WriteInt64(buffer, _values[i]);
            }
        }
    }
}

internal sealed class FloatColumnBuffer : ColumnBuffer
{
    private readonly float[] _values;

    public FloatColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new float[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetFloat(ordinal);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] != 0)
            {
                WriteSingle(buffer, _values[i]);
            }
        }
    }
}

internal sealed class DoubleColumnBuffer : ColumnBuffer
{
    private readonly double[] _values;

    public DoubleColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new double[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetDouble(ordinal);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] != 0)
            {
                WriteDouble(buffer, _values[i]);
            }
        }
    }
}

internal sealed class BooleanColumnBuffer : ColumnBuffer
{
    private readonly bool[] _values;

    public BooleanColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new bool[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetBoolean(ordinal);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        // Only defined values are present in a PLAIN boolean stream; one bit each,
        // least significant bit first.
        byte bits = 0;
        int bitIndex = 0;
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] == 0)
            {
                continue;
            }
            if (_values[i])
            {
                bits |= (byte)(1 << bitIndex);
            }
            bitIndex++;
            if (bitIndex == 8)
            {
                buffer.WriteByte(bits);
                bits = 0;
                bitIndex = 0;
            }
        }
        if (bitIndex > 0)
        {
            buffer.WriteByte(bits);
        }
    }
}

internal sealed class DateTimeColumnBuffer : ColumnBuffer
{
    private static readonly long UnixEpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private readonly long[] _values;

    public DateTimeColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new long[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        DateTime value = reader.GetDateTime(ordinal);
        // Parquet TIMESTAMP_MICROS: 10 ticks per microsecond.
        _values[index] = (value.Ticks - UnixEpochTicks) / (TimeSpan.TicksPerMillisecond / 1000);
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] != 0)
            {
                WriteInt64(buffer, _values[i]);
            }
        }
    }
}

internal sealed class DecimalColumnBuffer : ColumnBuffer
{
    // 10^0..10^28 all fit in Int128 (max ~1.7e38). Decimal scaling therefore
    // never needs BigInteger in the common path.
    private static readonly Int128[] PowersOf10 = CreatePowersOf10();

    private readonly decimal[] _values;

    public DecimalColumnBuffer(int capacity) : base(capacity, preferTypedGetter: true)
    {
        _values = new decimal[capacity];
    }

    public int MaxScale { get; private set; }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        _values[index] = reader.GetDecimal(ordinal);
        Nulls[index] = 1;
    }

    /// <summary>
    /// Determines the decimal scale for the whole file from the first row group.
    /// </summary>
    public void UpdateScale(int count)
    {
        Span<int> bits = stackalloc int[4];
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] == 0)
            {
                continue;
            }

            decimal.GetBits(_values[i], bits);
            MaxScale = Math.Max(MaxScale, (bits[3] >> 16) & 0x7F);
        }
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        Span<byte> destination = buffer.GetSpan(checked(count * 16));
        Span<int> bits = stackalloc int[4];
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] == 0)
            {
                continue;
            }

            decimal value = _values[i];
            decimal.GetBits(value, bits);
            UInt128 magnitude = (uint)bits[0]
                | ((UInt128)(uint)bits[1] << 32)
                | ((UInt128)(uint)bits[2] << 64);
            Int128 unscaled = (bits[3] & int.MinValue) != 0 ? -(Int128)magnitude : (Int128)magnitude;

            int valueScale = (bits[3] >> 16) & 0x7F;
            if (valueScale != decimalScale)
            {
                unscaled = Rescale(unscaled, valueScale, decimalScale, value);
            }

            BinaryPrimitives.WriteInt128BigEndian(destination.Slice(offset, 16), unscaled);
            offset += 16;
        }
        buffer.Advance(offset);
    }

    private static Int128 Rescale(Int128 unscaled, int valueScale, int targetScale, decimal value)
    {
        try
        {
            if (targetScale > valueScale)
            {
                return checked(unscaled * PowersOf10[targetScale - valueScale]);
            }

            return unscaled / PowersOf10[valueScale - targetScale];
        }
        catch (OverflowException)
        {
            throw new InvalidDataException(
                $"Decimal value {value.ToString(CultureInfo.InvariantCulture)} does not fit into " +
                "Parquet DECIMAL(38, scale) encoded as FIXED_LEN_BYTE_ARRAY(16).");
        }
    }

    private static Int128[] CreatePowersOf10()
    {
        var powers = new Int128[29];
        powers[0] = Int128.One;
        for (int i = 1; i < powers.Length; i++)
        {
            powers[i] = powers[i - 1] * 10;
        }
        return powers;
    }
}

internal sealed class StringColumnBuffer : ColumnBuffer
{
    private readonly string?[] _values;

    public StringColumnBuffer(int capacity) : base(capacity, preferTypedGetter: false)
    {
        _values = new string?[capacity];
    }

    public override void ReadValue(IDataReader reader, int ordinal, int index)
    {
        string? value = PreferTypedGetter
            ? reader.GetString(ordinal)
            : reader.GetValue(ordinal)?.ToString();
        _values[index] = value;
        Nulls[index] = 1;
    }

    public override void EncodeValues(PooledBuffer buffer, int count, int decimalScale)
    {
        for (int i = 0; i < count; i++)
        {
            if (Nulls[i] == 0)
            {
                continue;
            }

            string value = _values[i] ?? string.Empty;
            int byteCount = Encoding.UTF8.GetByteCount(value);
            Span<byte> span = buffer.GetSpan(sizeof(int) + byteCount);
            BinaryPrimitives.WriteInt32LittleEndian(span, byteCount);
            int written = Encoding.UTF8.GetBytes(value, span[sizeof(int)..]);
            buffer.Advance(sizeof(int) + written);
        }
    }
}
