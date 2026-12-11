using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The catalog of a dump, scripted: every query a run reads has its answer — the database's two rows,
/// and the collections a test names (a role with a membership, a table with its column, a procedure
/// with a body; a broken object, a stale package, an undecodable description on request) — and every
/// collection a test did not name answers empty. The catalog describes itself as the engine the
/// constructor says: a Firebird 3 one (the default) answers <see cref="Queries.CatalogColumns"/> with
/// no rows, so the Firebird 3 forms of the version-dependent queries are what a run reads, and the
/// scripted rows carry no <c>RDB$SQL_SECURITY</c>; a Firebird 4 one names the column on the five
/// relations that have it and nothing of Firebird 5's <c>RDB$CONDITION_SOURCE</c>, so a run reads the
/// forms with the security column and the indices without a condition — the row shapes of
/// <see cref="CatalogReaderTests"/> and <see cref="TableMappingTests"/>, under the names their queries
/// select. The answers are built when a query runs, so a test names its objects whenever it likes.
/// The connection behind it is one <see cref="FakeConnection"/>: hand it to the seam (<see
/// cref="SeamScope"/>) and read back what the run did — <see cref="Calls"/>, the queries in <see
/// cref="Commands"/>, the transaction <see cref="Behavior"/> — and script its failures (<see
/// cref="OpenError"/>, <see cref="DisposeError"/>, a fetch dying mid-read).
/// </summary>
internal sealed class FakeCatalog
{
    readonly int engine;
    readonly List<object?[]> privileges = [];
    readonly List<object?[]> roles = [];
    readonly List<object?[]> tables = [];
    readonly List<object?[]> columns = [];
    readonly List<object?[]> procedures = [];
    readonly List<object?[]> packages = [];
    readonly List<object?[]> triggers = [];
    readonly List<object?[]> computedReads = [];
    readonly Dictionary<string, Exception> throwOnRead = [];

    public FakeCatalog(int engine = 3)
    {
        this.engine = engine;
        Connection = new FakeConnection(Answer);
        // The fixture the plan names: a role with a membership, a table with its column and a grant on
        // it, a procedure with a body — the smallest catalog that gives every view of the walk content.
        Role("R");
        Membership("MEMBER", "R");
        Table("T");
        Grant("U1", 'S', "T");
        Procedure("P");
    }

    /// <summary>
    /// Records that <paramref name="table"/>'s computed column <paramref name="column"/> reads
    /// <paramref name="target"/> — a row of RDB$DEPENDENCIES, the engine's own record of what the
    /// expression's compiled form touches.
    /// </summary>
    public void ComputedReads(string table, string column, string target, short targetType = 0) =>
        computedReads.Add([Pad(table), Pad(column), Pad(target), targetType]);

    /// <summary>The connection the seam hands out — what the run did, and what it may fail with.</summary>
    public FakeConnection Connection { get; }

    /// <summary>Everything done to the connection, its transaction and its commands, in order.</summary>
    public List<string> Calls => Connection.Calls;

    /// <summary>The queries the run asked for, in order — one read, or not.</summary>
    public List<FakeCommand> Commands => Connection.Commands;

    /// <summary>The flags the transaction was begun with — the factory's options, as sent.</summary>
    public FbTransactionBehavior? Behavior => Connection.Behavior;

    /// <summary>Makes <see cref="FakeConnection.Open"/> throw; the connection never opens.</summary>
    public Exception? OpenError
    {
        get => Connection.OpenError;
        set => Connection.OpenError = value;
    }

    /// <summary>Makes the run's <see cref="ResilientCatalog.Dispose"/> throw after a whole run.</summary>
    public Exception? DisposeError
    {
        get => Connection.DisposeError;
        set => Connection.DisposeError = value;
    }

    /// <summary>A role the engine does not own; <paramref name="description"/> as its BLOB bytes.</summary>
    public void Role(string name, byte[]? description = null) =>
        roles.Add([Pad(name), Pad("SYSDBA"), description, (short)0]);

