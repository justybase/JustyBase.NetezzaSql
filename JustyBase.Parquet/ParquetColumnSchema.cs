namespace JustyBase.Parquet;

/// <summary>
/// CLR value kinds supported by the self-contained Parquet writer. These are
/// exactly the kinds produced by the tabular export pipeline (plus the generic
/// string fallback used for any other IDataReader type).
/// </summary>
public enum ParquetColumnKind
{
    Int32,
    Int64,
    Decimal,
    Float,
    Double,
    DateTime,
    Boolean,
    String
}

/// <summary>Describes one leaf column of the flat Parquet schema.</summary>
public sealed class ParquetColumnSchema
{
    public ParquetColumnSchema(string name, ParquetColumnKind kind)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Kind = kind;
    }

    public string Name { get; }

    public ParquetColumnKind Kind { get; }
}
