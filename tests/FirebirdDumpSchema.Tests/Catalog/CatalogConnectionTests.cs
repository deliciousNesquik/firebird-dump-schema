using System.Data;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="CatalogConnection"/> over a <see cref="FakeConnection"/>: <see cref="CatalogConnection.Fetch"/>
/// runs the SQL on the connection's transaction, materializes every row before it returns — BLOBs as raw
/// bytes, everything else as the provider's value — and <see cref="CatalogConnection.Dispose"/> rolls the
/// transaction back and lets the connection go, whatever the rollback does. The connection is opened the
/// way a run opens it, over the seam, once per test; it is disposed and the seam restored after the test.
/// </summary>
public class CatalogConnectionTests : IDisposable
{
    const string Sql = "select rdb$relation_name, rdb$description, rdb$relation_type from rdb$relations";

    static readonly byte[] Source = "begin select 1; end"u8.ToArray();

    static readonly Settings Settings = new("alias", null, null, null, "UTF8", null, "read-committed");

    readonly SeamScope seam;
    readonly FakeConnection fake = new();
    readonly CatalogConnection connection;

    public CatalogConnectionTests()
    {
        seam = new SeamScope(fake);
        connection = CatalogConnectionFactory.Open(Settings);
        fake.Calls.Clear();
    }

    public void Dispose()
    {
        connection.Dispose();
        seam.Dispose();
    }

    // A result set of the query: the three columns, the rows given.
    static FakeTable Names(params object?[][] rows) => new(
        FakeColumn.VarChar("RDB$RELATION_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Integer("RDB$RELATION_TYPE"))
    {
        Rows = rows,
    };

    // The same, with a server failing the fetch of the second row.
    static FakeTable Failing(Exception error, params object?[][] rows) => new(
        FakeColumn.VarChar("RDB$RELATION_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Integer("RDB$RELATION_TYPE"))
    {
        Rows = rows,
        ThrowOnRead = error,
    };

    // -- Fetch --

    [Fact]
    public void Fetch_materializes_every_row_before_it_returns()
    {
        fake.Answer(Sql, Names(["T", Source, 0], ["U", null, 1], ["V", new byte[0], 5]));
        var rows = connection.Fetch(Sql);
        Assert.Equal(["T", "U", "V"], rows.Select(row => row.Text("RDB$RELATION_NAME")));
        Assert.Equal([0, 1, 5], rows.Select(row => row.Int("RDB$RELATION_TYPE")));
        // The reader is done and closed by then: nothing streams, the rows stand on their own.
        Assert.True(fake.Commands.Single().Reader!.IsClosed);
        Assert.Equal("begin select 1; end", rows[0].Text("RDB$DESCRIPTION"));
        Assert.Equal("", rows[2].Text("RDB$DESCRIPTION"));
    }

    [Fact]
    public void Fetch_of_an_empty_result_is_empty()
    {
        fake.Answer(Sql, Names());
        Assert.Empty(connection.Fetch(Sql));
    }

    [Fact]
    public void Fetch_runs_the_sql_on_the_connection_and_its_transaction()
    {
        connection.Fetch(Sql);
        var command = fake.Commands.Single();
        Assert.Equal(Sql, command.CommandText);
        Assert.Same(fake, command.Connection);
        Assert.Same(fake.Transaction, command.Transaction);
        Assert.Equal(["command", $"execute: {Sql}", "command dispose"], fake.Calls);
    }

    [Fact]
    public void Fetch_reads_a_text_blob_as_raw_bytes_and_a_varchar_as_the_providers_string()
    {
        // A text BLOB reports the .NET type string like a VARCHAR does; the provider's type name tells them
        // apart. The BLOB's bytes are taken raw, before the provider decodes them — it substitutes instead of
        // failing on undecodable bytes.
        fake.Answer(Sql, Names(["T", Source, 0]));
        var row = connection.Fetch(Sql).Single();
        Assert.Equal(Source, row.Bytes("RDB$DESCRIPTION"));
        Assert.Equal("begin select 1; end", row.Text("RDB$DESCRIPTION"));
        Assert.Equal("T", row.Text("RDB$RELATION_NAME"));
    }

    [Fact]
    public void Fetch_reads_a_binary_blob_as_bytes()
    {
        fake.Answer(Sql, new FakeTable(FakeColumn.BinaryBlob("DATA")) { Rows = [[new byte[] { 0x00, 0xFF, 0x80 }], [null]] });
        var rows = connection.Fetch(Sql);
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x80 }, rows[0].Bytes("DATA"));
        Assert.Null(rows[1].Bytes("DATA"));
    }

    [Fact]
    public void Fetch_keeps_nulls_null_and_their_columns_present()
    {
        fake.Answer(Sql, Names((object?[])[null, null, null]));
        var row = connection.Fetch(Sql).Single();
        Assert.Equal((null, null, null, null, null),
            (row.Text("RDB$RELATION_NAME"), row.Bytes("RDB$DESCRIPTION"), row.Short("RDB$RELATION_TYPE"),
             row.Int("RDB$RELATION_TYPE"), row.Long("RDB$RELATION_TYPE")));
        Assert.True(row.Has("RDB$RELATION_NAME"));
    }

    [Fact]
    public void Columns_are_looked_up_ignoring_case()
    {
        // SQL identifiers fold to upper case; a query may spell a column any way it likes. Still ordinal, never culture-aware.
        fake.Answer(Sql, Names(["T", null, 0]));
        var row = connection.Fetch(Sql).Single();
        Assert.Equal("T", row.Text("rdb$relation_name"));
        Assert.True(row.Has("Rdb$Relation_Name"));
    }

    [Fact]
    public void A_fetch_error_in_the_middle_leaves_no_partial_rows_and_closes_the_reader()
    {
        // After a failed fetch the provider's reader is dead: no partial rows are ever handed out.
        var failure = new InvalidOperationException("Cannot transliterate character between character sets");
        fake.Answer(Sql, Failing(failure, ["T", Source, 0], ["U", Source, 1], ["V", Source, 2]));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => connection.Fetch(Sql)));
        Assert.True(fake.Commands.Single().Reader!.IsClosed);
    }

