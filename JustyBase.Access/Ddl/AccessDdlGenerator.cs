using System.Text;
using JustyBase.Access.Models;

namespace JustyBase.Access.Ddl;

/// <summary>
/// Generates Access/Jet CREATE TABLE statements from a neutral metadata snapshot:
/// bracket-quoted identifiers, NOT NULL clauses when known, and a table-level
/// PRIMARY KEY constraint. Mirrors the Avalonia Access plugin renderer.
/// </summary>
public static class AccessDdlGenerator
{
    /// <summary>Builds a CREATE TABLE statement for the given table.</summary>
    public static string CreateTable(AccessSchemaTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ");
        sb.Append(QuoteIdentifier(table.Name));
        sb.Append(" (");

        var columns = table.Columns ?? [];
        if (columns.Count == 0)
        {
            sb.Append("\n    [ID] LONG\n);");
            return sb.ToString();
        }

        var primaryKeys = columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToArray();

        sb.Append("\n  ");
        for (var i = 0; i < columns.Count; i++)
        {
            if (i > 0)
                sb.Append(",\n  ");
            var column = columns[i];
            sb.Append(QuoteIdentifier(column.Name));
            sb.Append(' ');
            sb.Append(string.IsNullOrWhiteSpace(column.DataType) ? "TEXT" : column.DataType.Trim());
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

        sb.Append("\n);");
        return sb.ToString();
    }

    /// <summary>Quotes an Access/Jet identifier with square brackets.</summary>
    public static string QuoteIdentifier(string value)
        => "[" + value.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
