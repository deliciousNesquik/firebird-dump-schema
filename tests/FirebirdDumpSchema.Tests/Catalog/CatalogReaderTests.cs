using System.Data;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="CatalogReader"/> over a <see cref="FakeConnection"/>: it runs each collection's queries —
/// exactly the constants of <see cref="Queries"/>, in the canonical order, nothing built — picks each
/// version-dependent form by the columns the server's catalog has, composes the rows into a
/// <see cref="CatalogSnapshot"/> a collection at a time, and lets a collection's failure out to whoever
/// re-reads it. The connection is opened the way a run opens it, over the seam, once per test.
/// </summary>
public class CatalogReaderTests : IDisposable
{
    static readonly Settings Settings = new("alias", null, null, null, "UTF8", null, "read-committed");

    readonly SeamScope seam;
    readonly FakeConnection fake = new();
    readonly CatalogConnection connection;
    readonly CatalogReader reader;

    // The fallback for a dialect the reader could not read is reported; the warnings land here.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public CatalogReaderTests()
    {
        seam = new SeamScope(fake);
        connection = CatalogConnectionFactory.Open(Settings);
        reader = new CatalogReader(connection);
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
        // RDB$DATABASE's one row and MON$DATABASE's — a database has both, whatever else a test scripts.
        fake.Answer(Queries.Database, new FakeTable(FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Char("RDB$CHARACTER_SET_NAME"), FakeColumn.Char("RDB$OWNER_NAME"))
        {
            Rows = [[null, CatalogRows.Char("UTF8"), CatalogRows.Char("SYSDBA")]],
        });
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT")) { Rows = [[(short)3]] });
        fake.Calls.Clear();
    }

    public void Dispose()
    {
        connection.Dispose();
        seam.Dispose();
        log.Dispose();
    }

    IEnumerable<string> Executed => fake.Commands.Select(command => command.CommandText);

    // A server of the given engine: its RDB$RELATIONS, RDB$PROCEDURES, RDB$FUNCTIONS and RDB$TRIGGERS
    // have RDB$SQL_SECURITY from Firebird 4 on, its RDB$INDICES RDB$CONDITION_SOURCE from Firebird 5 on.
    void Server(int engine)
    {
        List<(string Relation, string Column)> columns = [("RDB$RELATIONS", "RDB$VIEW_BLR")];
        if (engine >= 4)
        {
            columns.AddRange([("RDB$RELATIONS", "RDB$SQL_SECURITY"), ("RDB$PROCEDURES", "RDB$SQL_SECURITY"), ("RDB$FUNCTIONS", "RDB$SQL_SECURITY"),
                ("RDB$PACKAGES", "RDB$SQL_SECURITY"), ("RDB$TRIGGERS", "RDB$SQL_SECURITY")]);
        }
        if (engine >= 5)
        {
            columns.Add(("RDB$INDICES", "RDB$CONDITION_SOURCE"));
        }
        fake.Answer(Queries.CatalogColumns, new FakeTable(FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"))
        {
            Rows = columns.Select(column => new object?[] { CatalogRows.Char(column.Relation), CatalogRows.Char(column.Column) }).ToArray(),
        });
    }

    // -- what runs, and in what order --

    [Fact]
    public void ReadAll_runs_the_catalog_s_own_columns_first_then_each_collection_s_queries_in_the_canonical_order()
    {
        Server(5);
        reader.ReadAll();
        Assert.Equal(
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
        ], Executed);
    }

    [Fact]
    public void A_firebird_3_server_gets_the_forms_without_the_firebird_4_and_5_columns()
    {
        Server(3);
        reader.ReadAll();
        Assert.Contains(Queries.TablesFirebird3, Executed);
        Assert.Contains(Queries.ViewsFirebird3, Executed);
        Assert.Contains(Queries.ProceduresFirebird3, Executed);
        Assert.Contains(Queries.FunctionsFirebird3, Executed);
        Assert.Contains(Queries.PackagesFirebird3, Executed);
        Assert.Contains(Queries.TriggersFirebird3, Executed);
        Assert.Contains(Queries.IndicesFirebird4, Executed);
        Assert.DoesNotContain(Executed, sql => sql.Contains("rdb$sql_security") || sql.Contains("rdb$condition_source"));
    }

