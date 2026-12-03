using System.Collections;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// An <see cref="IDbConnection"/> that answers from rows scripted in advance: the catalog without a
/// socket or the provider. A test hands one to <see cref="CatalogConnectionFactory"/>'s connection
/// seam and reads back what was done to it in <see cref="Calls"/>. Its reader reports columns the
/// way the provider's does — the provider's own type names — because that is what
/// <see cref="CatalogConnection.Fetch"/> tells a text BLOB from a VARCHAR by.
/// </summary>
internal sealed class FakeConnection(Func<string, FakeTable?>? answer = null) : IDbConnection
{
    readonly Dictionary<string, FakeTable> scripted = new(StringComparer.Ordinal);

    /// <summary>
    /// Everything done to the connection, its transaction and its commands, in order:
    /// "open", "begin", "command", "execute: …", "rollback", "transaction dispose", "dispose".
    /// </summary>
    public List<string> Calls { get; } = [];

    /// <summary>The commands the connection was asked for, in order.</summary>
    public List<FakeCommand> Commands { get; } = [];

    /// <summary>The transaction that was begun, or null before the first <see cref="BeginTransaction()"/>.</summary>
    public FakeTransaction? Transaction { get; private set; }

    /// <summary>
    /// The transaction behavior the transaction was begun with — the flags the factory handed over — or
    /// null when it was begun without any, which is what must never happen.
    /// </summary>
    public FbTransactionBehavior? Behavior { get; private set; }

    /// <summary>Makes <see cref="Open"/> record the call and then throw this; the connection stays closed.</summary>
    public Exception? OpenError { get; set; }

    /// <summary>Makes <see cref="BeginTransaction()"/> record the call and then throw this.</summary>
    public Exception? BeginTransactionError { get; init; }

    /// <summary>Makes the transaction's <see cref="IDbTransaction.Rollback"/> record the call and then throw this.</summary>
    public Exception? RollbackError { get; set; }

    /// <summary>Makes the transaction's <see cref="IDbTransaction.Dispose"/> record the call and then throw this.</summary>
    public Exception? TransactionDisposeError { get; set; }

    /// <summary>Makes <see cref="Dispose"/> record the call and then throw this; the connection stays as it was.</summary>
    public Exception? DisposeError { get; set; }

    /// <summary>Scripts the rows of exactly this SQL.</summary>
    public FakeConnection Answer(string sql, FakeTable table)
    {
        scripted[sql] = table;
        return this;
    }

    internal FakeTable? TableFor(string sql) =>
        scripted.TryGetValue(sql, out var table) ? table : answer?.Invoke(sql);

    // ---- IDbConnection ----

    string connectionString = "";

    [AllowNull]
    public string ConnectionString
    {
        get => connectionString;
        set => connectionString = value ?? "";
    }

    public int ConnectionTimeout => 0;

    public string Database => "";

    public ConnectionState State { get; private set; }

    public void Open()
    {
        Calls.Add("open");
        if (OpenError is not null)
        {
            throw OpenError;
        }
        State = ConnectionState.Open;
    }

    public void Close()
    {
        Calls.Add("close");
        State = ConnectionState.Closed;
    }

    public void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public IDbTransaction BeginTransaction() => BeginTransaction(IsolationLevel.ReadCommitted);

    /// <summary>Begins the transaction with the options the factory hands over: <see cref="Behavior"/> remembers their flags.</summary>
    public IDbTransaction BeginTransaction(FbTransactionOptions options)
    {
        Behavior = options.TransactionBehavior;
        return BeginTransaction(IsolationLevel.ReadCommitted);
    }

    public IDbTransaction BeginTransaction(IsolationLevel isolationLevel)
    {
        Calls.Add("begin");
        if (BeginTransactionError is not null)
        {
            throw BeginTransactionError;
        }
        return Transaction ??= new FakeTransaction(this, isolationLevel);
    }

    public IDbCommand CreateCommand()
    {
        Calls.Add("command");
        var command = new FakeCommand(this);
        Commands.Add(command);
        return command;
    }

    public void Dispose()
    {
        Calls.Add("dispose");
        if (DisposeError is not null)
        {
            throw DisposeError;
        }
        State = ConnectionState.Closed;
    }
}

