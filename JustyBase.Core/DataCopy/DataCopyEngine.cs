using System.Data.Common;
using JustyBase.Core.Database;

namespace JustyBase.Core.DataCopy;

/// <summary>How a replace-target copy clears an existing target table.</summary>
public enum DataCopyReplaceMode
{
    /// <summary>DELETE FROM inside the copy transaction (target identity/statistics survive).</summary>
    DeleteRows,

    /// <summary>DROP TABLE before creating the target anew (desktop dialog behavior).</summary>
    DropTable,
}

/// <summary>Whether the copy transaction is mandatory or best-effort.</summary>
public enum DataCopyTransactionMode
{
    /// <summary>Fail when the target cannot begin a transaction (Avalonia behavior).</summary>
    Required,

    /// <summary>Copy without a transaction when BEGIN is rejected (desktop behavior, e.g. Access).</summary>
    BestEffort,
}

/// <summary>Options for <see cref="DataCopyEngine.CopyAsync"/>.</summary>
public sealed class DataCopyCopyOptions
{
    public required EngineKind TargetKind { get; init; }
    public required string TargetSchema { get; init; }
    public required string TargetTable { get; init; }
    public bool TargetExists { get; init; }
    public bool CreateTarget { get; init; }
    public bool ReplaceTarget { get; init; }
    public DataCopyReplaceMode ReplaceMode { get; init; } = DataCopyReplaceMode.DeleteRows;
    public DataCopyTransactionMode TransactionMode { get; init; } = DataCopyTransactionMode.Required;
    public Func<string, string> Quote { get; init; } = DataCopySqlBuilder.QuoteIdentifier;
    public int ProgressStride { get; init; } = 250;

    /// <summary>Invoked every <see cref="ProgressStride"/> copied rows (and once at the end when
    /// <see cref="ReportFinalProgress"/> is set).</summary>
    public Func<long, Task>? Progress { get; init; }

    /// <summary>Also invoke <see cref="Progress"/> with the final row count after commit.</summary>
    public bool ReportFinalProgress { get; init; }

    /// <summary>Per-cell conversion hook: (raw value, aligned conversion string, target kind).
    /// Null binds raw reader values (Avalonia behavior).</summary>
    public Func<object?, string?, EngineKind, object?>? ConvertValue { get; init; }

    public int CreateTimeoutSeconds { get; init; } = 120;
    public int DropTimeoutSeconds { get; init; } = 120;
    public int DeleteTimeoutSeconds { get; init; } = 300;
    public int InsertTimeoutSeconds { get; init; } = 120;
}

/// <summary>
/// Streaming copy engine shared by both hosts: reads rows from an already-open source
/// reader and inserts them, parameter-bound, into the target table on an already-open
/// target connection. Values never pass through a UI. The target table can be created
/// from the mapped column types (<see cref="DataCopyColumn.TargetType"/> verbatim);
/// an existing target is cleared according to <see cref="DataCopyCopyOptions.ReplaceMode"/>
/// and rows are inserted in one transaction (rollback on any failure).
/// Connection lifetime stays with the host: the engine neither opens nor closes connections
/// and does not dispose the source reader.
/// </summary>
public static class DataCopyEngine
{
    public static async Task<long> CopyAsync(
        DbDataReader sourceReader,
        DbConnection targetConnection,
        IReadOnlyList<DataCopyColumn> columns,
        IReadOnlyList<int> sourceOrdinals,
        IReadOnlyList<string?>? conversions,
        DataCopyCopyOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceReader);
        ArgumentNullException.ThrowIfNull(targetConnection);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(sourceOrdinals);
        ArgumentNullException.ThrowIfNull(options);
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one mapped column is required.", nameof(columns));
        }
        if (sourceOrdinals.Count != columns.Count)
        {
            throw new ArgumentException("Source ordinals must align with the mapped columns.", nameof(sourceOrdinals));
        }
        if (conversions is not null && conversions.Count != columns.Count)
        {
            throw new ArgumentException("Conversions must align with the mapped columns.", nameof(conversions));
        }

        string qualified = DataCopySqlBuilder.Qualify(options.Quote, options.TargetSchema, options.TargetTable);
        bool targetExists = options.TargetExists;

        if (targetExists && options.ReplaceTarget && options.ReplaceMode == DataCopyReplaceMode.DropTable)
        {
            await ExecuteAsync(targetConnection, $"DROP TABLE {qualified}", options.DropTimeoutSeconds, null, cancellationToken)
                .ConfigureAwait(false);
            targetExists = false;
        }

        if (!targetExists)
        {
            if (!options.CreateTarget)
            {
                throw new InvalidOperationException(
                    $"Target table {options.TargetSchema}.{options.TargetTable} does not exist.");
            }

            string createSql = DataCopySqlBuilder.BuildCreateTable(
                options.TargetSchema, options.TargetTable, columns, options.Quote);
            await ExecuteAsync(targetConnection, createSql, options.CreateTimeoutSeconds, null, cancellationToken)
                .ConfigureAwait(false);
        }

        DbTransaction? transaction = null;
        try
        {
            transaction = await targetConnection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (options.TransactionMode == DataCopyTransactionMode.BestEffort)
        {
            transaction = null;
        }

        long copied = 0;
        try
        {
            bool replacing = options.TargetExists && !(options.ReplaceTarget && options.ReplaceMode == DataCopyReplaceMode.DropTable);
            if (replacing && options.ReplaceTarget)
            {
                await ExecuteAsync(targetConnection, $"DELETE FROM {qualified}", options.DeleteTimeoutSeconds, transaction, cancellationToken)
                    .ConfigureAwait(false);
            }

            string insertSql = DataCopySqlBuilder.BuildInsert(
                options.TargetSchema, options.TargetTable, columns, options.TargetKind, options.Quote);

            await using var insert = targetConnection.CreateCommand();
            insert.CommandText = insertSql;
            if (transaction is not null) insert.Transaction = transaction;
            insert.CommandTimeout = options.InsertTimeoutSeconds;

            var parameters = new DbParameter[columns.Count];
            for (var index = 0; index < columns.Count; index++)
            {
                var parameter = insert.CreateParameter();
                parameter.ParameterName = $"p{index}";
                insert.Parameters.Add(parameter);
                parameters[index] = parameter;
            }

            while (await sourceReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var index = 0; index < columns.Count; index++)
                {
                    var sourceIndex = sourceOrdinals[index];
                    object? raw = sourceIndex < 0 || sourceIndex >= sourceReader.FieldCount || sourceReader.IsDBNull(sourceIndex)
                        ? null
                        : sourceReader.GetValue(sourceIndex);
                    object? value = options.ConvertValue is null
                        ? raw
                        : options.ConvertValue(raw, conversions?[index], options.TargetKind);
                    parameters[index].Value = value ?? DBNull.Value;
                }

                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                copied++;
                if (options.ProgressStride > 0 && copied % options.ProgressStride == 0 && options.Progress is not null)
                {
                    await options.Progress(copied).ConfigureAwait(false);
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (transaction is not null)
            {
                try { await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false); }
                catch (Exception) { /* rollback failure must not mask the copy failure */ }
            }
            throw;
        }
        finally
        {
            transaction?.Dispose();
        }

        if (options.ReportFinalProgress && options.Progress is not null)
        {
            await options.Progress(copied).ConfigureAwait(false);
        }

        return copied;
    }

    private static async Task ExecuteAsync(
        DbConnection connection, string sql, int timeoutSeconds, DbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null) command.Transaction = transaction;
        if (timeoutSeconds > 0) command.CommandTimeout = timeoutSeconds;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
