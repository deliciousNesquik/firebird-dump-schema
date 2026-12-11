namespace FirebirdDumpSchema;

/// <summary>
/// Everything the catalog says about one database, read once and complete: the database itself, then
/// one list per collection, in the canonical category order. Immutable, and the seam the DDL layers
/// consume — no catalog SQL reaches them. <see cref="CatalogReader"/> fills it a collection at a time,
/// each read returning the snapshot with that collection replaced, so that a collection re-read on
/// another connection (the fallback character set) takes its place and nothing else moves.
/// </summary>
/// <param name="DatabaseInfo">The database: its dialect, comment, default character set and owner.</param>
/// <param name="Roles">Every role, the engine's included (<see cref="RoleRecord.IsSystem"/> says which).</param>
/// <param name="Collations">Every collation, the engine's included (<see cref="CollationRecord.IsSystem"/> says which), by name.</param>
/// <param name="ExternalFunctions">The legacy UDFs, by name.</param>
/// <param name="Generators">The user sequences, by name.</param>
/// <param name="Exceptions">The user exceptions, by name.</param>
/// <param name="Domains">The user domains, by name.</param>
/// <param name="Tables">The user tables, by name, each with its columns.</param>
/// <param name="TableDependencies">One row per object a user table's computed column reads, as the engine keeps it in <c>RDB$DEPENDENCIES</c>: the apply order of the tables reads this.</param>
/// <param name="Indices">The user indices that are not a constraint's, by name.</param>
/// <param name="Functions">The PSQL and external-engine functions, by name.</param>
/// <param name="Views">The user views, by name, each with its columns.</param>
/// <param name="Procedures">The procedures that are not in a package, by name.</param>
/// <param name="Packages">The user packages, by name.</param>
/// <param name="Triggers">The user triggers, by name.</param>
/// <param name="Privileges">Every row of <c>RDB$USER_PRIVILEGES</c>, as a <see cref="PrivilegeRow"/>.</param>
/// <param name="CharacterSets">Every character set, the engine's included, by name.</param>
/// <param name="Constraints">The constraints of the user tables, by table and name — NOT NULL constraints made from the columns among them.</param>
public sealed record CatalogSnapshot(
    DatabaseInfo DatabaseInfo,
    IReadOnlyList<RoleRecord> Roles,
    IReadOnlyList<CollationRecord> Collations,
    IReadOnlyList<ExternalFunctionRecord> ExternalFunctions,
    IReadOnlyList<GeneratorRecord> Generators,
    IReadOnlyList<ExceptionRecord> Exceptions,
    IReadOnlyList<DomainRecord> Domains,
    IReadOnlyList<TableRecord> Tables,
    IReadOnlyList<DependencyRecord> TableDependencies,
    IReadOnlyList<IndexRecord> Indices,
    IReadOnlyList<FunctionRecord> Functions,
    IReadOnlyList<ViewRecord> Views,
    IReadOnlyList<ProcedureRecord> Procedures,
    IReadOnlyList<PackageRecord> Packages,
    IReadOnlyList<TriggerRecord> Triggers,
    IReadOnlyList<PrivilegeRow> Privileges,
    IReadOnlyList<CharacterSetRecord> CharacterSets,
    IReadOnlyList<ConstraintRecord> Constraints)
{
    /// <summary>
    /// The snapshot before anything is read: every collection empty, the database's dialect 0. A reader
    /// starts from it; a snapshot handed around before <see cref="DatabaseInfo"/> was read has that
    /// dialect, which no database has.
    /// </summary>
    public static readonly CatalogSnapshot Empty = new(new DatabaseInfo(0, null, null, null),
        [], [], [], [], [], [], [], [], [], [], [], [], [], [], [], [], []);
}

/// <summary>
/// One collection of the catalog as the reader walks it: its name — what a warning about a collection
/// names, the names the Python tool used — and its read, which runs the collection's queries on a
/// reader's connection and returns the snapshot with the collection replaced. A read is the unit a
/// re-read on another connection replaces.
/// </summary>
/// <param name="Name">The collection's name, <c>domains</c>, <c>tables</c>, <c>functions</c>…</param>
/// <param name="Read">The read: (<paramref name="reader"/>, snapshot so far) → the snapshot with this collection in place.</param>
public sealed record CatalogCollection(string Name, Func<CatalogReader, CatalogSnapshot, CatalogSnapshot> Read);
