using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace JustyBase.Parquet.Internal;

internal sealed class ColumnChunkMetadata
{
    public long DataPageOffset { get; set; }

    public long TotalUncompressedSize { get; set; }

    public long TotalCompressedSize { get; set; }

    public long NumValues { get; set; }

    public long NullCount { get; set; }
}

internal sealed class RowGroupMetadata
{
    public RowGroupMetadata(ColumnChunkMetadata[] columns)
    {
        Columns = columns;
    }

    public ColumnChunkMetadata[] Columns { get; }

    public long TotalUncompressedSize { get; set; }

    public long TotalCompressedSize { get; set; }

    public long NumRows { get; set; }

    public long FileOffset { get; set; }
}

/// <summary>
/// Writes a flat, all-optional Parquet file with ZSTD-compressed data pages v1.
/// Supports exactly the value kinds used by the export pipeline; no external
/// packages and no dependency on any Parquet library.
/// </summary>
internal sealed class ParquetFileWriter : IDisposable
{
    private static ReadOnlySpan<byte> Magic => "PAR1"u8;

    private readonly Stream _output;
    private readonly IReadOnlyList<ParquetColumnSchema> _columns;
    private readonly List<RowGroupMetadata> _rowGroups = new();

    // Zstd encoders are expensive to create (a native context per instance), so
    // they are pooled and reused across pages and across worker threads. Each
    // encoder resets itself for the next page.
    private readonly ConcurrentBag<ZstandardEncoder> _encoders = new();

    // One body + one compressed buffer per column, reused for every row group.
    // They are indexed by column, so the parallel encode/compress phase touches
    // each buffer from exactly one worker.
    private readonly PooledBuffer[] _pageBodies;
    private readonly PooledBuffer[] _pageCompressed;

    // Pages are encoded and compressed per column, which is independent work; for
    // reasonably sized row groups it is spread across cores. Output order is still
    // strictly by column, so the produced file is byte-identical to the serial path.
    private const int ParallelRowGroupThreshold = 4096;

    private long _position;
    private int _decimalScale;
    private bool _decimalScaleSet;
    private bool _finished;

    public ParquetFileWriter(Stream output, IReadOnlyList<ParquetColumnSchema> columns)
    {
        if (columns.Count == 0)
        {
            throw new ArgumentException("A Parquet file needs at least one column.", nameof(columns));
        }

        _output = output;
        _columns = columns;
        _pageBodies = new PooledBuffer[columns.Count];
        _pageCompressed = new PooledBuffer[columns.Count];
        for (int i = 0; i < columns.Count; i++)
        {
            _pageBodies[i] = new PooledBuffer(4096);
            _pageCompressed[i] = new PooledBuffer(4096);
        }
        _output.Write(Magic);
        _position = Magic.Length;
    }

    public void WriteRowGroup(ColumnBuffer[] buffers, int count)
    {
        if (count <= 0)
        {
            return;
        }

        EnsureDecimalScale(buffers, count);

        int columnCount = _columns.Count;
        var chunks = new ColumnChunkMetadata[columnCount];
        var pages = new PageWork[columnCount];
        for (int i = 0; i < columnCount; i++)
        {
            chunks[i] = new ColumnChunkMetadata
            {
                NumValues = count,
                NullCount = CountNulls(buffers[i].Nulls, count)
            };
        }

        if (columnCount > 1 && count >= ParallelRowGroupThreshold && Environment.ProcessorCount > 1)
        {
            Parallel.For(0, columnCount, i => pages[i] = BuildPage(i, buffers[i], count));
        }
        else
        {
            for (int i = 0; i < columnCount; i++)
            {
                pages[i] = BuildPage(i, buffers[i], count);
            }
        }

        long groupUncompressed = 0;
        long groupCompressed = 0;
        for (int i = 0; i < columnCount; i++)
        {
            chunks[i].DataPageOffset = WritePage(pages[i], chunks[i]);
            groupUncompressed += chunks[i].TotalUncompressedSize;
            groupCompressed += chunks[i].TotalCompressedSize;
        }

        _rowGroups.Add(new RowGroupMetadata(chunks)
        {
            NumRows = count,
            TotalUncompressedSize = groupUncompressed,
            TotalCompressedSize = groupCompressed,
            FileOffset = chunks[0].DataPageOffset
        });
    }

