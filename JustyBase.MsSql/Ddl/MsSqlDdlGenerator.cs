using System.Text;
using JustyBase.MsSql.Models;

namespace JustyBase.MsSql.Ddl;

/// <summary>
/// Generates SQL Server CREATE TABLE statements from a neutral metadata snapshot:
/// bracket-quoted identifiers, IDENTITY(seed, increment), NOT NULL and DEFAULT
/// clauses when known, and a table-level PRIMARY KEY constraint.
/// </summary>
public static class MsSqlDdlGenerator
{
    /// <summary>Builds a CREATE TABLE statement for the given table.</summary>
    public static string CreateTable(MsSqlSchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ");
        if (!string.IsNullOrWhiteSpace(table.Database))
        {
            sb.Append(QuoteIdentifier(table.Database));
            sb.Append('.');
        }
        if (!string.IsNullOrWhiteSpace(table.Schema))
        {
            sb.Append(QuoteIdentifier(table.Schema));
            sb.Append('.');
        }
        sb.Append(QuoteIdentifier(table.Name));

        var columns = table.Columns ?? [];
        var primaryKeys = columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToArray();

        sb.Append(" (\n  ");
        for (var i = 0; i < columns.Count; i++)
        {
            if (i > 0)
                sb.Append(",\n  ");
            var column = columns[i];
            sb.Append(QuoteIdentifier(column.Name));
            if (!string.IsNullOrWhiteSpace(column.DataType))
            {
                sb.Append(' ');
                sb.Append(column.DataType.Trim());
            }
            if (column.IsIdentity)
            {
                sb.Append($" IDENTITY({column.IdentitySeed},{column.IdentityIncrement})");
            }
            if (!column.Nullable || column.IsPrimaryKey)
                sb.Append(" NOT NULL");
            if (column.DefaultValue is not null)
            {
                sb.Append(" DEFAULT ");
                sb.Append(column.DefaultValue);
            }
        }

        if (primaryKeys.Length > 0)
        {
            sb.Append(",\n  CONSTRAINT ");
            sb.Append(QuoteIdentifier("PK_" + table.Name));
            sb.Append(" PRIMARY KEY (");
            sb.Append(string.Join(", ", primaryKeys.Select(QuoteIdentifier)));
            sb.Append(')');
        }

        sb.Append("\n)");
        return sb.ToString();
    }

    /// <summary>Quotes a SQL Server identifier with square brackets.</summary>
    public static string QuoteIdentifier(string value)
        => "[" + value.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
