#pragma warning disable CS8765 // Fake provider setters coalesce AllowNull base parameters.
using System.Collections;
using System.Data;
using System.Data.Common;

namespace JustyBase.DriverIpc.Tests;

/// <summary>
/// Multi-result coverage: the fake provider returns two result sets; the
/// producer turns the boundary into a meta frame and the host reader must
/// surface it through NextResult without losing rows.
/// </summary>
public sealed class FakeProviderTests
{
    [Fact]
    public async Task ReadsMultipleResultSets()
    {
        await using var host = await LoopbackTestHost.StartAsync(() => new FakeConnection());
        await using var connection = new RemoteDbConnection(host.Client, "fake");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "fake multi";
        await using var reader = await command.ExecuteReaderAsync();

        Assert.Equal(1, reader.FieldCount);
        Assert.Equal("A", reader.GetName(0));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.False(await reader.ReadAsync());

        Assert.True(await reader.NextResultAsync());
        Assert.Equal("B", reader.GetName(0));
        Assert.True(await reader.ReadAsync());
        Assert.Equal("x", reader.GetString(0));
        Assert.False(await reader.ReadAsync());
        Assert.False(await reader.NextResultAsync());
    }

    [Fact]
    public async Task OutputParameterValueCopiesBackAfterNonQuery()
    {
        await using var host = await LoopbackTestHost.StartAsync(() => new FakeConnection());
        await using var connection = new RemoteDbConnection(host.Client, "fake");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "fake proc";
        var output = command.CreateParameter();
        output.ParameterName = "p_out";
        output.Direction = ParameterDirection.Output;
        command.Parameters.Add(output);

        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        Assert.Equal("out-result", output.Value);
    }

    private sealed class FakeConnection : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;

        public override string ConnectionString { get; set; } = "";
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1";
        public override ConnectionState State => _state;

        public override void Open() => _state = ConnectionState.Open;
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new FakeCommand(this);
    }

    private sealed class FakeCommand(FakeConnection connection) : DbCommand
    {
        private readonly FakeParams _params = new();

        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; } = 30;
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override UpdateRowSource UpdatedRowSource { get; set; }
        public override bool DesignTimeVisible { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => _params;
        protected override DbParameter CreateDbParameter() => new FakeParameter();
        public override void Cancel() { }
        public override void Prepare() { }
        public override int ExecuteNonQuery()
        {
            foreach (DbParameter p in Parameters)
            {
                if (p.Direction != ParameterDirection.Input)
                    p.Value = "out-result";
            }
            return 1;
        }
        public override object? ExecuteScalar() => null;

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
            new FakeReader(
            [
                ([("A", typeof(int))], [[1], [2]]),
                ([("B", typeof(string))], [["x"]]),
            ]);
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = "";
        public override int Size { get; set; }
        public override string SourceColumn { get; set; } = "";
        public override bool SourceColumnNullMapping { get; set; }
        public override DataRowVersion SourceVersion { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() => DbType = DbType.Object;
    }

    private sealed class FakeParams : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];

        public override int Count => _items.Count;
        public override object SyncRoot => this;
        public override bool IsFixedSize => false;
        public override bool IsReadOnly => false;
        public override bool IsSynchronized => false;

        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (var v in values) _items.Add((DbParameter)v); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string parameterName) => IndexOf(parameterName) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) =>
            _items.FindIndex(p => string.Equals(p.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase));
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }

    private sealed class FakeReader(
        IReadOnlyList<(IReadOnlyList<(string Name, Type Type)> Cols, object?[][] Rows)> results) : DbDataReader
    {
        private int _result;
        private int _row = -1;

        public override int Depth => 0;
        public override int FieldCount => results[_result].Cols.Count;
        public override bool HasRows => results[_result].Rows.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read() => ++_row < results[_result].Rows.Length;

        public override bool NextResult()
        {
            if (_result + 1 >= results.Count) return false;
            _result++;
            _row = -1;
            return true;
        }

        public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetValue(ordinal));
        public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal));
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
            throw new NotSupportedException();
        public override char GetChar(int ordinal) => Convert.ToChar(GetValue(ordinal));
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
            throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetValue(ordinal));
        public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetValue(ordinal));
        public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal));
        public override Type GetFieldType(int ordinal) => results[_result].Cols[ordinal].Type;
        public override float GetFloat(int ordinal) => Convert.ToSingle(GetValue(ordinal));
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal)!;
        public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal));
        public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal));
        public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal));
        public override string GetName(int ordinal) => results[_result].Cols[ordinal].Name;
        public override int GetOrdinal(string name)
        {
            for (var i = 0; i < FieldCount; i++)
                if (results[_result].Cols[i].Name == name) return i;
            throw new IndexOutOfRangeException(name);
        }
        public override string GetString(int ordinal) => (string)GetValue(ordinal)!;
        public override object GetValue(int ordinal) => results[_result].Rows[_row][ordinal]!;
        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < count; i++) values[i] = GetValue(i);
            return count;
        }
        public override bool IsDBNull(int ordinal) => results[_result].Rows[_row][ordinal] is null;
        public override System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();
    }
}