/// <summary>The transaction a <see cref="FakeConnection"/> begins; its calls land in the connection's <see cref="FakeConnection.Calls"/>.</summary>
internal sealed class FakeTransaction(FakeConnection connection, IsolationLevel isolationLevel) : IDbTransaction
{
    public IDbConnection? Connection => connection;

    public IsolationLevel IsolationLevel => isolationLevel;

    public void Commit() => connection.Calls.Add("commit");

    public void Rollback()
    {
        connection.Calls.Add("rollback");
        if (connection.RollbackError is not null)
        {
            throw connection.RollbackError;
        }
    }

    public void Dispose()
    {
        connection.Calls.Add("transaction dispose");
        if (connection.TransactionDisposeError is not null)
        {
            throw connection.TransactionDisposeError;
        }
    }
}

/// <summary>A command of a <see cref="FakeConnection"/>: it remembers what it was given and answers from the script.</summary>
internal sealed class FakeCommand(FakeConnection connection) : IDbCommand
{
    /// <summary>The last reader this command produced, so a test can see whether it was closed.</summary>
    public FakeDataReader? Reader { get; private set; }

    string commandText = "";

    [AllowNull]
    public string CommandText
    {
        get => commandText;
        set => commandText = value ?? "";
    }

    public int CommandTimeout { get; set; }

    public CommandType CommandType { get; set; }

    public IDbConnection? Connection { get; set; } = connection;

    public IDbTransaction? Transaction { get; set; }

    public UpdateRowSource UpdatedRowSource { get; set; }

    public IDataParameterCollection Parameters { get; } = new ParameterCollection();

    public void Cancel()
    {
    }

    public IDbDataParameter CreateParameter() => throw new NotSupportedException();

    public int ExecuteNonQuery() => throw new NotSupportedException();

    public IDataReader ExecuteReader() => ExecuteReader(CommandBehavior.Default);

    public IDataReader ExecuteReader(CommandBehavior behavior)
    {
        connection.Calls.Add($"execute: {CommandText}");
        Reader = new FakeDataReader(connection.TableFor(CommandText) ?? FakeTable.Empty);
        return Reader;
    }

    public object? ExecuteScalar() => throw new NotSupportedException();

    public void Prepare()
    {
    }

    public void Dispose() => connection.Calls.Add("command dispose");

    // No parameter is ever given: the catalog queries are constants.
    sealed class ParameterCollection : List<object>, IDataParameterCollection
    {
        public object this[string parameterName]
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void RemoveAt(string parameterName)
        {
        }

        public int IndexOf(string parameterName) => -1;

        public bool Contains(string parameterName) => false;
    }
}

/// <summary>
/// A scripted result set: its columns, typed as the provider reports them, and its rows — one array of
/// cell values per row, null for a NULL. A value the reader cannot convert to its column's type fails
/// the way the provider's would: with an invalid cast.
/// </summary>
internal sealed class FakeTable(params FakeColumn[] columns)
{
    public static readonly FakeTable Empty = new([]);

    public FakeColumn[] Columns { get; } = columns;

    /// <summary>The rows, in the order <see cref="FakeDataReader.Read"/> delivers them.</summary>
    public object?[][] Rows { get; init; } = [];

    /// <summary>
    /// Thrown by the <see cref="FakeDataReader.Read"/> that would deliver row <see cref="ThrowAt"/> —
    /// a server failing a fetch in the middle of a result set.
    /// </summary>
    public Exception? ThrowOnRead { get; init; }

    public int ThrowAt { get; init; } = 1;
}

/// <summary>
/// A column of a <see cref="FakeTable"/>. <see cref="TypeName"/> is the provider's
/// (<c>FbDataReader.GetDataTypeName</c>): a text BLOB reports the .NET type <c>string</c> like a VARCHAR
/// does, and only the type name tells them apart.
/// </summary>
internal sealed record FakeColumn(string Name, string TypeName)
{
    public static FakeColumn Char(string name) => new(name, "CHAR");

    public static FakeColumn VarChar(string name) => new(name, "VARCHAR");

    public static FakeColumn TextBlob(string name) => new(name, "BLOB SUB_TYPE 1");

    public static FakeColumn BinaryBlob(string name) => new(name, "BLOB");

    public static FakeColumn SmallInt(string name) => new(name, "SMALLINT");

    public static FakeColumn Integer(string name) => new(name, "INTEGER");

