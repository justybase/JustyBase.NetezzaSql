#pragma warning disable CS8765 // fake ADO.NET nullability mirrors runtime signatures loosely
using System.Collections;
using System.Data;
using System.Data.Common;
using JustyBase.Core.Execution;

namespace JustyBase.NetezzaSql.Tests;

/// <summary>
/// Regression tests for the single-active-operation guard retry: when a previous
/// statement on a session-owned connection is still unwinding its abort, drivers
/// (Netezza) reject the next execute with "already has an active operation …
/// concurrent commands". The backend must wait and retry on the SAME connection
/// (reconnecting would destroy session state such as temp tables), and surface
/// the error only after the retry budget is exhausted.
/// </summary>
public sealed class DbConnectionStatementBackendActiveOperationTests
{
    private const string ActiveOperationMessage =
        "The connection already has an active operation (SELECT 1). " +
        "NzConnection does not support concurrent commands on one connection; " +
        "close the active reader or wait for the running command to finish.";

    private static async Task<List<SqlExecutionEvent>> RunAsync(ISqlExecutionBackend backend, string sql)
    {
        var runner = new SqlExecutionRunner(backend);
        var events = new List<SqlExecutionEvent>();
        await foreach (var ev in runner.RunStreamingAsync(new SqlExecutionRequest([sql])))
        {
            if (ev is SqlExecutionEvent.Failed failed)
                throw failed.Error;
            events.Add(ev);
        }
        return events;
    }

    [Fact]
    public async Task Priming_RetriesActiveOperationOnSameConnection()
    {
        var connection = new FakeConnection
        {
            FailReaderTimes = 3,
            Rows = [new object?[] { 1L }, new object?[] { 2L }],
        };
        var factoryCalls = 0;
        var backend = new DbConnectionStatementBackend(
            () => { factoryCalls++; return connection; },
            new DbConnectionStatementBackendOptions
            {
                OwnsConnection = false,
                ActiveOperationRetryAttempts = 5,
                ActiveOperationRetryDelayMs = 1,
            });

        var events = await RunAsync(backend, "SELECT v FROM t");

        var rows = events.OfType<SqlExecutionEvent.Batch>().SelectMany(b => b.Rows).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(4, connection.ReaderAttempts); // 3 rejections + success
        Assert.Equal(1, factoryCalls); // same connection, no reconnect
    }

