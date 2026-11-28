using System.Text;

namespace JustyBase.Parquet.Internal;

/// <summary>
/// Minimal writer for the Apache Thrift *compact* protocol, which is the
/// serialization used by Parquet page headers and file metadata. Only the
/// primitives needed by the Parquet thrift structs are implemented.
/// </summary>
internal sealed class ThriftCompactWriter
{
    public const byte BoolTrue = 1;
    public const byte BoolFalse = 2;
    public const byte ByteType = 3;
    public const byte I16Type = 4;
    public const byte I32Type = 5;
    public const byte I64Type = 6;
    public const byte DoubleType = 7;
    public const byte BinaryType = 8;
    public const byte ListType = 9;
    public const byte StructType = 12;

    private readonly PooledBuffer _buffer;
    private readonly Stack<short> _fieldStack = new();
    private short _lastFieldId;

    public ThriftCompactWriter(PooledBuffer buffer)
    {
        _buffer = buffer;
    }

    public PooledBuffer Buffer => _buffer;

    public void BeginStruct()
    {
        _fieldStack.Push(_lastFieldId);
        _lastFieldId = 0;
    }

    public void EndStruct()
    {
        _buffer.WriteByte(0);
        _lastFieldId = _fieldStack.Count > 0 ? _fieldStack.Pop() : (short)0;
    }

    public void WriteFieldHeader(short id, byte type)
    {
        int delta = id - _lastFieldId;
        if (delta > 0 && delta <= 15)
        {
            _buffer.WriteByte((byte)((delta << 4) | type));
        }
        else
        {
            _buffer.WriteByte(type);
            WriteI16(id);
        }
        _lastFieldId = id;
    }

    public void WriteBoolField(short id, bool value) => WriteFieldHeader(id, value ? BoolTrue : BoolFalse);

    public void WriteBoolValue(bool value) => _buffer.WriteByte(value ? (byte)1 : (byte)2);

    public void WriteByteField(short id, byte value)
    {
        WriteFieldHeader(id, ByteType);
        _buffer.WriteByte(value);
    }

    public void WriteI16Field(short id, short value)
    {
        WriteFieldHeader(id, I16Type);
        WriteI16(value);
    }

    public void WriteI32Field(short id, int value)
    {
        WriteFieldHeader(id, I32Type);
        WriteI32(value);
    }

    public void WriteI64Field(short id, long value)
    {
        WriteFieldHeader(id, I64Type);
        WriteI64(value);
    }

    public void WriteBinaryField(short id, ReadOnlySpan<byte> value)
    {
        WriteFieldHeader(id, BinaryType);
        WriteBinary(value);
    }

    public void WriteStringField(short id, string value)
    {
        WriteFieldHeader(id, BinaryType);
        WriteString(value);
    }

    /// <summary>Opens a nested struct field; call BeginStruct/EndStruct around its body.</summary>
    public void WriteStructField(short id) => WriteFieldHeader(id, StructType);

    public void WriteListField(short id, byte elementType, int count)
    {
        WriteFieldHeader(id, ListType);
        WriteListBegin(elementType, count);
    }

    public void WriteListBegin(byte elementType, int count)
    {
        if (count <= 14)
        {
            _buffer.WriteByte((byte)((count << 4) | elementType));
        }
        else
        {
            _buffer.WriteByte((byte)(0xF0 | elementType));
            WriteVarint((ulong)count);
        }
    }

    public void WriteBinary(ReadOnlySpan<byte> value)
    {
        WriteVarint((ulong)value.Length);
        _buffer.WriteRaw(value);
    }

    public void WriteString(string value)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (maxBytes <= 256)
        {
            Span<byte> scratch = stackalloc byte[256];
            int written = Encoding.UTF8.GetBytes(value, scratch);
            WriteBinary(scratch[..written]);
            return;
        }

        WriteBinary(Encoding.UTF8.GetBytes(value));
    }

    public void WriteI16(short value) => WriteVarint(ZigZag32(value));

    public void WriteI32(int value) => WriteVarint(ZigZag32(value));

    public void WriteI64(long value) => WriteVarint(ZigZag64(value));

    public void WriteVarint(ulong value)
    {
        Span<byte> scratch = stackalloc byte[10];
        int index = 0;
        while (value >= 0x80)
        {
            scratch[index++] = (byte)(value | 0x80);
            value >>= 7;
        }
        scratch[index++] = (byte)value;
        _buffer.WriteRaw(scratch[..index]);
    }

    private static ulong ZigZag32(int value) => (uint)((value << 1) ^ (value >> 31));

    private static ulong ZigZag64(long value) => (ulong)((value << 1) ^ (value >> 63));
}