    [Fact]
    public void Fetch_refuses_a_column_selected_twice()
    {
        // Two columns of one name would silently overwrite each other; the query has to alias one of them.
        // Refused before any row is read, empty results included.
        fake.Answer(Sql, new FakeTable(FakeColumn.VarChar("NAME"), FakeColumn.VarChar("name")));
        var ex = Assert.Throws<InvalidOperationException>(() => connection.Fetch(Sql));
        Assert.Equal("column \"name\" is selected twice; alias one of them", ex.Message);
        Assert.True(fake.Commands.Single().Reader!.IsClosed);
    }

    [Fact]
    public void Fetch_after_Dispose_is_refused()
    {
        fake.Answer(Sql, Names());
        connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => connection.Fetch(Sql));
    }

    // -- Dispose --

    [Fact]
    public void Dispose_rolls_back_then_disposes_the_transaction_and_the_connection()
    {
        fake.Answer(Sql, Names(["T", null, 0]));
        connection.Fetch(Sql);
        connection.Dispose();
        Assert.Equal(["command", $"execute: {Sql}", "command dispose", "rollback", "transaction dispose", "dispose"], fake.Calls);
        Assert.Equal(ConnectionState.Closed, fake.State);
    }

    [Fact]
    public void Dispose_once_however_often_it_is_called()
    {
        connection.Dispose();
        connection.Dispose();
        Assert.Equal(1, fake.Calls.Count(call => call == "rollback"));
        Assert.Equal(1, fake.Calls.Count(call => call == "dispose"));
    }

    [Fact]
    public void Dispose_lets_the_connection_go_even_when_the_transactions_disposal_fails()
    {
        // The same event as a failed rollback — the server-side release of a read-only transaction —
        // retried by the disposal: nothing to protect, and the attachment must still be let go of.
        fake.RollbackError = new InvalidOperationException("connection lost");
        fake.TransactionDisposeError = new InvalidOperationException("connection lost");
        connection.Dispose();
        Assert.Equal(["rollback", "transaction dispose", "dispose"], fake.Calls);
        Assert.Equal(ConnectionState.Closed, fake.State);
    }

    [Fact]
    public void Dispose_lets_the_connection_go_even_when_the_rollback_fails()
    {
        // Read-only: a rollback that fails has nothing to protect, and the connection's disposal releases
        // whatever the server still holds.
        fake.RollbackError = new InvalidOperationException("connection lost");
        connection.Dispose();
        Assert.Equal(["rollback", "transaction dispose", "dispose"], fake.Calls);
    }
}