    [Fact]
    public void A_firebird_4_server_gets_the_forms_with_the_sql_security_and_the_indices_without_a_condition()
    {
        Server(4);
        reader.ReadAll();
        Assert.Contains(Queries.Tables, Executed);
        Assert.Contains(Queries.Procedures, Executed);
        Assert.Contains(Queries.IndicesFirebird4, Executed);
        Assert.DoesNotContain(Queries.Indices, Executed);
    }

    [Fact]
    public void A_firebird_5_server_gets_every_current_form()
    {
        Server(5);
        reader.ReadAll();
        Assert.Contains(Queries.Tables, Executed);
        Assert.Contains(Queries.Indices, Executed);
        Assert.Contains(Queries.Packages, Executed);
    }

    [Fact]
    public void The_catalog_s_own_columns_are_read_once_per_reader()
    {
        Server(5);
        reader.ReadAll();
        reader.ReadAll();
        Assert.Equal(1, Executed.Count(sql => sql == Queries.CatalogColumns));
    }

    // -- the snapshot --

    [Fact]
    public void The_database_lands_with_its_dialect_comment_charset_and_owner()
    {
        Server(5);
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT")) { Rows = [[(short)1]] });
        fake.Answer(Queries.Database, new FakeTable(FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Char("RDB$CHARACTER_SET_NAME"), FakeColumn.Char("RDB$OWNER_NAME"))
        {
            Rows = [[CatalogRows.Blob("the warehouse"), CatalogRows.Char("WIN1251"), CatalogRows.Char("SYSDBA")]],
        });
        Assert.Equal(new DatabaseInfo(1, "the warehouse", "WIN1251", "SYSDBA"), reader.ReadAll().DatabaseInfo);
    }

