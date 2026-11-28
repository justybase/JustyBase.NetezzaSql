using System.Data;
using JustyBase.Parquet;

namespace JustyBase.ImportExport.Export;

/// <summary>
/// Thin adapter over the self-contained, dependency-free Parquet writer.
/// The constructor and <see cref="CreateFile"/> signature are kept for the
/// existing export call sites; all format logic lives in JustyBase.Parquet.
/// </summary>
public sealed class ParquetExportWriter(IDataReader rdr, int groupSize = 32_768)
{
    private readonly IDataReader _rdr = rdr;
    private readonly int _groupSize = groupSize;

    public Task CreateFile(Stream fileStream) =>
        ParquetDataReaderWriter.WriteAsync(_rdr, fileStream, _groupSize);
}
