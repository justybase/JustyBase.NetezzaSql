using System.Buffers;

namespace JustyBase.Parquet.Internal;

/// <summary>
/// Growable, array-pooled byte buffer implementing <see cref="IBufferWriter{T}"/>.
/// Avoids per-page allocations while still exposing a contiguous span for compression.
/// </summary>
internal sealed class PooledBuffer : IBufferWriter<byte>, IDisposable
{
    private byte[] _buffer;
    private int _written;

    public PooledBuffer(int initialCapacity = 4096)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(16, initialCapacity));
    }

    public int WrittenCount => _written;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public void Advance(int count)
    {
        if ((uint)count > (uint)(_buffer.Length - _written))
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }
        _written += count;
    }

    public void WriteByte(byte value)
    {
        Span<byte> span = GetSpan(1);
        span[0] = value;
        Advance(1);
    }

    public void WriteRaw(ReadOnlySpan<byte> data)
    {
        data.CopyTo(GetSpan(data.Length));
        Advance(data.Length);
    }

    public void Reset() => _written = 0;

    private void EnsureCapacity(int sizeHint)
    {
        int needed = _written + Math.Max(1, sizeHint);
        if (needed <= _buffer.Length)
        {
            return;
        }

        int newSize = _buffer.Length;
        while (newSize < needed)
        {
            newSize = newSize < 1024 * 1024 ? newSize * 2 : newSize + (1024 * 1024);
        }

        byte[] replacement = ArrayPool<byte>.Shared.Rent(newSize);
        _buffer.AsSpan(0, _written).CopyTo(replacement);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = replacement;
    }

    public void Dispose()
    {
        byte[] buffer = _buffer;
        _buffer = Array.Empty<byte>();
        _written = 0;
        ArrayPool<byte>.Shared.Return(buffer);
    }
}
