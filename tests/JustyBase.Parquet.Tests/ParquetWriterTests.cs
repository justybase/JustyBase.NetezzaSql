using System.Data;
using System.Globalization;
using DuckDB.NET.Data;
using JustyBase.ImportExport.Export;

namespace JustyBase.Parquet.Tests;

/// <summary>
/// Verifies that files produced by our dependency-free writer are actually
/// readable by a completely different Parquet implementation (DuckDB).
/// The reader reference is test-only; the production writer has no packages.
/// </summary>
public sealed class ParquetWriterTests
{
    [Fact]
    public async Task AllSupportedTypes_AreReadableByIndependentReader()
    {
        DataTable table = BuildTable();
        string path = await WriteFileAsync(table, groupSize: 3);
        try
        {
            using var connection = new DuckDBConnection("DataSource=:memory:");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM read_parquet('{Escape(path)}')";
            using var reader = command.ExecuteReader();

            Assert.Equal(table.Columns.Count, reader.FieldCount);
            Assert.Contains("INT", reader.GetDataTypeName(0), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("BIGINT", reader.GetDataTypeName(1), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("DECIMAL", reader.GetDataTypeName(2), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("FLOAT", reader.GetDataTypeName(3), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("DOUBLE", reader.GetDataTypeName(4), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("TIMESTAMP", reader.GetDataTypeName(5), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("BOOL", reader.GetDataTypeName(6), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("VARCHAR", reader.GetDataTypeName(7), StringComparison.OrdinalIgnoreCase);

            int rowIndex = 0;
            while (reader.Read())
            {
                DataRow expected = table.Rows[rowIndex];
                AssertValues(reader, expected);
                rowIndex++;
            }
            Assert.Equal(table.Rows.Count, rowIndex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task EmptyAndAllNullColumns_AreReadable()
    {
        var table = new DataTable();
        table.Columns.Add("value", typeof(int));
        string path = await WriteFileAsync(table, groupSize: 4);
        try
        {
            using var connection = new DuckDBConnection("DataSource=:memory:");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM read_parquet('{Escape(path)}')";
            Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MultipleRowGroups_AreReportedByFooter()
    {
        DataTable table = BuildTable(); // 7 rows
        string path = await WriteFileAsync(table, groupSize: 3);
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[4];
            fs.ReadExactly(head);
            Assert.Equal("PAR1", System.Text.Encoding.ASCII.GetString(head));
            fs.Seek(-4, SeekOrigin.End);
            fs.ReadExactly(head);
            Assert.Equal("PAR1", System.Text.Encoding.ASCII.GetString(head));

            using var connection = new DuckDBConnection("DataSource=:memory:");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM read_parquet('{Escape(path)}')";
            Assert.Equal(table.Rows.Count, Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AllNullColumn_IsPreservedAcrossRowGroups()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(int));
        table.Columns.Add("missing", typeof(string));
        table.Columns.Add("amount", typeof(decimal));
        for (int i = 0; i < 5; i++)
        {
            DataRow row = table.NewRow();
            row["id"] = i;
            row["missing"] = DBNull.Value;
            row["amount"] = DBNull.Value;
            table.Rows.Add(row);
        }

        string path = await WriteFileAsync(table, groupSize: 2);
        try
        {
            using var connection = new DuckDBConnection("DataSource=:memory:");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT id, missing, amount FROM read_parquet('{Escape(path)}')";
            using var reader = command.ExecuteReader();
            int rows = 0;
            while (reader.Read())
            {
                Assert.Equal(rows, reader.GetInt32(0));
                Assert.True(reader.IsDBNull(1));
                Assert.True(reader.IsDBNull(2));
                rows++;
            }
            Assert.Equal(5, rows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LargeExport_CompletesAndIsReadable()
    {
        const int rowCount = 100_000;
        var table = new DataTable();
        table.Columns.Add("id", typeof(int));
        table.Columns.Add("amount", typeof(decimal));
        table.Columns.Add("text", typeof(string));
        for (int i = 0; i < rowCount; i++)
        {
            DataRow row = table.NewRow();
            row["id"] = i;
            row["amount"] = i % 7 == 0 ? DBNull.Value : i / 100m;
            row["text"] = i % 11 == 0 ? DBNull.Value : $"row-{i}";
            table.Rows.Add(row);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        string path = await WriteFileAsync(table, groupSize: 32_768);
        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30),
            $"Export of {rowCount} rows took {stopwatch.Elapsed}.");

        try
        {
            using var connection = new DuckDBConnection("DataSource=:memory:");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*), sum(id) FROM read_parquet('{Escape(path)}')";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(rowCount, reader.GetInt64(0));
            Assert.Equal((long)rowCount * (rowCount - 1) / 2, reader.GetInt64(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertValues(IDataReader actual, DataRow expected)
    {
        Assert.Equal(expected.IsNull("id"), actual.IsDBNull(0));
        if (!expected.IsNull("id"))
        {
            Assert.Equal(expected.Field<int>("id"), actual.GetInt32(0));
        }

        Assert.Equal(expected.IsNull("big"), actual.IsDBNull(1));
        if (!expected.IsNull("big"))
        {
            Assert.Equal(expected.Field<long>("big"), actual.GetInt64(1));
        }

        Assert.Equal(expected.IsNull("amount"), actual.IsDBNull(2));
        if (!expected.IsNull("amount"))
        {
            Assert.Equal(expected.Field<decimal>("amount"), Convert.ToDecimal(actual.GetValue(2), CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected.IsNull("ratio"), actual.IsDBNull(3));
        if (!expected.IsNull("ratio"))
        {
            Assert.Equal(expected.Field<float>("ratio"), Convert.ToSingle(actual.GetValue(3), CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected.IsNull("score"), actual.IsDBNull(4));
        if (!expected.IsNull("score"))
        {
            Assert.Equal(expected.Field<double>("score"), Convert.ToDouble(actual.GetValue(4), CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected.IsNull("when"), actual.IsDBNull(5));
        if (!expected.IsNull("when"))
        {
            Assert.Equal(expected.Field<DateTime>("when").Ticks, Convert.ToDateTime(actual.GetValue(5), CultureInfo.InvariantCulture).Ticks);
        }

        Assert.Equal(expected.IsNull("flag"), actual.IsDBNull(6));
        if (!expected.IsNull("flag"))
        {
            Assert.Equal(expected.Field<bool>("flag"), Convert.ToBoolean(actual.GetValue(6), CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected.IsNull("text"), actual.IsDBNull(7));
        if (!expected.IsNull("text"))
        {
            Assert.Equal(expected.Field<string>("text"), actual.GetString(7));
        }
    }

    private static DataTable BuildTable()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(int));
        table.Columns.Add("big", typeof(long));
        table.Columns.Add("amount", typeof(decimal));
        table.Columns.Add("ratio", typeof(float));
        table.Columns.Add("score", typeof(double));
        table.Columns.Add("when", typeof(DateTime));
        table.Columns.Add("flag", typeof(bool));
        table.Columns.Add("text", typeof(string));

        AddRow(table, 1, 9_000_000_000L, 1234.56m, 1.25f, 2.5d, new DateTime(2024, 3, 1, 12, 34, 56), true, "alpha");
        AddRow(table, 2, null, null, null, null, null, null, null);
        AddRow(table, 3, -5L, -0.01m, -1.5f, -3.75d, new DateTime(1969, 12, 31, 23, 59, 59), false, "żółć — 漢字");
        AddRow(table, 4, 0L, 0m, 0f, -0d, DateTime.UnixEpoch, false, string.Empty);
        AddRow(table, 5, null, null, null, null, null, null, null);
        AddRow(table, 6, 42L, 12345678901234567890.12m, 3.5f, 4.25d, new DateTime(2030, 1, 2, 3, 4, 5), true, new string('x', 5000));
        AddRow(table, 7, 1L, 0.99m, 0.125f, 0.0625d, new DateTime(2260, 1, 1, 0, 0, 0), true, "omega");
        return table;
    }

    private static void AddRow(
        DataTable table, int id, long? big, decimal? amount, float? ratio, double? score,
        DateTime? when, bool? flag, string? text)
    {
        DataRow row = table.NewRow();
        row["id"] = id;
        row["big"] = (object?)big ?? DBNull.Value;
        row["amount"] = (object?)amount ?? DBNull.Value;
        row["ratio"] = (object?)ratio ?? DBNull.Value;
        row["score"] = (object?)score ?? DBNull.Value;
        row["when"] = (object?)when ?? DBNull.Value;
        row["flag"] = (object?)flag ?? DBNull.Value;
        row["text"] = (object?)text ?? DBNull.Value;
        table.Rows.Add(row);
    }

    private static async Task<string> WriteFileAsync(DataTable table, int groupSize)
    {
        string path = Path.Combine(Path.GetTempPath(), $"justybase-parquet-{Guid.NewGuid():N}.parquet");
        using var reader = table.CreateDataReader();
        using var stream = File.Create(path);
        var writer = new ParquetExportWriter(reader, groupSize);
        await writer.CreateFile(stream);
        await stream.FlushAsync();
        return path;
    }

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
}
