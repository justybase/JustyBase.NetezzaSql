using JustyBase.Core.DataCopy;
using JustyBase.Core.Database;
using Microsoft.Data.Sqlite;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>Shared data-copy engine (both hosts): SQL building, type mapping,
/// mapping resolution, value conversion and the streaming copy over SQLite.</summary>
public sealed class DataCopyEngineTests
{
    private static string Quote(string name) => $"\"{name}\"";

    [Fact]
    public void CreateTableUsesResolvedTargetTypesAndNullability()
    {
        var columns = new[]
        {
            new DataCopyColumn("ID", "ID", "INTEGER", "INTEGER", Nullable: false),
            new DataCopyColumn("NAME", "NAME", "VARCHAR(64)", "VARCHAR(64)", Nullable: true),
        };

        string sql = DataCopySqlBuilder.BuildCreateTable("APP", "COPY", columns, Quote);

        Assert.Equal("CREATE TABLE \"APP\".\"COPY\" (\"ID\" INTEGER NOT NULL, \"NAME\" VARCHAR(64));", sql);
    }

    [Fact]
    public void InsertUsesTargetColumnNamesAndKindPlaceholders()
    {
        var columns = new[]
        {
            new DataCopyColumn("SOURCE_ID", "ID", "INTEGER", "INTEGER", Nullable: false),
            new DataCopyColumn("SOURCE_NAME", "NAME", "VARCHAR(64)", "VARCHAR(64)", Nullable: true),
        };

        Assert.Equal(
            "INSERT INTO \"APP\".\"COPY\" (\"ID\", \"NAME\") VALUES (@p0, @p1)",
            DataCopySqlBuilder.BuildInsert("APP", "COPY", columns, EngineKind.PostgreSql, Quote));
        Assert.Equal(
            "INSERT INTO \"APP\".\"COPY\" (\"ID\", \"NAME\") VALUES (?, ?)",
            DataCopySqlBuilder.BuildInsert("APP", "COPY", columns, EngineKind.Db2, Quote));
        Assert.Equal(
            "INSERT INTO \"APP\".\"COPY\" (\"ID\", \"NAME\") VALUES (:p0, :p1)",
            DataCopySqlBuilder.BuildInsert("APP", "COPY", columns, EngineKind.Oracle, Quote));
    }

    [Theory]
    [InlineData("INTEGER", EngineKind.Db2, "INTEGER")]
    [InlineData("BIGINT", EngineKind.PostgreSql, "BIGINT")]
    [InlineData("NUMERIC(18, 4)", EngineKind.Db2, "NUMERIC(18, 4)")]
    [InlineData("VARCHAR(255)", EngineKind.Sqlite, "VARCHAR(255)")]
    [InlineData("DOUBLE PRECISION", EngineKind.Netezza, "DOUBLE")]
    [InlineData("BOOLEAN", EngineKind.Db2, "SMALLINT")]
    [InlineData("BOOLEAN", EngineKind.PostgreSql, "BOOLEAN")]
    [InlineData("BYTEA", EngineKind.PostgreSql, "BYTEA")]
    [InlineData("TIMESTAMP", EngineKind.Sqlite, "TEXT")]
    [InlineData("CLOB", EngineKind.Db2, "CLOB")]
    [InlineData("CLOB", EngineKind.PostgreSql, "TEXT")]
    [InlineData("SOMETHING_NEW", EngineKind.Db2, "VARCHAR(4000)")]
    [InlineData("SOMETHING_NEW", EngineKind.Sqlite, "TEXT")]
    public void TypeMappingIsPortable(string sourceType, EngineKind targetKind, string expected)
    {
        Assert.Equal(expected, DataCopySqlBuilder.MapType(sourceType, targetKind));
    }

