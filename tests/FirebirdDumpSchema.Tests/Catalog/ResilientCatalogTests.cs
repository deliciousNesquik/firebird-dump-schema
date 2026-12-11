using System.Data;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="ResilientCatalog"/> over two <see cref="FakeConnection"/>s, told apart by the character
/// set of the connection string the seam is asked for: the primary's text decodes as UTF8, the
/// fallback's as WIN1251, as the settings say. A collection that fails on the primary — text UTF8
/// cannot decode, or a server error on its fetch — is re-read on the fallback connection, which is made
/// for the first failure and made once; every collection is read where it can be, and
/// <see cref="ResilientCatalog.FallbackCollections"/> and the warning say which went the other way.
/// </summary>
public class ResilientCatalogTests : IDisposable
{
    // Cyrillic "Аа" as WIN1251 stores it (0xC0 0xE0), which UTF8 refuses: 0xC0 is never a lead byte.
    static readonly byte[] CyrillicInWin1251 = [0xC0, 0xE0];

    // The same text as UTF8 stores it (U+0410 U+0430).
    static readonly byte[] CyrillicInUtf8 = [0xD0, 0x90, 0xD0, 0xB0];

    const string Cyrillic = "Аа";

    // Every query of a read on a Firebird 5 server: the dialect, the database, every collection's
    // queries and the catalog's own columns — the field dimensions as often as a collection needs
    // them, once for the domains and once for the tables' columns.
    static readonly string[] Walk =
    [
        Queries.CatalogColumns, Queries.Dialect, Queries.Database,
        Queries.Roles, Queries.Collations,
        Queries.Functions, Queries.FunctionArguments,
        Queries.Generators, Queries.Exceptions, Queries.Domains, Queries.FieldDimensions,
        Queries.Tables, Queries.TableColumns, Queries.FieldDimensions, Queries.TableDependencies,
        Queries.Indices, Queries.IndexSegments,
        Queries.Views, Queries.ViewColumns,
        Queries.Procedures, Queries.ProcedureParameters,
        Queries.Packages, Queries.Triggers,
        Queries.Privileges, Queries.CharacterSets,
        Queries.Constraints, Queries.ConstraintSegments, Queries.CheckSources, Queries.NotNullColumns,
    ];

    readonly FakeConnection primary = new();
    FakeConnection fallback = new();
    string primaryCharset = "UTF8";
    string fallbackCharset = "WIN1251";

    /// <summary>The connection strings the seam was asked for, in order.</summary>
    readonly List<string> made = [];

    readonly SeamScope seam;