    /// <summary>A user holds the role, granted by the owner: the membership row of <c>RDB$USER_PRIVILEGES</c>
    /// (a null grantor is the engine's own bookkeeping, which the grants layer leaves out).</summary>
    public void Membership(string member, string role) =>
        privileges.Add(PrivilegeRow(member, "SYSDBA", 'M', 0, role, null, 8, 13));

    /// <summary>A stored table with one column of the type its row carries; nothing else about it. A declared SQL SECURITY choice is carried where the engine has the column.</summary>
    public void Table(string name, string column = "ID", bool? sqlSecurity = null)
    {
        tables.Add(engine >= 4
            ? [Pad(name), (short)0, sqlSecurity, null, Pad("SYSDBA"), null, (short)0]
            : [Pad(name), (short)0, null, Pad("SYSDBA"), null, (short)0]);
        columns.Add(ColumnRow(name, column, position: 0));
    }

    /// <summary>
    /// The broken object: a table whose column is an identity with a default — what no declaration
    /// makes, and what <see cref="Tables"/> refuses with the table's and the column's names.
    /// </summary>
    public void BrokenTable(string name, string column = "ID")
    {
        tables.Add(engine >= 4
            ? [Pad(name), (short)0, null, null, Pad("SYSDBA"), null, (short)0]
            : [Pad(name), (short)0, null, Pad("SYSDBA"), null, (short)0]);
        columns.Add(ColumnRow(name, column, position: 0, identityType: 0, generator: "GEN_" + column, defaultSource: "=1"));
    }

    /// <summary>A user's privilege on a table, granted by the owner.</summary>
    public void Grant(string user, char code, string table) =>
        privileges.Add(PrivilegeRow(user, "SYSDBA", code, 0, table, null, 8, 0));

    /// <summary>A privilege whose grantee is of a type the grants layer does not know.</summary>
    public void GrantOfUnknownGranteeType(string user, string table) =>
        privileges.Add(PrivilegeRow(user, "SYSDBA", 'S', 0, table, null, 99, 0));

    /// <summary>A privilege on a subject of a type the grants layer does not know — no bucket takes it.</summary>
    public void GrantOnUnknownSubjectType(string user, string name) =>
        privileges.Add(PrivilegeRow(user, "SYSDBA", 'S', 0, name, null, 8, 99));

    /// <summary>A stored procedure, its body as given, no parameters. A declared SQL SECURITY choice is carried where the engine has the column.</summary>
    public void Procedure(string name, string body = "BEGIN END", bool? sqlSecurity = null) =>
        procedures.Add(engine >= 4
            ? [Pad(name), null, (short)0, CatalogRows.Blob(body), null, null, sqlSecurity, Pad("SYSDBA"), null, (short)0]
            : [Pad(name), null, (short)0, CatalogRows.Blob(body), null, null, Pad("SYSDBA"), null, (short)0]);

    /// <summary>A package; <paramref name="validBody"/> false is the header-altered-since-the-body state. A declared SQL SECURITY choice is carried where the engine has the column.</summary>
    public void Package(string name, string header, string? body, bool validBody, bool? sqlSecurity = null) =>
        packages.Add(engine >= 4
            ? [Pad(name), CatalogRows.Blob(header), body is null ? null : CatalogRows.Blob(body), sqlSecurity,
                validBody ? (short)1 : (short)0, Pad("SYSDBA"), null, (short)0]
            : [Pad(name), CatalogRows.Blob(header), body is null ? null : CatalogRows.Blob(body),
                validBody ? (short)1 : (short)0, Pad("SYSDBA"), null, (short)0]);