    public void Finish(long numRows)
    {
        if (_finished)
        {
            return;
        }
        _finished = true;

        using var footer = new PooledBuffer(2048);
        var thrift = new ThriftCompactWriter(footer);
        thrift.BeginStruct();
        thrift.WriteI32Field(1, 1); // FileMetaData.version

        thrift.WriteListField(2, ThriftCompactWriter.StructType, _columns.Count + 1);
        thrift.BeginStruct();
        thrift.WriteStringField(4, "schema");
        thrift.WriteI32Field(5, _columns.Count);
        thrift.EndStruct();

        foreach (ParquetColumnSchema column in _columns)
        {
            WriteSchemaElement(thrift, column);
        }

        thrift.WriteI64Field(3, numRows);
        thrift.WriteListField(4, ThriftCompactWriter.StructType, _rowGroups.Count);
        foreach (RowGroupMetadata rowGroup in _rowGroups)
        {
            WriteRowGroup(thrift, rowGroup, _columns);
        }
        thrift.EndStruct();

        _output.Write(footer.WrittenSpan);
        _position += footer.WrittenCount;

        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, footer.WrittenCount);
        _output.Write(length);
        _output.Write(Magic);
    }

    public void Dispose()
    {
        // Caller owns the output stream; only guarantee a valid footer.
        if (!_finished)
        {
            Finish(0);
        }

        foreach (ZstandardEncoder encoder in _encoders)
        {
            encoder.Dispose();
        }
        _encoders.Clear();

        foreach (PooledBuffer buffer in _pageBodies)
        {
            buffer.Dispose();
        }
        foreach (PooledBuffer buffer in _pageCompressed)
        {
            buffer.Dispose();
        }
    }

    private void EnsureDecimalScale(ColumnBuffer[] buffers, int count)
    {
        if (_decimalScaleSet)
        {
            return;
        }
        _decimalScaleSet = true;
        foreach (ColumnBuffer buffer in buffers)
        {
            if (buffer is DecimalColumnBuffer decimalBuffer)
            {
                decimalBuffer.UpdateScale(count);
                _decimalScale = Math.Clamp(decimalBuffer.MaxScale, 0, 28);
                break;
            }
        }
    }

    private static int CountNulls(byte[] nulls, int count)
    {
        int result = 0;
        for (int i = 0; i < count; i++)
        {
            if (nulls[i] == 0)
            {
                result++;
            }
        }
        return result;
    }

    private PageWork BuildPage(int columnIndex, ColumnBuffer buffer, int count)
    {
        PooledBuffer body = _pageBodies[columnIndex];
        body.Reset();
        WriteDefinitionLevels(body, buffer.Nulls, count);
        buffer.EncodeValues(body, count, _decimalScale);
        ReadOnlySpan<byte> uncompressed = body.WrittenSpan;

        int maxCompressedLength = checked((int)ZstandardEncoder.GetMaxCompressedLength(uncompressed.Length));
        PooledBuffer compressed = _pageCompressed[columnIndex];
        compressed.Reset();
        Span<byte> destination = compressed.GetSpan(maxCompressedLength);

        ZstandardEncoder encoder = RentEncoder();
        try
        {
            encoder.Reset();
            OperationStatus status = encoder.Compress(
                uncompressed,
                destination,
                out _,
                out int compressedLength,
                isFinalBlock: true);
            if (status != OperationStatus.Done)
            {
                throw new InvalidOperationException($"Zstandard compression failed with status {status}.");
            }

            compressed.Advance(compressedLength);
            return new PageWork(columnIndex, uncompressed.Length, compressedLength);
        }
        finally
        {
            _encoders.Add(encoder);
        }
    }

    private long WritePage(PageWork page, ColumnChunkMetadata metadata)
    {
        using var header = new PooledBuffer(128);
        var thrift = new ThriftCompactWriter(header);
        thrift.BeginStruct();
        thrift.WriteI32Field(1, 0); // PageHeader.type = DATA_PAGE
        thrift.WriteI32Field(2, page.UncompressedLength);
        thrift.WriteI32Field(3, page.CompressedLength);
        thrift.WriteStructField(5); // data_page_header
        thrift.BeginStruct();
        thrift.WriteI32Field(1, checked((int)metadata.NumValues));
        thrift.WriteI32Field(2, 0); // PLAIN
        thrift.WriteI32Field(3, 3); // RLE definition levels
        thrift.WriteI32Field(4, 3); // RLE repetition levels
        thrift.EndStruct();
        thrift.EndStruct();

        long pageOffset = _position;
        _output.Write(header.WrittenSpan);
        _position += header.WrittenCount;

        _output.Write(_pageCompressed[page.ColumnIndex].WrittenSpan);
        _position += page.CompressedLength;

        metadata.DataPageOffset = pageOffset;
        metadata.TotalUncompressedSize = header.WrittenCount + page.UncompressedLength;
        metadata.TotalCompressedSize = header.WrittenCount + page.CompressedLength;
        return pageOffset;
    }

    private ZstandardEncoder RentEncoder() =>
        _encoders.TryTake(out ZstandardEncoder? encoder) ? encoder : new ZstandardEncoder();

    private sealed class PageWork
    {
        public PageWork(int columnIndex, int uncompressedLength, int compressedLength)
        {
            ColumnIndex = columnIndex;
            UncompressedLength = uncompressedLength;
            CompressedLength = compressedLength;
        }

        public int ColumnIndex { get; }

        public int UncompressedLength { get; }

        public int CompressedLength { get; }
    }

    private void WriteSchemaElement(ThriftCompactWriter thrift, ParquetColumnSchema column)
    {
        thrift.BeginStruct();
        thrift.WriteI32Field(1, PhysicalType(column.Kind));
        if (column.Kind == ParquetColumnKind.Decimal)
        {
            thrift.WriteI32Field(2, 16); // type_length for FIXED_LEN_BYTE_ARRAY
        }
        thrift.WriteI32Field(3, 1); // FieldRepetitionType.OPTIONAL
        thrift.WriteStringField(4, column.Name);

        int? convertedType = column.Kind switch
        {
            ParquetColumnKind.String => 0, // UTF8
            ParquetColumnKind.Decimal => 5, // DECIMAL
            ParquetColumnKind.DateTime => 10, // TIMESTAMP_MICROS
            _ => null
        };
        if (convertedType.HasValue)
        {
            thrift.WriteI32Field(6, convertedType.Value);
        }

        if (column.Kind == ParquetColumnKind.Decimal)
        {
            thrift.WriteI32Field(7, _decimalScale);
            thrift.WriteI32Field(8, 38);
        }

        // LogicalType union (field 10) - also set for forward compatibility.
        thrift.WriteStructField(10);
        thrift.BeginStruct();
        switch (column.Kind)
        {
            case ParquetColumnKind.String:
                thrift.WriteStructField(1); // STRING
                thrift.BeginStruct();
                thrift.EndStruct();
                break;
            case ParquetColumnKind.Decimal:
                thrift.WriteStructField(5); // DECIMAL
                thrift.BeginStruct();
                thrift.WriteI32Field(1, _decimalScale);
                thrift.WriteI32Field(2, 38);
                thrift.EndStruct();
                break;
            case ParquetColumnKind.DateTime:
                thrift.WriteStructField(8); // TIMESTAMP
                thrift.BeginStruct();
                thrift.WriteBoolField(1, false); // wall-clock timestamp, no timezone conversion
                thrift.WriteStructField(2); // TimeUnit
                thrift.BeginStruct();
                thrift.WriteStructField(2); // MICROS
                thrift.BeginStruct();
                thrift.EndStruct();
                thrift.EndStruct();
                thrift.EndStruct();
                break;
        }
        thrift.EndStruct(); // LogicalType union
        thrift.EndStruct(); // SchemaElement
    }

    private static void WriteRowGroup(
        ThriftCompactWriter thrift,
        RowGroupMetadata rowGroup,
        IReadOnlyList<ParquetColumnSchema> columns)
    {
        thrift.BeginStruct();
        thrift.WriteListField(1, ThriftCompactWriter.StructType, rowGroup.Columns.Length);
        for (int i = 0; i < rowGroup.Columns.Length; i++)
        {
            ColumnChunkMetadata chunk = rowGroup.Columns[i];
            ParquetColumnSchema column = columns[i];
            thrift.BeginStruct();
            thrift.WriteI64Field(2, 0); // ColumnChunk.file_offset (deprecated)
            thrift.WriteStructField(3); // meta_data
            thrift.BeginStruct();
            thrift.WriteI32Field(1, PhysicalType(column.Kind));
            thrift.WriteListField(2, ThriftCompactWriter.I32Type, 2);
            thrift.WriteI32(0); // PLAIN
            thrift.WriteI32(3); // RLE (definition levels)
            thrift.WriteListField(3, ThriftCompactWriter.BinaryType, 1);
            thrift.WriteBinary(Encoding.UTF8.GetBytes(column.Name));
            thrift.WriteI32Field(4, 6); // CompressionCodec.ZSTD
            thrift.WriteI64Field(5, chunk.NumValues);
            thrift.WriteI64Field(6, chunk.TotalUncompressedSize);
            thrift.WriteI64Field(7, chunk.TotalCompressedSize);
            thrift.WriteI64Field(9, chunk.DataPageOffset);
            thrift.WriteStructField(12); // statistics
            thrift.BeginStruct();
            thrift.WriteI64Field(3, chunk.NullCount);
            thrift.EndStruct();
            thrift.EndStruct(); // ColumnMetaData
            thrift.EndStruct(); // ColumnChunk
        }
        thrift.WriteI64Field(2, rowGroup.TotalUncompressedSize);
        thrift.WriteI64Field(3, rowGroup.NumRows);
        thrift.WriteI64Field(5, rowGroup.FileOffset);
        thrift.WriteI64Field(6, rowGroup.TotalCompressedSize);
        thrift.EndStruct(); // RowGroup
    }

    private static void WriteDefinitionLevels(PooledBuffer body, byte[] nulls, int count)
    {
        using var levels = new PooledBuffer(Math.Max(16, (count / 8) + 8));

        bool allSame = true;
        for (int i = 1; i < count; i++)
        {
            if (nulls[i] != nulls[0])
            {
                allSame = false;
                break;
            }
        }

        if (allSame)
        {
            WriteUnsignedVarint(levels, (ulong)count << 1); // RLE run, bit width 1
            levels.WriteByte(nulls[0]);
        }
        else
        {
            int groups = (count + 7) / 8;
            WriteUnsignedVarint(levels, (ulong)((groups << 1) | 1)); // bit-packed run
            for (int group = 0; group < groups; group++)
            {
                byte packed = 0;
                int baseIndex = group * 8;
                int remaining = Math.Min(8, count - baseIndex);
                for (int bit = 0; bit < remaining; bit++)
                {
                    if (nulls[baseIndex + bit] != 0)
                    {
                        packed |= (byte)(1 << bit);
                    }
                }
                levels.WriteByte(packed);
            }
        }

        Span<byte> length = body.GetSpan(sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(length, levels.WrittenCount);
        body.Advance(sizeof(int));
        body.WriteRaw(levels.WrittenSpan);
    }

    private static void WriteUnsignedVarint(PooledBuffer buffer, ulong value)
    {
        Span<byte> scratch = stackalloc byte[10];
        int index = 0;
        while (value >= 0x80)
        {
            scratch[index++] = (byte)(value | 0x80);
            value >>= 7;
        }
        scratch[index++] = (byte)value;
        buffer.WriteRaw(scratch[..index]);
    }

    private static int PhysicalType(ParquetColumnKind kind) => kind switch
    {
        ParquetColumnKind.Boolean => 0,
        ParquetColumnKind.Int32 => 1,
        ParquetColumnKind.Int64 => 2,
        ParquetColumnKind.DateTime => 2,
        ParquetColumnKind.Float => 4,
        ParquetColumnKind.Double => 5,
        ParquetColumnKind.Decimal => 7, // FIXED_LEN_BYTE_ARRAY
        _ => 6 // BYTE_ARRAY
    };
}