    [Fact]
    public void QualifyOmitsAnEmptySchema()
    {
        Assert.Equal("\"COPY\"", DataCopySqlBuilder.Qualify(Quote, "", "COPY"));
        Assert.Equal("\"APP\".\"COPY\"", DataCopySqlBuilder.Qualify(Quote, "APP", "COPY"));
    }

    [Fact]
    public void MapColumnsByName_SkipsUnknownColumnsWithWarning()
    {
        var source = new[]
        {
            new DataCopySourceColumn(0, "ID", "INTEGER", false),
            new DataCopySourceColumn(1, "EXTRA", "TEXT", true),
        };
        var target = new[] { new DataCopySourceColumn(0, "id", "BIGINT", false) };
        var warnings = new List<string>();

        var mapped = DataCopyMapping.MapColumnsByName(source, target, targetExists: true, warnings);

        var column = Assert.Single(mapped);
        Assert.Equal("id", column.TargetName);
        Assert.Equal("BIGINT", column.TargetType);
        Assert.Contains(warnings, w => w.Contains("EXTRA", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolveMappings_AppliesOverridesAndConversions()
    {
        var source = new[]
        {
            new DataCopySourceColumn(0, "ID", "INTEGER", false),
            new DataCopySourceColumn(1, "NAME", "", true),
        };
        var mappings = new[]
        {
            new DataCopyColumnMapping(0, "person_id", "integer", "BIGINT"),
            new DataCopyColumnMapping(1, null, "text", null),
        };

        var resolved = DataCopyMapping.ResolveMappings(source, mappings);

        Assert.Equal("person_id", resolved.Columns[0].TargetName);
        Assert.Equal("BIGINT", resolved.Columns[0].TargetType);
        Assert.Equal([0, 1], resolved.SourceOrdinals);
        Assert.Equal("VARCHAR(255)", resolved.Columns[1].TargetType); // empty source type fallback
        Assert.Equal(["integer", "text"], resolved.Conversions);
    }

    [Theory]
    [InlineData("integer", EngineKind.Sqlite, "42", 42L)]
    [InlineData("text", EngineKind.Sqlite, 42, "42")]
    [InlineData("automatic", EngineKind.Sqlite, 42, 42L)]
    public void ValueConverter_ConvertsWireValues(string conversion, EngineKind kind, object raw, object? expected)
    {
        Assert.Equal(expected, DataCopyValueConverter.Convert(raw, conversion, kind));
    }

    [Fact]
    public void ValueConverter_DecimalParsesInvariantly()
    {
        Assert.Equal(1.5m, DataCopyValueConverter.Convert("1.5", "decimal", EngineKind.Sqlite));
    }

    [Fact]
    public void ValueConverter_BooleanMapsOracleToNumbers()
    {
        Assert.Equal(1, DataCopyValueConverter.Convert(true, "boolean", EngineKind.Oracle));
        Assert.Equal(false, DataCopyValueConverter.Convert(false, "boolean", EngineKind.Sqlite));
        Assert.Null(DataCopyValueConverter.Convert(null, "integer", EngineKind.Sqlite));
    }

    private static (SqliteConnection Source, SqliteConnection Target) CreatePair()
    {
        var source = new SqliteConnection("Data Source=:memory:");
        source.Open();
        using (var cmd = source.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE people (id INTEGER, name TEXT); INSERT INTO people VALUES (1, 'ala'), (2, 'bob');";
            cmd.ExecuteNonQuery();
        }
        var target = new SqliteConnection("Data Source=:memory:");
        target.Open();
        return (source, target);
    }

    [Fact]
    public async Task CopyAsync_CreatesTargetAndCopiesRowsParameterBound()
    {
        var (source, target) = CreatePair();
        using var _s = source;
        using var _t = target;

        await using var select = source.CreateCommand();
        select.CommandText = "SELECT id, name FROM people ORDER BY id";
        await using var reader = await select.ExecuteReaderAsync();

        var sourceColumns = new[]
        {
            new DataCopySourceColumn(0, "id", "INTEGER", false),
            new DataCopySourceColumn(1, "name", "TEXT", true),
        };
        var resolved = DataCopyMapping.ResolveMappings(
            sourceColumns, DataCopyMapping.AutomaticMappings(sourceColumns));
        var progress = new List<long>();

        long copied = await DataCopyEngine.CopyAsync(reader, target, resolved.Columns, resolved.SourceOrdinals, resolved.Conversions,
            new DataCopyCopyOptions
            {
                TargetKind = EngineKind.Sqlite,
                TargetSchema = "main",
                TargetTable = "people_copy",
                CreateTarget = true,
                ProgressStride = 1,
                Progress = n => { progress.Add(n); return Task.CompletedTask; },
                ConvertValue = DataCopyValueConverter.Convert,
            });

        Assert.Equal(2, copied);
        Assert.Equal([1L, 2L], progress);
        using var check = target.CreateCommand();
        check.CommandText = "SELECT name FROM people_copy WHERE id = 2";
        Assert.Equal("bob", check.ExecuteScalar());
    }

    [Fact]
    public async Task CopyAsync_ReplaceDeleteClearsExistingRowsInTransaction()
    {
        var (source, target) = CreatePair();
        using var _s = source;
        using var _t = target;
        using (var cmd = target.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE people_copy (id INTEGER, name TEXT); INSERT INTO people_copy VALUES (99, 'old');";
            cmd.ExecuteNonQuery();
        }

        await using var select = source.CreateCommand();
        select.CommandText = "SELECT id, name FROM people ORDER BY id";
        await using var reader = await select.ExecuteReaderAsync();

        var columns = new[]
        {
            new DataCopyColumn("id", "id", "INTEGER", "INTEGER", false),
            new DataCopyColumn("name", "name", "TEXT", "TEXT", true),
        };

        long copied = await DataCopyEngine.CopyAsync(reader, target, columns, [0, 1], null,
            new DataCopyCopyOptions
            {
                TargetKind = EngineKind.Sqlite,
                TargetSchema = "main",
                TargetTable = "people_copy",
                TargetExists = true,
                ReplaceTarget = true,
                ReplaceMode = DataCopyReplaceMode.DeleteRows,
            });

        Assert.Equal(2, copied);
        using var check = target.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM people_copy";
        Assert.Equal(2L, Convert.ToInt64(check.ExecuteScalar()));
    }

    [Fact]
    public async Task CopyAsync_FailureRollsBack()
    {
        var (_, target) = CreatePair();
        using var _t = target;
        using (var cmd = target.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE people_copy (id INTEGER NOT NULL, name TEXT NOT NULL);";
            cmd.ExecuteNonQuery();
        }

        // Second source row has a NULL name, which the NOT NULL target rejects mid-copy.
        using var source = new SqliteConnection("Data Source=:memory:");
        source.Open();
        using (var cmd = source.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE src (id INTEGER, name TEXT); INSERT INTO src VALUES (1, 'ala'), (2, NULL);";
            cmd.ExecuteNonQuery();
        }

        await using var select = source.CreateCommand();
        select.CommandText = "SELECT id, name FROM src ORDER BY id";
        await using var reader = await select.ExecuteReaderAsync();

        var columns = new[]
        {
            new DataCopyColumn("id", "id", "INTEGER", "INTEGER", false),
            new DataCopyColumn("name", "name", "TEXT", "TEXT", false),
        };

        await Assert.ThrowsAnyAsync<Exception>(() => DataCopyEngine.CopyAsync(reader, target, columns, [0, 1], null,
            new DataCopyCopyOptions
            {
                TargetKind = EngineKind.Sqlite,
                TargetSchema = "main",
                TargetTable = "people_copy",
                TargetExists = true,
            }));

        using var check = target.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM people_copy";
        Assert.Equal(0L, Convert.ToInt64(check.ExecuteScalar()));
    }
}
