using JustyBase.ImportExport.Export;
using System.Text;

namespace JustyBase.NetezzaSql.Tests;

public sealed class InMemoryDataReaderTests
{
    private static InMemoryDataReader CreateReader() => new(
        ["id", "name", "score", "active", "created"],
        [
            [1L, "ala", 2.5, true, new DateTime(2026, 1, 15, 10, 30, 0)],
            [2L, null, null, false, null],
        ]);

    [Fact]
    public void TypedGettersAndNullHandling()
    {
        using var reader = CreateReader();
        Assert.Equal(5, reader.FieldCount);
        Assert.Equal("id", reader.GetName(0));
        Assert.Equal(typeof(long), reader.GetFieldType(0));
        Assert.Equal(typeof(string), reader.GetFieldType(1));

        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("ala", reader.GetString(1));
        Assert.Equal(2.5, reader.GetDouble(2));
        Assert.True(reader.GetBoolean(3));
        Assert.Equal(new DateTime(2026, 1, 15, 10, 30, 0), reader.GetDateTime(4));
        Assert.False(reader.IsDBNull(1));

        Assert.True(reader.Read());
        Assert.True(reader.IsDBNull(1));
        Assert.True(reader.IsDBNull(2));
        Assert.False(reader.Read());
    }

    [Fact]
    public async Task ParquetExportWriterAcceptsInMemoryReader()
    {
        using var reader = CreateReader();
        using var stream = new MemoryStream();
        await new ParquetExportWriter(reader).CreateFile(stream);

        var bytes = stream.ToArray();
        Assert.True(bytes.Length > 8);
        Assert.Equal("PAR1", Encoding.ASCII.GetString(bytes[0..4]));
        Assert.Equal("PAR1", Encoding.ASCII.GetString(bytes[^4..]));
    }

    [Fact]
    public void CsvExportWriterAcceptsInMemoryReader()
    {
        using var reader = CreateReader();
        using var writer = new StringWriter();
        var written = CsvExportWriter.WriteFromDataReader(writer, reader);
        Assert.Equal(2, written);
        var text = writer.ToString();
        Assert.Contains("ala", text);
    }
}