    public static FakeColumn BigInt(string name) => new(name, "BIGINT");

    public static FakeColumn Boolean(string name) => new(name, "BOOLEAN");

    /// <summary>The .NET type the provider's reader reports for the column (<c>FbDataReader.GetFieldType</c>).</summary>
    public Type ClrType => TypeName switch
    {
        "BLOB" => typeof(byte[]),
        "SMALLINT" => typeof(short),
        "INTEGER" => typeof(int),
        "BIGINT" => typeof(long),
        "BOOLEAN" => typeof(bool),
        _ => typeof(string),
    };
}

/// <summary>The reader over a <see cref="FakeTable"/>; closed readers refuse everything, as the provider's do after a fetch error.</summary>
internal sealed class FakeDataReader(FakeTable table) : IDataReader
{
    int position = -1;

    public bool IsClosed { get; private set; }

    public int Depth => 0;

    public int RecordsAffected => -1;

    public int FieldCount => table.Columns.Length;

    public object this[int i] => GetValue(i);

    public object this[string name] => GetValue(GetOrdinal(name));

    public bool Read()
    {
        CheckOpen();
        if (table.ThrowOnRead is { } error && position + 1 == table.ThrowAt)
        {
            throw error;
        }
        if (position + 1 >= table.Rows.Length)
        {
            return false;
        }
        position++;
        return true;
    }

    public bool NextResult() => false;

    public void Close() => IsClosed = true;

    public void Dispose() => Close();

    public DataTable? GetSchemaTable() => null;

    public IDataReader GetData(int i) => throw new NotSupportedException();

    public string GetName(int i) => table.Columns[i].Name;

    public int GetOrdinal(string name) =>
        Array.FindIndex(table.Columns, column => column.Name == name) is var index and >= 0
            ? index
            : throw new IndexOutOfRangeException($"no column {name}");

    public string GetDataTypeName(int i) => table.Columns[i].TypeName;

    public Type GetFieldType(int i) => table.Columns[i].ClrType;

    public object GetValue(int i)
    {
        CheckOpen();
        if (position < 0)
        {
            throw new InvalidOperationException("no row was read");
        }
        return table.Rows[position][i] ?? DBNull.Value;
    }

    public int GetValues(object[] values)
    {
        for (var i = 0; i < values.Length && i < FieldCount; i++)
        {
            values[i] = GetValue(i);
        }
        return Math.Min(values.Length, FieldCount);
    }

    public bool IsDBNull(int i) => GetValue(i) is DBNull;

    public string GetString(int i) => (string)GetValue(i);

    public long GetBytes(int i, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var bytes = (byte[])GetValue(i);
        if (buffer is null)
        {
            return bytes.Length;
        }
        var count = Math.Min(length, bytes.Length - (int)dataOffset);
        Array.Copy(bytes, (int)dataOffset, buffer, bufferOffset, count);
        return count;
    }

    public long GetChars(int i, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public bool GetBoolean(int i) => Convert.ToBoolean(GetValue(i), CultureInfo.InvariantCulture);

    public byte GetByte(int i) => Convert.ToByte(GetValue(i), CultureInfo.InvariantCulture);

    public char GetChar(int i) => Convert.ToChar(GetValue(i), CultureInfo.InvariantCulture);

    public Guid GetGuid(int i) => (Guid)GetValue(i);

    public short GetInt16(int i) => Convert.ToInt16(GetValue(i), CultureInfo.InvariantCulture);

    public int GetInt32(int i) => Convert.ToInt32(GetValue(i), CultureInfo.InvariantCulture);

    public long GetInt64(int i) => Convert.ToInt64(GetValue(i), CultureInfo.InvariantCulture);

    public float GetFloat(int i) => Convert.ToSingle(GetValue(i), CultureInfo.InvariantCulture);

    public double GetDouble(int i) => Convert.ToDouble(GetValue(i), CultureInfo.InvariantCulture);

    public decimal GetDecimal(int i) => Convert.ToDecimal(GetValue(i), CultureInfo.InvariantCulture);

    public DateTime GetDateTime(int i) => Convert.ToDateTime(GetValue(i), CultureInfo.InvariantCulture);

    void CheckOpen()
    {
        if (IsClosed)
        {
            throw new InvalidOperationException("the reader is closed");
        }
    }
}
