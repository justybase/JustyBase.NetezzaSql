using System.Data;
using JustyBase.Parquet.Internal;

namespace JustyBase.Parquet;

/// <summary>
/// Dependency-free Parquet export for <see cref="IDataReader"/> sources.
/// Produces a flat schema of optional columns, ZSTD-compressed data pages and
/// one row group per <c>rowGroupSize</c> rows.
/// </summary>
public static class ParquetDataReaderWriter
{
    public static Task WriteAsync(
        IDataReader reader,
        Stream output,
        int rowGroupSize = 32_768,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowGroupSize);

        // The whole write runs off the caller's context so UI threads stay responsive.
        return Task.Run(() => Write(reader, output, rowGroupSize, cancellationToken), cancellationToken);
    }

    private static void Write(IDataReader reader, Stream output, int rowGroupSize, CancellationToken cancellationToken)
    {
        int fieldCount = reader.FieldCount;
        if (fieldCount == 0)
        {
            throw new InvalidDataException("Cannot export a result set with no columns to Parquet.");
        }

        var kinds = new ParquetColumnKind[fieldCount];
        var schema = new ParquetColumnSchema[fieldCount];
        for (int i = 0; i < fieldCount; i++)
        {
            kinds[i] = MapKind(reader.GetFieldType(i));
            schema[i] = new ParquetColumnSchema(reader.GetName(i), kinds[i]);
        }

        using var writer = new ParquetFileWriter(output, schema);
        var buffers = new ColumnBuffer[fieldCount];
        for (int i = 0; i < fieldCount; i++)
        {
            buffers[i] = ColumnBuffer.Create(kinds[i], rowGroupSize);
        }

        int index = 0;
        long totalRows = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < fieldCount; i++)
            {
                if (reader.IsDBNull(i))
                {
                    buffers[i].AddNull(index);
                }
                else
                {
                    buffers[i].ReadValue(reader, i, index);
                }
            }

            index++;
            totalRows++;
            if (index == rowGroupSize)
            {
                writer.WriteRowGroup(buffers, index);
                index = 0;
                foreach (ColumnBuffer buffer in buffers)
                {
                    buffer.Reset();
                }
            }
        }

        if (index > 0)
        {
            writer.WriteRowGroup(buffers, index);
        }

        writer.Finish(totalRows);
    }

    private static ParquetColumnKind MapKind(Type type)
    {
        if (type == typeof(int))
        {
            return ParquetColumnKind.Int32;
        }
        if (type == typeof(long))
        {
            return ParquetColumnKind.Int64;
        }
        if (type == typeof(decimal))
        {
            return ParquetColumnKind.Decimal;
        }
        if (type == typeof(float))
        {
            return ParquetColumnKind.Float;
        }
        if (type == typeof(double))
        {
            return ParquetColumnKind.Double;
        }
        if (type == typeof(DateTime))
        {
            return ParquetColumnKind.DateTime;
        }
        if (type == typeof(bool))
        {
            return ParquetColumnKind.Boolean;
        }
        return ParquetColumnKind.String;
    }
}