    // The Log is put back as it was after each test (LogScope restores, it does not capture); the
    // fallback warnings land in the stderr writer the constructor installs.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public ResilientCatalogTests()
    {
        seam = new SeamScope(Made, (connection, options) => ((FakeConnection)connection).BeginTransaction(options));
        Baseline(primary);
        Baseline(fallback);
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose()
    {
        seam.Dispose();
        log.Dispose();
    }

    Settings Default => new("alias", null, null, null, primaryCharset, fallbackCharset, "read-committed");

    ResilientCatalog Open(Settings? settings = null) => ResilientCatalog.Open(settings ?? Default);

    // The connection for a connection string: the fallback's for the fallback character set, the
    // primary's for the primary's. Anything else was asked for by mistake.
    IDbConnection Made(string connectionString)
    {
        made.Add(connectionString);
        var charset = new FbConnectionStringBuilder { ConnectionString = connectionString }.Charset;
        return charset == fallbackCharset ? fallback
            : charset == primaryCharset ? primary
            : throw new InvalidOperationException($"a connection was asked for character set {charset}");
    }

    // What every read needs, whatever else a test scripts: a Firebird 5 server's columns, RDB$DATABASE's
    // one row and MON$DATABASE's.
    static void Baseline(FakeConnection fake)
    {
        (string Relation, string Column)[] columns =
        [
            ("RDB$RELATIONS", "RDB$VIEW_BLR"), ("RDB$RELATIONS", "RDB$SQL_SECURITY"), ("RDB$PROCEDURES", "RDB$SQL_SECURITY"),
            ("RDB$FUNCTIONS", "RDB$SQL_SECURITY"), ("RDB$PACKAGES", "RDB$SQL_SECURITY"), ("RDB$TRIGGERS", "RDB$SQL_SECURITY"), ("RDB$INDICES", "RDB$CONDITION_SOURCE"),
        ];
        fake.Answer(Queries.CatalogColumns, new FakeTable(FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"))
        {
            Rows = columns.Select(column => new object?[] { CatalogRows.Char(column.Relation), CatalogRows.Char(column.Column) }).ToArray(),
        });
        fake.Answer(Queries.Database, new FakeTable(FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Char("RDB$CHARACTER_SET_NAME"), FakeColumn.Char("RDB$OWNER_NAME"))
        {
            Rows = [[null, CatalogRows.Char("UTF8"), CatalogRows.Char("SYSDBA")]],
        });
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT")) { Rows = [[(short)3]] });
    }

    static IEnumerable<string> Executed(FakeConnection fake) => fake.Commands.Select(command => command.CommandText);

    // The lines on stderr.
    string[] Lines => stderr.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // The columns Queries.Domains selects, and a table of domain rows: a VARCHAR(20) domain, its
    // comment the BLOB given.
    static readonly FakeColumn[] DomainColumns =
    [
        FakeColumn.Char("RDB$FIELD_NAME"), FakeColumn.SmallInt("RDB$FIELD_TYPE"), FakeColumn.SmallInt("RDB$FIELD_SUB_TYPE"),
        FakeColumn.SmallInt("RDB$FIELD_LENGTH"), FakeColumn.SmallInt("RDB$FIELD_SCALE"), FakeColumn.SmallInt("RDB$FIELD_PRECISION"),
        FakeColumn.SmallInt("RDB$CHARACTER_LENGTH"), FakeColumn.SmallInt("RDB$CHARACTER_SET_ID"), FakeColumn.SmallInt("RDB$COLLATION_ID"),
        FakeColumn.SmallInt("RDB$SEGMENT_LENGTH"), FakeColumn.SmallInt("RDB$DIMENSIONS"), FakeColumn.SmallInt("RDB$NULL_FLAG"),
        FakeColumn.TextBlob("RDB$VALIDATION_SOURCE"), FakeColumn.TextBlob("RDB$DEFAULT_SOURCE"), FakeColumn.TextBlob("RDB$COMPUTED_SOURCE"),
        FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"),
    ];

    static FakeTable Domains(params object?[][] rows) => new(DomainColumns) { Rows = rows };

    static object?[] DomainRow(string name, object? description) =>
        [CatalogRows.Char(name), (short)37, (short)0, (short)20, (short)0, null, (short)20, null, null, null, null, null,
         null, null, null, null, description, (short)0];

    // A domain fetch the server fails before the first row.
    static FakeTable UnreadableDomains(Exception error) => new(DomainColumns) { ThrowOnRead = error, ThrowAt = 0 };

    // The columns Queries.Roles selects, a table of role rows, and one row.
    static FakeTable Roles(params object?[][] rows) =>
        new(FakeColumn.Char("RDB$ROLE_NAME"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = rows,
        };

    static object?[] RoleRow(string name, object? description) => [CatalogRows.Char(name), null, description, (short)0];

    // The columns Queries.Generators selects, a table of generator rows, and one row: a user's, no comment.
    static FakeTable Generators(params object?[][] rows) => new(
        FakeColumn.Char("RDB$GENERATOR_NAME"), FakeColumn.BigInt("RDB$INITIAL_VALUE"), FakeColumn.Integer("RDB$GENERATOR_INCREMENT"),
        FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
    {
        Rows = rows,
    };

    static object?[] GeneratorRow(string name) => [CatalogRows.Char(name), (long)0, 1, CatalogRows.Char("SYSDBA"), null, null];

    // -- what the plan asks for --

    [Fact]
    public void A_collection_the_primary_cannot_decode_is_re_read_through_the_fallback_connection()
    {
        // domains, and only domains, holds text UTF8 cannot decode.
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        primary.Answer(Queries.Generators, Generators(GeneratorRow("GEN_A")));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open();

        var snapshot = catalog.ReadAll();

        // The fallback connection read it: WIN1251 decodes these bytes as Cyrillic.
        var domain = Assert.Single(snapshot.Domains);
        Assert.Equal("D", domain.Name);
        Assert.Equal(Cyrillic, domain.Description);
        // What was read before the failure and after it is still there: the re-read replaced one
        // collection and nothing else.
        Assert.Equal(new DatabaseInfo(3, null, "UTF8", "SYSDBA"), snapshot.DatabaseInfo);
        Assert.Equal("GEN_A", Assert.Single(snapshot.Generators).Name);
        Assert.Equal(["domains"], catalog.FallbackCollections);
        // Only that collection ran on the fallback — its queries, the dimensions it resolves by; the
        // primary ran everything, the failed read included.
        Assert.Equal([Queries.Domains, Queries.FieldDimensions], Executed(fallback));
        Assert.Equal(Walk.Order(StringComparer.Ordinal), Executed(primary).Order(StringComparer.Ordinal));
        // One warning, naming the collection, both character sets and the column that would not decode.
        var warning = Assert.Single(Lines);
        Assert.StartsWith("[WARNING] ", warning);
        Assert.Contains("\"domains\"", warning);
        Assert.Contains("(UTF8)", warning);
        Assert.Contains("(WIN1251)", warning);
        Assert.Contains("RDB$DESCRIPTION", warning);
    }

    [Fact]
    public void Without_a_fallback_charset_the_primary_s_exception_propagates()
    {
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open(Default with { FallbackCharset = null });

        var ex = Assert.Throws<CatalogCharsetException>(() => catalog.ReadAll());

        Assert.Equal("RDB$DESCRIPTION", ex.Column);
        // Nothing was warned and nothing else was connected: there is nothing to fall back to.
        Assert.Single(made);
        Assert.Empty(fallback.Calls);
        Assert.Empty(catalog.FallbackCollections);
        Assert.Empty(Lines);
    }

    [Fact]
    public void When_the_fallback_cannot_read_the_collection_either_the_primary_s_failure_is_let_out()
    {
        // Both connections are the same user on the same database, and the fallback usually fails for
        // the cause the primary did: its failure says less than the primary's. The primary's is what
        // is let out — the Python tool's rule — with the stack it was raised with, and the fallback's
        // is a warning.
        var primaryFailure = ServerError.Of("Malformed string");
        var fallbackFailure = ServerError.Of("no permission for read/select access to TABLE RDB$FIELDS");
        primaryCharset = "WIN1251";
        fallbackCharset = "UTF8";
        primary.Answer(Queries.Domains, UnreadableDomains(primaryFailure));
        fallback.Answer(Queries.Domains, UnreadableDomains(fallbackFailure));
        using var catalog = Open();

        var ex = Assert.Throws<FbException>(() => catalog.ReadAll());

        Assert.Same(primaryFailure, ex);
        // Raised where the primary's fetch failed, not re-thrown from the fallback's attempt: that
        // frame is on the primary's read path only, and a throw of the caught object would have
        // begun the trace at ResilientCatalog.Read.
        Assert.Contains("FirebirdDumpSchema.CatalogConnection.Fetch", ex.StackTrace ?? "");
        Assert.Equal(
        [
            "[WARNING] collection \"domains\" could not be read on the primary connection (WIN1251): Malformed string; "
                + "it is re-read through the fallback connection (UTF8)",
            "[WARNING] collection \"domains\" could not be read on the fallback connection (UTF8) either: "
                + "no permission for read/select access to TABLE RDB$FIELDS; the primary connection's failure is reported",
        ], Lines);
    }

    [Fact]
    public void Nothing_failing_the_fallback_connection_is_never_made()
    {
        using var catalog = Open();

        var snapshot = catalog.ReadAll();

        Assert.Equal(3, snapshot.DatabaseInfo.Dialect);
        Assert.Single(made);
        Assert.Empty(fallback.Calls);
        Assert.Empty(catalog.FallbackCollections);
        Assert.Empty(Lines);
        Assert.Equal(Walk.Order(StringComparer.Ordinal), Executed(primary).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_fallback_connection_is_made_once_and_reused()
    {
        // Two collections fail, five apart: roles is the second of the walk, domains the seventh.
        primary.Answer(Queries.Roles, Roles(RoleRow("R", CyrillicInWin1251)));
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        fallback.Answer(Queries.Roles, Roles(RoleRow("R", CyrillicInWin1251)));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open();

        var snapshot = catalog.ReadAll();

        Assert.Equal(Cyrillic, Assert.Single(snapshot.Roles).Description);
        Assert.Equal(Cyrillic, Assert.Single(snapshot.Domains).Description);
        // In the order they failed, and each with its warning.
        Assert.Equal(["roles", "domains"], catalog.FallbackCollections);
        Assert.Equal(2, Lines.Length);
        // One primary and one fallback: the second failure found the fallback connection open.
        Assert.Equal(2, made.Count);
        Assert.Equal(["open"], fallback.Calls.Where(call => call == "open"));
        Assert.Equal([Queries.Roles, Queries.Domains, Queries.FieldDimensions], Executed(fallback));
    }

    // -- what counts as a collection the primary cannot read --

    [Fact]
    public void A_server_error_on_the_primary_connection_triggers_the_fallback_too()
    {
        // The single-byte case. Every byte is text in WIN1251, so its strict decoding never fails; the
        // server fails the fetch instead — a character it cannot transliterate into WIN1251 — and that is
        // the other shape of a character set failure.
        primaryCharset = "WIN1251";
        fallbackCharset = "UTF8";
        primary.Answer(Queries.Domains, UnreadableDomains(ServerError.Of("Malformed string")));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInUtf8)));
        using var catalog = Open();

        var snapshot = catalog.ReadAll();

        Assert.Equal(Cyrillic, Assert.Single(snapshot.Domains).Description);
        Assert.Equal(["domains"], catalog.FallbackCollections);
        Assert.Equal([Queries.Domains, Queries.FieldDimensions], Executed(fallback));
        Assert.Contains("Malformed string", Assert.Single(Lines));
    }

    [Fact]
    public void Anything_but_a_character_set_failure_propagates_without_a_fallback()
    {
        // A programming error is a bug to fix, not something another character set reads past.
        var bug = new InvalidOperationException("a bug");
        primary.Answer(Queries.Domains, UnreadableDomains(bug));
        using var catalog = Open();

        Assert.Same(bug, Assert.Throws<InvalidOperationException>(() => catalog.ReadAll()));

        Assert.Single(made);
        Assert.Empty(fallback.Calls);
        Assert.Empty(catalog.FallbackCollections);
        Assert.Empty(Lines);
    }

    // -- the fallback connection --

    [Fact]
    public void The_fallback_connection_takes_the_settings_except_for_the_charset()
    {
        // The same database, user, password and role, and the user's isolation, read-only and NO WAIT
        // like every transaction: a connection like the primary's in every way but the text it decodes.
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open(new Settings("host/3050:alias", "SYSDBA", "pw", "RDONLY", "UTF8", "WIN1251", "snapshot"));

        catalog.ReadAll();

        var connections = made.Select(connectionString => new FbConnectionStringBuilder { ConnectionString = connectionString }).ToArray();
        Assert.Equal(2, connections.Length);
        Assert.Equal(("host/3050:alias", "SYSDBA", "pw", "RDONLY", "UTF8"),
            (connections[0].Database, connections[0].UserID, connections[0].Password, connections[0].Role, connections[0].Charset));
        Assert.Equal(("host/3050:alias", "SYSDBA", "pw", "RDONLY", "WIN1251"),
            (connections[1].Database, connections[1].UserID, connections[1].Password, connections[1].Role, connections[1].Charset));
        Assert.Equal(FbTransactionBehavior.Read | FbTransactionBehavior.Concurrency | FbTransactionBehavior.NoWait, primary.Behavior);
        Assert.Equal(FbTransactionBehavior.Read | FbTransactionBehavior.Concurrency | FbTransactionBehavior.NoWait, fallback.Behavior);
    }

    [Fact]
    public void A_fallback_connection_that_cannot_be_opened_the_primary_s_failure_is_let_out()
    {
        // There is nothing behind the fallback. What is let out is still the primary's failure — the
        // one that says why the catalog could not be read — and the fallback's is the warning.
        fallback = new FakeConnection { OpenError = new InvalidOperationException("unreachable host") };
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open();

        var ex = Assert.Throws<CatalogCharsetException>(() => catalog.ReadAll());

        // The primary's, by type and message: the text the primary could not decode names the column.
        Assert.Equal("RDB$DESCRIPTION", ex.Column);
        Assert.StartsWith("column \"RDB$DESCRIPTION\" is not UTF8 text", ex.Message);
        Assert.Equal(2, made.Count);
        // The connection that could not open is let go of; nothing of it is held.
        Assert.Equal(["open", "dispose"], fallback.Calls);
        Assert.Equal(2, Lines.Length);
        Assert.StartsWith("[WARNING] collection \"domains\" could not be read on the primary connection (UTF8): ", Lines[0]);
        Assert.Equal("[WARNING] collection \"domains\" could not be read on the fallback connection (WIN1251) either: unreachable host; "
            + "the primary connection's failure is reported", Lines[1]);
    }

    // -- the warning --

    [Theory]
    [InlineData("Malformed string\nAt line 1, column 1")]
    [InlineData("Malformed string\r\nAt line 1, column 1")]
    [InlineData("Malformed string\rAt line 1, column 1")]
    public void A_server_message_of_several_lines_stays_on_one_warning_line(string said)
    {
        // The provider joins the messages of one server answer with Environment.NewLine — LF here, CRLF
        // on Windows; a diagnostic is a line, whatever the server said and however it broke its lines.
        primary.Answer(Queries.Domains, UnreadableDomains(ServerError.Of(said)));
        fallback.Answer(Queries.Domains, Domains());
        using var catalog = Open();

        catalog.ReadAll();

        Assert.Equal("[WARNING] collection \"domains\" could not be read on the primary connection (UTF8): Malformed string At line 1, column 1; "
            + "it is re-read through the fallback connection (WIN1251)\n", stderr.ToString());
    }

    [Fact]
    public void Each_read_reports_its_own_fallback_collections()
    {
        // The list says what took the fallback in the snapshot that was read, not in every read before.
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        using var catalog = Open();

        catalog.ReadAll();
        catalog.ReadAll();

        Assert.Equal(["domains"], catalog.FallbackCollections);
        Assert.Equal(2, made.Count);
    }

    // -- Dispose --

    [Fact]
    public void Dispose_closes_both_connections_once_however_often_it_is_called()
    {
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        var catalog = Open();
        catalog.ReadAll();
        primary.Calls.Clear();
        fallback.Calls.Clear();

        catalog.Dispose();
        catalog.Dispose();

        Assert.Equal(["rollback", "transaction dispose", "dispose"], primary.Calls);
        Assert.Equal(["rollback", "transaction dispose", "dispose"], fallback.Calls);
        Assert.Equal((ConnectionState.Closed, ConnectionState.Closed), (primary.State, fallback.State));
    }

    [Fact]
    public void Dispose_closes_the_fallback_connection_even_when_the_primary_s_cannot_be_closed()
    {
        primary.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        fallback.Answer(Queries.Domains, Domains(DomainRow("D", CyrillicInWin1251)));
        var catalog = Open();
        catalog.ReadAll();
        primary.Calls.Clear();
        fallback.Calls.Clear();
        var failure = new InvalidOperationException("connection lost");
        primary.DisposeError = failure;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => catalog.Dispose()));

        // The primary got as far as its own disposal, which failed; the second attachment is let go of
        // — transaction rolled back and all — regardless, and the failure is let out.
        Assert.Equal(["rollback", "transaction dispose", "dispose"], primary.Calls);
        Assert.Equal(ConnectionState.Open, primary.State);
        Assert.Equal(["rollback", "transaction dispose", "dispose"], fallback.Calls);
        Assert.Equal(ConnectionState.Closed, fallback.State);

        // Neither is tried again.
        catalog.Dispose();
        Assert.Equal(1, primary.Calls.Count(call => call == "dispose"));
        Assert.Equal(1, fallback.Calls.Count(call => call == "dispose"));
    }
}
