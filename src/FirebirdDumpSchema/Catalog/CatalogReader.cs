using System.Globalization;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema;

/// <summary>
/// Reads the catalog of one connection, a collection at a time (<see cref="Collections"/>). A
/// collection's read runs its queries — the constants of <see cref="Queries"/>, never anything built —
/// and maps the rows into the snapshot (<see cref="CatalogMapping"/>), returning the snapshot with that
/// collection replaced: the unit a re-read on another connection (the fallback character set) swaps.
/// <see cref="ReadAll"/> walks every collection in the canonical category order; <see cref="Read"/>
/// reads one. A failure of a read — text that is not text in the connection's character set, a server
/// error — is let out to the caller.
/// </summary>
public sealed class CatalogReader
{
    readonly CatalogConnection connection;
    CatalogColumns? columns;

    public CatalogReader(CatalogConnection connection)
    {
        this.connection = connection;
    }

    /// <summary>
    /// The collections in the canonical category order, by the names the Python tool gave them — what a
    /// warning about a collection re-read on the fallback connection names. The database comes first.
    /// <c>functions</c> reads <c>RDB$FUNCTIONS</c> once and fills both the legacy UDFs and the functions;
    /// a table's or view's read brings its columns, a procedure's its parameters, an index's its
    /// segments, and the constraints' read brings their segments, their checks and the NOT NULL columns.
    /// The domains' read and the tables' each read <c>RDB$FIELD_DIMENSIONS</c> too: the bounds of an
    /// array domain's dimensions, and of an array column's.
    /// </summary>
    public IReadOnlyList<CatalogCollection> Collections { get; } =
    [
        new("database", ReadDatabase),
        new("roles", ReadRoles),
        new("collations", ReadCollations),
        new("functions", ReadFunctions),
        new("generators", ReadGenerators),
        new("exceptions", ReadExceptions),
        new("domains", ReadDomains),
        new("tables", ReadTables),
        new("indices", ReadIndices),
        new("views", ReadViews),
        new("procedures", ReadProcedures),
        new("packages", ReadPackages),
        new("triggers", ReadTriggers),
        new("privileges", ReadPrivileges),
        new("character_sets", ReadCharacterSets),
        new("constraints", ReadConstraints),
    ];

    /// <summary>
    /// Every collection, in order. The server's catalog is asked for its own columns first, so the form
    /// of every version-dependent query is settled before one of them runs.
    /// </summary>
    public CatalogSnapshot ReadAll()
    {
        columns ??= new CatalogColumns(connection.Fetch(Queries.CatalogColumns));
        var snapshot = CatalogSnapshot.Empty;
        foreach (var collection in Collections)
        {
            snapshot = collection.Read(this, snapshot);
        }
        return snapshot;
    }

    /// <summary>
    /// One collection on the connection: <paramref name="into"/> with the collection replaced. Nothing
    /// else of the snapshot moves, and the collection's queries are the only ones run.
    /// </summary>
    public CatalogSnapshot Read(CatalogCollection collection, CatalogSnapshot into) => collection.Read(this, into);

    // The rows of a query on the connection, complete: for the reader's own collections. The catalog's
    // SQL stays in this folder — a consumer of the snapshot never fetches (the fetches are internal, and
    // the tests see them through InternalsVisibleTo).
    internal IReadOnlyList<CatalogRow> Fetch(string sql) => connection.Fetch(sql);

    /// <summary><see cref="ReadAll"/> on a reader made for the connection.</summary>
    public static CatalogSnapshot ReadAll(CatalogConnection connection) => new CatalogReader(connection).ReadAll();

    // The system tables' columns as this server has them, read once per reader.
    CatalogColumns Columns => columns ??= new CatalogColumns(connection.Fetch(Queries.CatalogColumns));


    // The form of a query for this server: the current one where the catalog has the column the form
    // selects, the earlier engines' where it does not.
    static string Form(CatalogReader reader, string relation, string column, string current, string earlier) =>
        reader.Columns.Has(relation, column) ? current : earlier;

    static CatalogSnapshot ReadDatabase(CatalogReader reader, CatalogSnapshot into) =>
        into with { DatabaseInfo = CatalogMapping.Database(Dialect(reader), TheRowOf(reader.Fetch(Queries.Database), "RDB$DATABASE")) };

    // The database's SQL dialect is the one fact of it no RDB$ table carries: it is in MON$DATABASE,
    // which a user without access to the monitoring tables cannot read. What the server said — the
    // provider's FbException, its message folded onto the warning's line — is a fact about the database:
    // the dialect is 3 then, the dialect of every database created in this century, and the operator is
    // told where it could not be read from. Everything else is let out as it is everywhere: a disposed
    // connection, a text the character set cannot decode, a bug.
    static int Dialect(CatalogReader reader)
    {
        try
        {
            return TheRowOf(reader.Fetch(Queries.Dialect), "MON$DATABASE").Int("MON$SQL_DIALECT") ?? 3;
        }
        catch (FbException ex)
        {
            Log.Warning($"the SQL dialect of the database could not be read from the monitoring tables ({CatalogText.OneLine(ex.Message)}); 3 is assumed");
            return 3;
        }
    }