    /// <summary>
    /// A trigger: on the relation a table trigger's type fires for (a database or DDL one names none),
    /// its body as given. A declared SQL SECURITY choice is carried where the engine has the column.
    /// </summary>
    public void Trigger(string name, string? relation, long type, string body = "BEGIN END", bool? sqlSecurity = null, short sequence = 0) =>
        triggers.Add(engine >= 4
            ? [Pad(name), relation is null ? null : Pad(relation), type, sequence, (short)0, CatalogRows.Blob(body), null, null,
                sqlSecurity, null, (short)0]
            : [Pad(name), relation is null ? null : Pad(relation), type, sequence, (short)0, CatalogRows.Blob(body), null, null,
                null, (short)0]);

    /// <summary>Makes the read of <paramref name="sql"/> die on its first row — a fetch failing mid-result.</summary>
    public void ThrowOnRead(string sql, Exception error) => throwOnRead.Add(sql, error);

    // The answer to one query, built as it runs — the fixture's objects, whatever the test named by now.

    FakeTable Answer(string sql) => sql switch
    {
        // The catalog as the scripted engine describes it: a Firebird 3 one has no column anywhere, a
        // Firebird 4 one names RDB$SQL_SECURITY on the five relations that have it — and nothing of
        // Firebird 5's RDB$INDICES.RDB$CONDITION_SOURCE. So every version-dependent query runs the form
        // the engine has: without the security column, or with it.
        _ when sql == Queries.CatalogColumns => Throwable(sql,
            [FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME")],
            engine >= 4 ? Firebird4CatalogColumns : []),
        _ when sql == Queries.Dialect => Throwable(sql, [FakeColumn.SmallInt("MON$SQL_DIALECT")], [(short)3]),
        _ when sql == Queries.Database => Throwable(sql,
            [FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.Char("RDB$CHARACTER_SET_NAME"), FakeColumn.Char("RDB$OWNER_NAME")],
            [null, CatalogRows.Char("UTF8"), CatalogRows.Char("SYSDBA")]),
        _ when sql == Queries.Roles => Throwable(sql,
            [FakeColumn.Char("RDB$ROLE_NAME"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"),
                FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. roles]),
        _ when sql == Queries.TablesFirebird3 => Throwable(sql,
            [FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.SmallInt("RDB$RELATION_TYPE"), FakeColumn.Char("RDB$EXTERNAL_FILE"),
                FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. tables]),
        _ when sql == Queries.Tables => Throwable(sql,
            [FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.SmallInt("RDB$RELATION_TYPE"), FakeColumn.Boolean("RDB$SQL_SECURITY"),
                FakeColumn.Char("RDB$EXTERNAL_FILE"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"),
                FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. tables]),
        _ when sql == Queries.TableColumns => Throwable(sql, ColumnShape, [.. columns]),
        _ when sql == Queries.TableDependencies => Throwable(sql, DependencyColumns, [.. computedReads]),
        _ when sql == Queries.ProceduresFirebird3 => Throwable(sql,
            [FakeColumn.Char("RDB$PROCEDURE_NAME"), FakeColumn.Char("RDB$PACKAGE_NAME"), FakeColumn.SmallInt("RDB$PROCEDURE_TYPE"),
                FakeColumn.TextBlob("RDB$PROCEDURE_SOURCE"), FakeColumn.Char("RDB$ENGINE_NAME"), FakeColumn.VarChar("RDB$ENTRYPOINT"),
                FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. procedures]),
        _ when sql == Queries.Procedures => Throwable(sql,
            [FakeColumn.Char("RDB$PROCEDURE_NAME"), FakeColumn.Char("RDB$PACKAGE_NAME"), FakeColumn.SmallInt("RDB$PROCEDURE_TYPE"),
                FakeColumn.TextBlob("RDB$PROCEDURE_SOURCE"), FakeColumn.Char("RDB$ENGINE_NAME"), FakeColumn.VarChar("RDB$ENTRYPOINT"),
                FakeColumn.Boolean("RDB$SQL_SECURITY"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"),
                FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. procedures]),
        _ when sql == Queries.PackagesFirebird3 => Throwable(sql,
            [FakeColumn.Char("RDB$PACKAGE_NAME"), FakeColumn.TextBlob("RDB$PACKAGE_HEADER_SOURCE"), FakeColumn.TextBlob("RDB$PACKAGE_BODY_SOURCE"),
                FakeColumn.SmallInt("RDB$VALID_BODY_FLAG"), FakeColumn.Char("RDB$OWNER_NAME"), FakeColumn.TextBlob("RDB$DESCRIPTION"),
                FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. packages]),
        _ when sql == Queries.Packages => Throwable(sql,
            [FakeColumn.Char("RDB$PACKAGE_NAME"), FakeColumn.TextBlob("RDB$PACKAGE_HEADER_SOURCE"), FakeColumn.TextBlob("RDB$PACKAGE_BODY_SOURCE"),
                FakeColumn.Boolean("RDB$SQL_SECURITY"), FakeColumn.SmallInt("RDB$VALID_BODY_FLAG"), FakeColumn.Char("RDB$OWNER_NAME"),
                FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. packages]),
        _ when sql == Queries.TriggersFirebird3 => Throwable(sql,
            [FakeColumn.Char("RDB$TRIGGER_NAME"), FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.BigInt("RDB$TRIGGER_TYPE"),
                FakeColumn.SmallInt("RDB$TRIGGER_SEQUENCE"), FakeColumn.SmallInt("RDB$TRIGGER_INACTIVE"), FakeColumn.TextBlob("RDB$TRIGGER_SOURCE"),
                FakeColumn.Char("RDB$ENGINE_NAME"), FakeColumn.VarChar("RDB$ENTRYPOINT"), FakeColumn.TextBlob("RDB$DESCRIPTION"),
                FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. triggers]),
        _ when sql == Queries.Triggers => Throwable(sql,
            [FakeColumn.Char("RDB$TRIGGER_NAME"), FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.BigInt("RDB$TRIGGER_TYPE"),
                FakeColumn.SmallInt("RDB$TRIGGER_SEQUENCE"), FakeColumn.SmallInt("RDB$TRIGGER_INACTIVE"), FakeColumn.TextBlob("RDB$TRIGGER_SOURCE"),
                FakeColumn.Char("RDB$ENGINE_NAME"), FakeColumn.VarChar("RDB$ENTRYPOINT"), FakeColumn.Boolean("RDB$SQL_SECURITY"),
                FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG")], [.. triggers]),
        _ when sql == Queries.Privileges => Throwable(sql, PrivilegeShape, [.. privileges]),
        // Every collection a test did not name: the correctly-shaped nothing — still through
        // Throwable, so a ThrowOnRead keyed on any query a run reads fires wherever a test asks it,
        // never only where two collections happened to wire it.
        _ => Throwable(sql, []),
    };

    // The five rows by which a Firebird 4 server differs from a Firebird 3 one: the security column the
    // fourth release added to the relations of everything a header can declare it on. RDB$CONDITION_SOURCE
    // is Firebird 5's, and is absent — an FB4 server has partial indices' column nowhere.
    static readonly object?[][] Firebird4CatalogColumns =
    [
        [CatalogRows.Char("RDB$RELATIONS"), CatalogRows.Char("RDB$SQL_SECURITY")],
        [CatalogRows.Char("RDB$PROCEDURES"), CatalogRows.Char("RDB$SQL_SECURITY")],
        [CatalogRows.Char("RDB$FUNCTIONS"), CatalogRows.Char("RDB$SQL_SECURITY")],
        [CatalogRows.Char("RDB$PACKAGES"), CatalogRows.Char("RDB$SQL_SECURITY")],
        [CatalogRows.Char("RDB$TRIGGERS"), CatalogRows.Char("RDB$SQL_SECURITY")],
    ];

    // A scripted mid-fetch failure rides on the table the query builds: the first Read throws.
    FakeTable Throwable(string sql, FakeColumn[] columns, params object?[][] rows) =>
        new(columns) { Rows = rows, ThrowOnRead = throwOnRead.GetValueOrDefault(sql) };

    // The one column set each scripted query maps by — the names the mappers look up, in query order.
    static readonly FakeColumn[] ColumnShape =
    [
        FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"), FakeColumn.SmallInt("RDB$FIELD_POSITION"),
        FakeColumn.Char("RDB$FIELD_SOURCE"), FakeColumn.SmallInt("RDB$NULL_FLAG"), FakeColumn.TextBlob("RDB$DEFAULT_SOURCE"),
        FakeColumn.SmallInt("RDB$COLLATION_ID"), FakeColumn.SmallInt("RDB$IDENTITY_TYPE"), FakeColumn.Char("RDB$GENERATOR_NAME"),
        FakeColumn.TextBlob("RDB$DESCRIPTION"), FakeColumn.SmallInt("RDB$SYSTEM_FLAG"), FakeColumn.SmallInt("RDB$FIELD_TYPE"),
        FakeColumn.SmallInt("RDB$FIELD_SUB_TYPE"), FakeColumn.SmallInt("RDB$FIELD_LENGTH"), FakeColumn.SmallInt("RDB$FIELD_SCALE"),
        FakeColumn.SmallInt("RDB$FIELD_PRECISION"), FakeColumn.SmallInt("RDB$CHARACTER_LENGTH"), FakeColumn.SmallInt("RDB$CHARACTER_SET_ID"),
        FakeColumn.SmallInt("DOMAIN_COLLATION_ID"), FakeColumn.SmallInt("RDB$SEGMENT_LENGTH"), FakeColumn.SmallInt("RDB$DIMENSIONS"),
        FakeColumn.TextBlob("RDB$COMPUTED_SOURCE"), FakeColumn.SmallInt("DOMAIN_SYSTEM_FLAG"),
        FakeColumn.BigInt("IDENTITY_INITIAL_VALUE"), FakeColumn.Integer("IDENTITY_INCREMENT"),
    ];

    static readonly FakeColumn[] PrivilegeShape =
    [
        FakeColumn.Char("RDB$USER"), FakeColumn.Char("RDB$GRANTOR"), FakeColumn.VarChar("RDB$PRIVILEGE"),
        FakeColumn.SmallInt("RDB$GRANT_OPTION"), FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"),
        FakeColumn.SmallInt("RDB$USER_TYPE"), FakeColumn.SmallInt("RDB$OBJECT_TYPE"),
    ];

    // One row of RDB$USER_PRIVILEGES as its query selects it, trimmed the way the catalog keeps it.
    static object?[] PrivilegeRow(string user, string? grantor, char code, short grantOption, string subject,
        string? field, short userType, short subjectType) =>
    [
        Pad(user), grantor is null ? null : Pad(grantor), code.ToString().PadRight(6), grantOption, Pad(subject),
        field is null ? null : Pad(field), userType, subjectType,
    ];

    // One row of RDB$RELATION_FIELDS as its query selects it: the column's own cells and the type of
    // the domain it names (an engine record here — INTEGER — which no user domain is).
    static object?[] ColumnRow(string relation, string name, int position, short? notNull = null, string domain = "RDB$1",
        short? identityType = null, string? generator = null, string? defaultSource = null) =>
    [
        Pad(relation), Pad(name), (short)position, Pad(domain), notNull,
        defaultSource is null ? null : CatalogRows.Blob(defaultSource), null, identityType,
        generator is null ? null : Pad(generator), null, (short)0, (short)7, (short)0, (short)4, (short)0, null,
        null, null, null, null, (short)0, null, (short)1, null, null,
    ];

    // One row of RDB$DEPENDENCIES as its query selects it: the computed column's table and column,
    // and the object the expression reads.
    static readonly FakeColumn[] DependencyColumns =
        [FakeColumn.Char("RDB$RELATION_NAME"), FakeColumn.Char("RDB$FIELD_NAME"),
            FakeColumn.Char("RDB$DEPENDED_ON_NAME"), FakeColumn.SmallInt("RDB$DEPENDED_ON_TYPE")];

    static string Pad(string text) => CatalogRows.Char(text);
}