    [Fact]
    public async Task Priming_GivesUpAfterRetryBudgetExhausted()
    {
        var connection = new FakeConnection { FailReaderTimes = int.MaxValue };
        var backend = new DbConnectionStatementBackend(
            () => connection,
            new DbConnectionStatementBackendOptions
            {
                OwnsConnection = false,
                ActiveOperationRetryAttempts = 2,
                ActiveOperationRetryDelayMs = 1,
            });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(backend, "SELECT v FROM t"));
        Assert.Contains("active operation", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, connection.ReaderAttempts); // initial + 2 retries
    }

    [Fact]
    public async Task NonQuery_RetriesActiveOperation()
    {
        var connection = new FakeConnection { FailNonQueryTimes = 2, Affected = 1 };
        var backend = new DbConnectionStatementBackend(
            () => connection,
            new DbConnectionStatementBackendOptions
            {
                OwnsConnection = false,
                UseNonQueryWhen = _ => true,
                ActiveOperationRetryAttempts = 5,
                ActiveOperationRetryDelayMs = 1,
            });

        var events = await RunAsync(backend, "UPDATE t SET v = 1");

        var batch = Assert.Single(events.OfType<SqlExecutionEvent.Batch>());
        Assert.Equal(1, batch.RecordsAffected);
        Assert.Equal(3, connection.NonQueryAttempts);
    }

    [Fact]
    public async Task Priming_UnrelatedInvalidOperation_IsNotRetried()
    {
        var connection = new FakeConnection { FailReaderTimes = int.MaxValue, FailureMessage = "some other invalid state" };
        var backend = new DbConnectionStatementBackend(
            () => connection,
            new DbConnectionStatementBackendOptions
            {
                OwnsConnection = false,
                ActiveOperationRetryAttempts = 5,
                ActiveOperationRetryDelayMs = 1,
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(backend, "SELECT v FROM t"));
        Assert.Equal(1, connection.ReaderAttempts);
    }

    private sealed class FakeConnection : DbConnection
    {
        public int FailReaderTimes;
        public int FailNonQueryTimes;
        public int ReaderAttempts;
        public int NonQueryAttempts;
        public int Affected = 1;
        public object?[][] Rows = [];
        public string FailureMessage = ActiveOperationMessage;
        public (string Name, Type Type)[] Columns = [("v", typeof(long))];

        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "fake";
        public override ConnectionState State => ConnectionState.Open;
        public override void Open() { }
        public override void Close() { }
        public override void ChangeDatabase(string databaseName) { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new FakeCommand(this);
    }

    private sealed class FakeCommand(FakeConnection connection) : DbCommand
    {
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => new FakeParameterCollection();
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParameter();

        private DbDataReader OpenReader()
        {
            connection.ReaderAttempts++;
            if (connection.ReaderAttempts <= connection.FailReaderTimes)
            {
                throw new InvalidOperationException(connection.FailureMessage);
            }

            return new FakeReader(connection);
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => OpenReader();

        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
            => Task.FromResult(OpenReader());

        public override int ExecuteNonQuery()
        {
            connection.NonQueryAttempts++;
            if (connection.NonQueryAttempts <= connection.FailNonQueryTimes)
            {
                throw new InvalidOperationException(ActiveOperationMessage);
            }

            return connection.Affected;
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
            => Task.FromResult(ExecuteNonQuery());

        public override object? ExecuteScalar() => throw new NotSupportedException();
    }

    private sealed class FakeParameterCollection : DbParameterCollection
    {
        private readonly List<object> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => this;
        public override int Add(object value) { _items.Add(value); return _items.Count - 1; }
        public override void AddRange(Array values) { }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains(value);
        public override bool Contains(string value) => false;
        public override void CopyTo(Array array, int index) { }
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf(value);
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object value) => _items.Insert(index, value);
        public override void Remove(object value) => _items.Remove(value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) { }
        protected override DbParameter GetParameter(int index) => (DbParameter)_items[index];
        protected override DbParameter GetParameter(string parameterName) => throw new NotSupportedException();
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) { }
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override int Size { get; set; }
        public override string SourceColumn { get; set; } = string.Empty;
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeReader(FakeConnection connection) : DbDataReader
    {
        private int _position = -1;

        public override int FieldCount => connection.Columns.Length;
        public override int Depth => 0;
        public override bool HasRows => connection.Rows.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override IEnumerator GetEnumerator() => throw new NotSupportedException();

        public override bool Read()
        {
            _position++;
            return _position < connection.Rows.Length;
        }

        public override bool NextResult() => false;
        public override void Close() { }
        public override string GetName(int ordinal) => connection.Columns[ordinal].Name;
        public override string GetDataTypeName(int ordinal) => connection.Columns[ordinal].Type.Name.ToUpperInvariant();
        public override Type GetFieldType(int ordinal) => connection.Columns[ordinal].Type;
        public override int GetOrdinal(string name)
        {
            for (int i = 0; i < connection.Columns.Length; i++)
            {
                if (string.Equals(connection.Columns[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            }

            return -1;
        }

        public override object GetValue(int ordinal) => connection.Rows[_position][ordinal] ?? DBNull.Value;
        public override bool IsDBNull(int ordinal) => connection.Rows[_position][ordinal] is null;

        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override string GetString(int ordinal) => throw new NotSupportedException();
        public override int GetValues(object[] values) => throw new NotSupportedException();
    }
}