    // The one row a system table of a single row has.
    static CatalogRow TheRowOf(IReadOnlyList<CatalogRow> rows, string table) =>
        rows.Count == 1 ? rows[0]
            : throw new InvalidOperationException($"{table} returned {rows.Count.ToString(CultureInfo.InvariantCulture)} rows; one was expected");

    static CatalogSnapshot ReadRoles(CatalogReader reader, CatalogSnapshot into) =>
        into with { Roles = CatalogMapping.Roles(reader.Fetch(Queries.Roles)) };

    static CatalogSnapshot ReadCollations(CatalogReader reader, CatalogSnapshot into) =>
        into with { Collations = CatalogMapping.Collations(reader.Fetch(Queries.Collations)) };

    static CatalogSnapshot ReadFunctions(CatalogReader reader, CatalogSnapshot into)
    {
        var (external, functions) = CatalogMapping.Functions(
            reader.Fetch(Form(reader, "RDB$FUNCTIONS", "RDB$SQL_SECURITY", Queries.Functions, Queries.FunctionsFirebird3)),
            reader.Fetch(Queries.FunctionArguments));
        return into with { ExternalFunctions = external, Functions = functions };
    }

    static CatalogSnapshot ReadGenerators(CatalogReader reader, CatalogSnapshot into) =>
        into with { Generators = CatalogMapping.Generators(reader.Fetch(Queries.Generators)) };

    static CatalogSnapshot ReadExceptions(CatalogReader reader, CatalogSnapshot into) =>
        into with { Exceptions = CatalogMapping.Exceptions(reader.Fetch(Queries.Exceptions)) };

    // The domains, then the bounds of the array ones: each collection's read fetches what it resolves by,
    // so that a re-read of it on another connection brings its own.
    static CatalogSnapshot ReadDomains(CatalogReader reader, CatalogSnapshot into) =>
        into with { Domains = CatalogMapping.Domains(reader.Fetch(Queries.Domains), reader.Fetch(Queries.FieldDimensions)) };

    static CatalogSnapshot ReadTables(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Tables = CatalogMapping.Tables(
                reader.Fetch(Form(reader, "RDB$RELATIONS", "RDB$SQL_SECURITY", Queries.Tables, Queries.TablesFirebird3)),
                reader.Fetch(Queries.TableColumns), reader.Fetch(Queries.FieldDimensions)),
            // The computed columns' dependencies ride with the tables they belong to: one collection, so
            // a fallback-charset re-read keeps the columns and their edges from one transaction.
            TableDependencies = CatalogMapping.Dependencies(reader.Fetch(Queries.TableDependencies)),
        };

    static CatalogSnapshot ReadIndices(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Indices = CatalogMapping.Indices(
                reader.Fetch(Form(reader, "RDB$INDICES", "RDB$CONDITION_SOURCE", Queries.Indices, Queries.IndicesFirebird4)),
                reader.Fetch(Queries.IndexSegments)),
        };

    static CatalogSnapshot ReadViews(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Views = CatalogMapping.Views(
                reader.Fetch(Form(reader, "RDB$RELATIONS", "RDB$SQL_SECURITY", Queries.Views, Queries.ViewsFirebird3)),
                reader.Fetch(Queries.ViewColumns)),
        };

    static CatalogSnapshot ReadProcedures(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Procedures = CatalogMapping.Procedures(
                reader.Fetch(Form(reader, "RDB$PROCEDURES", "RDB$SQL_SECURITY", Queries.Procedures, Queries.ProceduresFirebird3)),
                reader.Fetch(Queries.ProcedureParameters)),
        };

    static CatalogSnapshot ReadPackages(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Packages = CatalogMapping.Packages(
                reader.Fetch(Form(reader, "RDB$PACKAGES", "RDB$SQL_SECURITY", Queries.Packages, Queries.PackagesFirebird3))),
        };

    static CatalogSnapshot ReadTriggers(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Triggers = CatalogMapping.Triggers(
                reader.Fetch(Form(reader, "RDB$TRIGGERS", "RDB$SQL_SECURITY", Queries.Triggers, Queries.TriggersFirebird3))),
        };

    static CatalogSnapshot ReadPrivileges(CatalogReader reader, CatalogSnapshot into) =>
        into with { Privileges = CatalogMapping.Privileges(reader.Fetch(Queries.Privileges)) };

    static CatalogSnapshot ReadCharacterSets(CatalogReader reader, CatalogSnapshot into) =>
        into with { CharacterSets = CatalogMapping.CharacterSets(reader.Fetch(Queries.CharacterSets)) };

    static CatalogSnapshot ReadConstraints(CatalogReader reader, CatalogSnapshot into) =>
        into with
        {
            Constraints = CatalogMapping.Constraints(
                reader.Fetch(Queries.Constraints), reader.Fetch(Queries.ConstraintSegments), reader.Fetch(Queries.CheckSources),
                reader.Fetch(Queries.NotNullColumns)),
        };
}