    [Fact]
    public void Roles_and_generators_land_in_their_lists()
    {
        Server(5);
        fake.Answer(Queries.Roles, new FakeTable(FakeColumn.Char("RDB$ROLE_NAME"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = [[CatalogRows.Char("APP"), CatalogRows.Char("JOE"), null, (short)0]],
        });
        fake.Answer(Queries.Generators, new FakeTable(FakeColumn.Char("RDB$GENERATOR_NAME"), FakeColumn.BigInt("RDB$INITIAL_VALUE"), FakeColumn.Integer("RDB$GENERATOR_INCREMENT"),
            FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = [[CatalogRows.Char("GEN_A"), (long)0, 1, CatalogRows.Char("SYSDBA"), null, null]],
        });
        var snapshot = reader.ReadAll();
        Assert.Equal("APP", Assert.Single(snapshot.Roles).Name);
        Assert.Equal("GEN_A", Assert.Single(snapshot.Generators).Name);
        Assert.Equal((0L, 1), (snapshot.Generators[0].InitialValue, snapshot.Generators[0].Increment));
    }

    [Fact]
    public void Tables_land_with_their_columns()
    {
        Server(5);
        fake.Answer(Queries.Tables, new FakeTable(FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.SmallInt("RDB$RELATION_TYPE"), FakeColumn.Boolean("RDB$SQL_SECURITY"),
            FakeColumn.VarChar("RDB$EXTERNAL_FILE"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = [[CatalogRows.Char("T"), (short)0, true, null, CatalogRows.Char("OPS"), null, (short)0]],
        });
        fake.Answer(Queries.TableColumns, new FakeTable(TableColumns) { Rows = [ColumnRow("T", "A", 0)] });
        var snapshot = reader.ReadAll();
        var table = Assert.Single(snapshot.Tables);
        Assert.Equal("T", table.Name);
        Assert.Equal("A", Assert.Single(table.Columns).Name);
        Assert.Equal<(string?, bool?)>(("OPS", true), (table.OwnerName, table.SqlSecurity));
        Assert.False(table.Columns[0].IsSystem);
    }

    [Fact]
    public void Privileges_land_as_PrivilegeRows()
    {
        Server(5);
        fake.Answer(Queries.Privileges, new FakeTable(FakeColumn.Char("RDB$USER"), FakeColumn.Char("RDB$GRANTOR"), FakeColumn.Char("RDB$PRIVILEGE"), FakeColumn.SmallInt("RDB$GRANT_OPTION"),
            FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"), FakeColumn.SmallInt("RDB$USER_TYPE"), FakeColumn.SmallInt("RDB$OBJECT_TYPE"))
        {
            Rows = [[CatalogRows.Char("JOE"), CatalogRows.Char("SYSDBA"), "S     ", (short)0, CatalogRows.Char("T"), null, (short)8, (short)0]],
        });
        Assert.Equal(new PrivilegeRow("JOE", 'S', "T", 0, 8, null, false, "SYSDBA"), Assert.Single(reader.ReadAll().Privileges));
    }

    [Fact]
    public void A_collection_s_read_puts_it_in_the_snapshot_and_leaves_the_rest()
    {
        // The unit a re-read on another connection replaces: one collection, nothing else.
        Server(5);
        fake.Answer(Queries.Roles, new FakeTable(FakeColumn.Char("RDB$ROLE_NAME"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = [[CatalogRows.Char("APP"), null, null, (short)0]],
        });
        var snapshot = reader.Read(reader.Collections.Single(collection => collection.Name == "roles"), CatalogSnapshot.Empty);
        Assert.Equal("APP", Assert.Single(snapshot.Roles).Name);
        Assert.Empty(snapshot.Domains);
        Assert.Equal(0, snapshot.DatabaseInfo.Dialect);
        // Roles name no version-dependent column: the catalog's own columns are not asked for.
        Assert.Equal([Queries.Roles], Executed);
    }

    [Fact]
    public void The_collections_are_named_as_the_python_tool_named_them_in_the_category_order()
    {
        // A warning about a collection re-read on the fallback connection names it by this name.
        Assert.Equal(
        [
            "database", "roles", "collations", "functions", "generators", "exceptions", "domains", "tables", "indices", "views", "procedures",
            "packages", "triggers", "privileges", "character_sets", "constraints",
        ], reader.Collections.Select(collection => collection.Name));
    }

    [Fact]
    public void ReadAll_is_reachable_without_a_reader()
    {
        Server(5);
        var snapshot = CatalogReader.ReadAll(connection);
        Assert.Empty(snapshot.Roles);
        Assert.Contains(Queries.CatalogColumns, Executed);
    }

    // The columns Queries.TableColumns selects, in its order, and a row of them: a SMALLINT column typed
    // over a user domain, the rest NULL.
    static readonly FakeColumn[] TableColumns =
    [
        FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"), FakeColumn.SmallInt("RDB$FIELD_POSITION"), FakeColumn.Char("RDB$FIELD_SOURCE"),
        FakeColumn.SmallInt("RDB$NULL_FLAG"), FakeColumn.TextBlob("RDB$DEFAULT_SOURCE"), FakeColumn.SmallInt("RDB$COLLATION_ID"), FakeColumn.SmallInt("RDB$IDENTITY_TYPE"),
        FakeColumn.Char("RDB$GENERATOR_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"),
        FakeColumn.SmallInt("RDB$FIELD_TYPE"), FakeColumn.SmallInt("RDB$FIELD_SUB_TYPE"), FakeColumn.SmallInt("RDB$FIELD_LENGTH"), FakeColumn.SmallInt("RDB$FIELD_SCALE"),
        FakeColumn.SmallInt("RDB$FIELD_PRECISION"), FakeColumn.SmallInt("RDB$CHARACTER_LENGTH"), FakeColumn.SmallInt("RDB$CHARACTER_SET_ID"),
        FakeColumn.SmallInt("DOMAIN_COLLATION_ID"), FakeColumn.SmallInt("RDB$SEGMENT_LENGTH"), FakeColumn.SmallInt("RDB$DIMENSIONS"),
        FakeColumn.TextBlob("RDB$COMPUTED_SOURCE"), FakeColumn.SmallInt("DOMAIN_SYSTEM_FLAG"), FakeColumn.BigInt("IDENTITY_INITIAL_VALUE"), FakeColumn.Integer("IDENTITY_INCREMENT"),
    ];

    static object?[] ColumnRow(string relation, string name, int position) =>
        [CatalogRows.Char(relation), CatalogRows.Char(name), (short)position, CatalogRows.Char("RDB$1"), null, null, null, null, null, null, (short)0,
         (short)7, (short)0, (short)2, (short)0, null, null, null, null, null, (short)0, null, (short)1, null, null];

    // -- the dialect --

    [Fact]
    public void Without_access_to_the_monitoring_tables_the_dialect_is_3_and_the_operator_is_told()
    {
        Server(5);
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT"))
        {
            ThrowOnRead = ServerError.Of("no permission for read/select access to TABLE MON$DATABASE"),
            ThrowAt = 0,
        });
        var snapshot = reader.ReadAll();
        Assert.Equal(3, snapshot.DatabaseInfo.Dialect);
        Assert.Equal("[WARNING] the SQL dialect of the database could not be read from the monitoring tables (no permission for read/select access to TABLE MON$DATABASE); 3 is assumed\n",
            stderr.ToString());
    }

    [Fact]
    public void A_multi_line_server_message_on_the_dialect_query_is_folded_onto_the_warning_s_line()
    {
        // The provider joins the messages of one server answer with a line break; a diagnostic is a line.
        // ResilientCatalog folds the same way for a re-read collection: one fold, in CatalogText.
        Server(5);
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT"))
        {
            ThrowOnRead = ServerError.Of("no permission for read/select access to TABLE MON$DATABASE\r\n\n  and nothing else"),
            ThrowAt = 0,
        });
        reader.ReadAll();
        Assert.Equal("[WARNING] the SQL dialect of the database could not be read from the monitoring tables (no permission for read/select access to TABLE MON$DATABASE and nothing else); 3 is assumed\n",
            stderr.ToString());
    }

    [Fact]
    public void Anything_but_a_server_error_on_the_dialect_query_fails_the_read()
    {
        // Only what the server said is a fact about the database and can be assumed past; a programming
        // error is a bug to fix, not a warning on every run.
        Server(5);
        fake.Answer(Queries.Dialect, new FakeTable(FakeColumn.SmallInt("MON$SQL_DIALECT"))
        {
            ThrowOnRead = new InvalidOperationException("a bug"),
            ThrowAt = 0,
        });
        Assert.Throws<InvalidOperationException>(() => reader.ReadAll());
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_database_row_is_required()
    {
        Server(5);
        fake.Answer(Queries.Database, new FakeTable(FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Char("RDB$CHARACTER_SET_NAME"), FakeColumn.Char("RDB$OWNER_NAME")));
        var ex = Assert.Throws<InvalidOperationException>(() => reader.ReadAll());
        Assert.Equal("RDB$DATABASE returned 0 rows; one was expected", ex.Message);
    }

    // -- failures --

    [Fact]
    public void A_disposed_connection_is_refused_even_by_the_dialect()
    {
        Server(5);
        connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.ReadAll());
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_collection_s_text_that_is_not_text_in_the_connection_s_charset_fails_its_read()
    {
        // What the fallback character set catches: the read lets it out, and nothing is logged here.
        Server(5);
        fake.Answer(Queries.Roles, new FakeTable(FakeColumn.Char("RDB$ROLE_NAME"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"))
        {
            Rows = [[CatalogRows.Char("APP"), null, new byte[] { 0xFF }, (short)0]],
        });
        var read = reader.Collections.Single(collection => collection.Name == "roles");
        Assert.Equal("RDB$DESCRIPTION", Assert.Throws<CatalogCharsetException>(() => reader.Read(read, CatalogSnapshot.Empty)).Column);
    }
}
