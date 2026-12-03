using System.Collections;
using System.Data;
using System.Reflection;
using System.Text;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="CatalogConnectionFactory"/>: the connection string it builds — the settings in, nothing
/// else, never a default password — the transaction options of every isolation (read-only, NO WAIT,
/// never a WAIT), the character set → encoding table checked against the provider's own, and
/// <see cref="CatalogConnectionFactory.Open"/> over the connection seam. Nothing here opens a socket:
/// the provider parses and validates a connection string when <see cref="FbConnection"/> is given one.
/// </summary>
public class CatalogConnectionFactoryTests
{
    static readonly Settings Base = new("alias", null, null, null, "UTF8", null, "read-committed");

    // The built string, read back the way the provider reads it.
    static FbConnectionStringBuilder Parse(string connectionString) => new() { ConnectionString = connectionString };

    // -- connection string --

    [Fact]
    public void Connection_string_carries_the_settings_and_nothing_else()
    {
        var settings = new Settings("host/3050:alias", "SYSDBA", "pw", "RDONLY", "WIN1251", "UTF8", "snapshot");
        var raw = CatalogConnectionFactory.ConnectionString(settings);
        var parsed = Parse(raw);
        Assert.Equal(("host/3050:alias", "SYSDBA", "pw", "RDONLY", "WIN1251"),
            (parsed.Database, parsed.UserID, parsed.Password, parsed.Role, parsed.Charset));
        // The fallback charset is the second connection's, not this one's; the isolation belongs to the
        // transaction, not to the string.
        Assert.DoesNotContain("utf8", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isolation", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Connection_string_disables_pooling()
    {
        // A dump holds one attachment for one run and lets go of it; a pool would keep it attached afterwards.
        Assert.False(Parse(CatalogConnectionFactory.ConnectionString(Base)).Pooling);
    }

    [Fact]
    public void Connection_string_never_carries_a_default_user_password_or_role()
    {
        var raw = CatalogConnectionFactory.ConnectionString(Base);
        var parsed = Parse(raw);
        Assert.Equal(("", "", ""), (parsed.UserID, parsed.Password, parsed.Role));
        Assert.DoesNotContain("masterkey", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user id=", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password=", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("role name=", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_password_with_connection_string_syntax_survives()
    {
        // The provider splits the string on ";" and quotes values with ";" or quotes in them.
        const string password = "p;ss\"w'ord=data source=x";
        Assert.Equal(password, Parse(CatalogConnectionFactory.ConnectionString(Base with { Password = password })).Password);
    }

    [Theory]
    [InlineData("alias", "localhost", "alias")]
    [InlineData("/var/lib/firebird/data/db.fdb", "localhost", "/var/lib/firebird/data/db.fdb")]
    [InlineData("C:\\data\\db.fdb", "localhost", "C:\\data\\db.fdb")]
    [InlineData("host:alias", "host", "alias")]
    [InlineData("host/30550:/db/db.fdb", "host", "/db/db.fdb")]
    [InlineData("server:C:\\data\\db.fdb", "server", "C:\\data\\db.fdb")]
    public void The_database_value_keeps_its_host_and_a_bare_one_goes_to_the_local_server(string database, string host, string name)
    {
        // The provider splits "host:database" and "host/port:database" out of the database value when it
        // parses the string (the port comes with the same match). The managed provider speaks TCP only — there
        // is no local transport the way fbclient had — so a value without a host needs one: the local server.
        var connection = new FbConnection(CatalogConnectionFactory.ConnectionString(Base with { Database = database }));
        Assert.Equal((host, name), (connection.DataSource, connection.Database));
    }

    [Fact]
    public void A_connection_string_without_a_data_source_is_refused_by_the_provider()
    {
        // Why the factory sets one: the provider validates the string when it is set, and a data source is required.
        var withoutHost = new FbConnectionStringBuilder { Database = "alias", Charset = "UTF8" }.ConnectionString;
        Assert.Throws<ArgumentException>(() => new FbConnection(withoutHost));
    }

    [Fact]
    public void The_provider_accepts_the_connection_string_of_a_minimal_run()
    {
        var connection = new FbConnection(CatalogConnectionFactory.ConnectionString(Base));
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    // -- transaction options --

    [Theory]
    [InlineData("read-committed", FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait)]
    [InlineData("read-consistency", FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.ReadConsistency | FbTransactionBehavior.NoWait)]
    [InlineData("snapshot", FbTransactionBehavior.Read | FbTransactionBehavior.Concurrency | FbTransactionBehavior.NoWait)]
    public void Transaction_options_are_read_only_and_no_wait_in_every_level(string isolation, FbTransactionBehavior expected)
    {
        // Exact equality: no Wait (the provider sends isc_tpb_nowait only when asked), no Write, no Consistency
        // (snapshot table stability blocks writers) and no NoRecVersion (fails on a record being modified).
        var options = CatalogConnectionFactory.TransactionOptions(isolation);
        Assert.Equal(expected, options.TransactionBehavior);
        Assert.Null(options.WaitTimeout);
        Assert.Empty(options.LockTables);
        Assert.Null(options.SnapshotAtNumber);
    }

    [Fact]
    public void An_unknown_isolation_is_refused()
    {
        // Settings resolve the isolation before the factory sees it; anything else is a programming error, never a default.
        Assert.Throws<ArgumentException>(() => CatalogConnectionFactory.TransactionOptions("serializable"));
    }

    // -- character sets --

    [Fact]
    public void Every_character_set_the_provider_knows_resolves_to_an_encoding()
    {
        // GetEncoding throws for a name it does not know; code pages only exist once the provider of them is registered.
        Assert.Equal(30, CatalogConnectionFactory.Charsets.Length);
        foreach (var charset in CatalogConnectionFactory.Charsets)
        {
            Assert.NotNull(CatalogConnectionFactory.EncodingFor(charset));
        }
        Assert.Equal(65001, CatalogConnectionFactory.EncodingFor("UTF8").CodePage);
        Assert.Equal(1251, CatalogConnectionFactory.EncodingFor("WIN1251").CodePage);
        Assert.Equal(1251, CatalogConnectionFactory.EncodingFor("win1251").CodePage);
    }

    [Fact]
    public void The_character_set_table_mirrors_the_provider()
    {
        // The provider decodes every text column with its own, internal, table; fb-dump's strict decoding of raw
        // bytes has to agree with it name for name and code page for code page.
        _ = CatalogConnectionFactory.EncodingFor("UTF8");
        // The provider's internals, read by name. A provider bump that moves them fails here, and says so.
        const string Moved = "the provider's character set table moved — update CatalogConnectionFactory's mirror";
        var charsetType = typeof(FbConnection).Assembly.GetType("FirebirdSql.Data.Common.Charset");
        Assert.True(charsetType is not null, $"{Moved}: no type FirebirdSql.Data.Common.Charset");
        var tableField = charsetType!.GetField("charsetsByName", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(tableField is not null, $"{Moved}: no field charsetsByName");
        var table = tableField!.GetValue(null);
        Assert.True(table is IDictionary, $"{Moved}: charsetsByName is no longer a dictionary");
        var providerCharsets = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in (IDictionary)table!)
        {
            providerCharsets[(string)entry.Key] = entry.Value!;
        }
        Assert.Equal(
            providerCharsets.Keys.OrderBy(name => name, StringComparer.Ordinal),
            CatalogConnectionFactory.Charsets.OrderBy(name => name, StringComparer.Ordinal));
        foreach (var (name, charset) in providerCharsets)
        {
            var encodingProperty = charset.GetType().GetProperty("Encoding");
            Assert.True(encodingProperty is not null, $"{Moved}: charset {name} has no Encoding");
            var raw = encodingProperty!.GetValue(charset);
            Assert.True(raw is Encoding, $"{Moved}: the Encoding of charset {name} is not a System.Text.Encoding");
            var providerEncoding = (Encoding)raw!;
            var ours = CatalogConnectionFactory.EncodingFor(name);
            if (name == "OCTETS")
            {
                // The provider's own byte-for-byte encoding: one byte, one character U+0000..U+00FF.
                var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
                Assert.Equal(providerEncoding.GetString(bytes), ours.GetString(bytes));
            }
            else
            {
                Assert.Equal(providerEncoding.CodePage, ours.CodePage);
            }
        }
    }

    [Fact]
    public void An_unknown_character_set_is_a_config_error_naming_the_valid_ones()
    {
        var ex = Assert.Throws<ConfigException>(() => CatalogConnectionFactory.EncodingFor("UTF16"));
        Assert.Equal("unknown character set \"UTF16\"; choose from NONE, OCTETS, ASCII, UNICODE_FSS, UTF8, SJIS_0208, "
            + "EUCJ_0208, ISO2022-JP, DOS437, DOS850, DOS865, DOS860, DOS863, ISO8859_1, ISO8859_2, KSC_5601, "
            + "DOS861, WIN1250, WIN1251, WIN1252, WIN1253, WIN1254, BIG_5, GB_2312, WIN1255, WIN1256, WIN1257, "
            + "KOI8R, KOI8U, TIS620", ex.Message);
    }

    [Fact]
    public void The_strict_encoding_throws_where_the_plain_one_substitutes()
    {
        // The provider never fails on undecodable bytes; UTF-8 strict decoding is where fb-dump re-creates the failure.
        var plain = CatalogConnectionFactory.EncodingFor("UTF8");
        var strict = CatalogConnectionFactory.Strict(plain);
        Assert.Equal("\uFFFD", plain.GetString([0xFF]));
        Assert.Throws<DecoderFallbackException>(() => strict.GetString([0xFF]));
        Assert.Equal("текст", strict.GetString("текст"u8.ToArray()));
    }

    // -- Open --

    [Fact]
    public void Open_opens_the_seams_connection_and_begins_its_transaction()
    {
        var fake = new FakeConnection();
        string? given = null;
        var settings = Base with { User = "SYSDBA", Password = "pw", Role = "RDONLY", Charset = "WIN1251", Isolation = "snapshot" };
        using var seam = new SeamScope(fake, connectionString =>
        {
            given = connectionString;
            return fake;
        });
        using var connection = CatalogConnectionFactory.Open(settings);
        Assert.Equal(CatalogConnectionFactory.ConnectionString(settings), given);
        Assert.Equal(["open", "begin"], fake.Calls);
        Assert.Equal(ConnectionState.Open, fake.State);
        Assert.NotNull(fake.Transaction);
        Assert.Equal(FbTransactionBehavior.Read | FbTransactionBehavior.Concurrency | FbTransactionBehavior.NoWait, fake.Behavior);
        Assert.Equal(1251, connection.Encoding.CodePage);
    }

    [Fact]
    public void Open_disposes_the_connection_when_the_transaction_cannot_begin()
    {
        var fake = new FakeConnection { BeginTransactionError = new InvalidOperationException("no transaction") };
        using var seam = new SeamScope(fake);
        Assert.Throws<InvalidOperationException>(() => CatalogConnectionFactory.Open(Base));
        Assert.Equal(["open", "begin", "dispose"], fake.Calls);
    }

    [Theory]
    [InlineData("read-committed", FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion | FbTransactionBehavior.NoWait)]
    [InlineData("read-consistency", FbTransactionBehavior.Read | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.ReadConsistency | FbTransactionBehavior.NoWait)]
    [InlineData("snapshot", FbTransactionBehavior.Read | FbTransactionBehavior.Concurrency | FbTransactionBehavior.NoWait)]
    public void Open_begins_the_seams_transaction_with_exactly_the_levels_flags(string isolation, FbTransactionBehavior expected)
    {
        // What the transaction seam is handed for a connection that is not the provider's — the whole point of
        // the factory, and what a type test on the connection used to decide. Exact equality, and the negatives
        // spelled out: no Wait (a lock conflict would block the dump), no Write (read-only), no Consistency
        // (snapshot table stability blocks writers), no NoRecVersion (fails on a record another transaction
        // is modifying).
        var fake = new FakeConnection();
        FbTransactionBehavior? passed = null;
        using var seam = new SeamScope(_ => fake, (connection, options) =>
        {
            passed = options.TransactionBehavior;
            return fake.BeginTransaction();
        });
        using var connection = CatalogConnectionFactory.Open(Base with { Isolation = isolation });
        var behavior = Assert.IsType<FbTransactionBehavior>(passed);
        Assert.Equal(expected, behavior);
        Assert.False(behavior.HasFlag(FbTransactionBehavior.Wait));
        Assert.False(behavior.HasFlag(FbTransactionBehavior.Write));
        Assert.False(behavior.HasFlag(FbTransactionBehavior.Consistency));
        Assert.False(behavior.HasFlag(FbTransactionBehavior.NoRecVersion));
    }

    [Fact]
    public void Open_disposes_the_connection_when_it_cannot_open()
    {
        var failure = new InvalidOperationException("unreachable host");
        var fake = new FakeConnection { OpenError = failure };
        using var seam = new SeamScope(fake);
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => CatalogConnectionFactory.Open(Base)));
        Assert.Equal(["open", "dispose"], fake.Calls);
        Assert.Equal(ConnectionState.Closed, fake.State);
    }

    [Fact]
    public void Open_refuses_an_unknown_character_set_before_any_connection_is_made()
    {
        var fake = new FakeConnection();
        using var seam = new SeamScope(fake);
        Assert.Throws<ConfigException>(() => CatalogConnectionFactory.Open(Base with { Charset = "UTF16" }));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void The_connection_seam_defaults_to_the_provider()
    {
        // No socket: constructing the provider's connection only parses the string.
        using var connection = CatalogConnectionFactory.ConnectionFactory(CatalogConnectionFactory.ConnectionString(Base));
        Assert.Equal("alias", Assert.IsType<FbConnection>(connection).Database);
    }

    [Fact]
    public void The_transaction_seam_defaults_to_the_provider_and_refuses_anything_else_loudly()
    {
        var options = CatalogConnectionFactory.TransactionOptions("snapshot");
        // A closed provider connection gets as far as the provider's own state check — the only source of an
        // InvalidOperationException on that path, so the provider's overload was reached. No socket.
        using var provider = new FbConnection(CatalogConnectionFactory.ConnectionString(Base));
        Assert.Throws<InvalidOperationException>(() => CatalogConnectionFactory.TransactionFactory(provider, options));
        // Anything else behind the connection seam is not quietly given a transaction without the options.
        Assert.Throws<InvalidCastException>(() => CatalogConnectionFactory.TransactionFactory(new FakeConnection(), options));
    }
}
