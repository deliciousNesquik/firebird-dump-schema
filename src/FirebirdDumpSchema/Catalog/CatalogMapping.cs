namespace FirebirdDumpSchema;

/// <summary>
/// The records of the collections, made from the rows their queries (<see cref="Queries"/>) return:
/// the catalog's codes and its padded CHAR columns into names, flags and sources. Everything here is a
/// function of rows — nothing connects — so every rule is pinned with rows built by hand
/// (<c>CatalogMappingTests</c>, <c>TableMappingTests</c>, <c>RoutineMappingTests</c>) and the reader is
/// left with the fetching. The system objects the queries leave out are left out here again, by the
/// same rule — <c>RDB$SYSTEM_FLAG</c> NULL or 0 — so that the rule lives in one place, this one.
/// </summary>
internal static class CatalogMapping
{
    const string SystemFlag = "RDB$SYSTEM_FLAG";
    const string SqlSecurity = "RDB$SQL_SECURITY";

    // ---- what is a user object ----

    // A user object's RDB$SYSTEM_FLAG is 0 — or NULL, in a database born on InterBase.
    static bool IsUser(int? systemFlag) => !CatalogText.IsSystem(systemFlag);

    // A domain is the engine's by its flag — or by its name: the records it makes for a column that is
    // not based on a domain are RDB$-prefixed, and in some databases their flag is not set.
    static bool IsUserDomain(string name, int? systemFlag) =>
        IsUser(systemFlag) && !name.StartsWith("RDB$", StringComparison.Ordinal);

    // A routine in a package is part of the package's source, not a routine of the dump.
    static bool IsPackaged(CatalogRow row) => !string.IsNullOrEmpty(CatalogText.Optional(row, "RDB$PACKAGE_NAME"));

    // RDB$SQL_SECURITY, where the server's catalog has the column: TRUE is DEFINER, FALSE INVOKER, NULL
    // nothing declared. A Firebird 3 server has no such column, and its query does not select it.
    static bool? SqlSecurityOf(CatalogRow row) =>
        !row.Has(SqlSecurity) ? null : row.Short(SqlSecurity) is { } flag ? flag != 0 : null;

    // ---- values ----

    static int Int(CatalogRow row, string column) => row.Int(column) ?? throw Null(column);

    static long Long(CatalogRow row, string column) => row.Long(column) ?? throw Null(column);

    static InvalidOperationException Null(string column) => new($"column {column} of the catalog is NULL");

    // A SMALLINT flag — RDB$NULL_FLAG and its like: set when the column is there and is not 0. A NULL is
    // not a set flag (and a lifted comparison would say otherwise: null != 0 is true).
    static bool Flag(CatalogRow row, string column) => row.Short(column) is { } value && value != 0;

    // A CHAR column that says nothing — blank, not NULL — reads as nothing.
    static string? Text(string? value) => value is { Length: > 0 } ? value : null;

    // A text column a query for an older engine does not select: nothing there, and nothing declared.
    static string? SourceWhereSelected(CatalogRow row, string column) => row.Has(column) ? row.Text(column) : null;

    static string Name(CatalogRow row, string column) => CatalogText.Name(row, column);

    static string? Optional(CatalogRow row, string column) => CatalogText.Optional(row, column);

    static string? Source(CatalogRow row, string column) => CatalogText.Source(row, column);

    // ---- the database ----

    /// <summary><c>RDB$DATABASE</c>'s one row, with the dialect read from <c>MON$DATABASE</c>.</summary>
    public static DatabaseInfo Database(int dialect, CatalogRow row) =>
        new(dialect, Source(row, "RDB$DESCRIPTION"), Optional(row, "RDB$CHARACTER_SET_NAME"), Optional(row, "RDB$OWNER_NAME"));

    // ---- the simple collections ----

    /// <summary>Every role, the engine's included: who holds <c>RDB$ADMIN</c> is written to the database file.</summary>
    public static IReadOnlyList<RoleRecord> Roles(IEnumerable<CatalogRow> rows) =>
        rows.Select(Role).OrderBy(role => role.Name, StringComparer.Ordinal).ToArray();

    static RoleRecord Role(CatalogRow row) =>
        new(Name(row, "RDB$ROLE_NAME"), Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    /// <summary>Every collation, the engine's included — a <c>COLLATE</c> of any kind resolves through them.</summary>
    public static IReadOnlyList<CollationRecord> Collations(IEnumerable<CatalogRow> rows) =>
        rows.Select(Collation).OrderBy(collation => collation.Name, StringComparer.Ordinal).ToArray();

    static CollationRecord Collation(CatalogRow row) => new(
        Name(row, "RDB$COLLATION_NAME"), Int(row, "RDB$COLLATION_ID"), Int(row, "RDB$CHARACTER_SET_ID"), Optional(row, "RDB$BASE_COLLATION_NAME"),
        row.Short("RDB$COLLATION_ATTRIBUTES") ?? 0, Source(row, "RDB$SPECIFIC_ATTRIBUTES"), Optional(row, "RDB$OWNER_NAME"),
        Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    /// <summary>Every character set, the engine's included.</summary>
    public static IReadOnlyList<CharacterSetRecord> CharacterSets(IEnumerable<CatalogRow> rows) =>
        rows.Select(CharacterSet).OrderBy(set => set.Name, StringComparer.Ordinal).ToArray();

    static CharacterSetRecord CharacterSet(CatalogRow row) => new(
        Name(row, "RDB$CHARACTER_SET_NAME"), Int(row, "RDB$CHARACTER_SET_ID"), Optional(row, "RDB$DEFAULT_COLLATE_NAME"),
        row.Short("RDB$BYTES_PER_CHARACTER"), Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    /// <summary>The user sequences. An identity column's internal one is the engine's — flag 6 — and is left out.</summary>
    public static IReadOnlyList<GeneratorRecord> Generators(IEnumerable<CatalogRow> rows) =>
        rows.Select(Generator).Where(generator => IsUser(generator.SystemFlag)).OrderBy(generator => generator.Name, StringComparer.Ordinal).ToArray();

    static GeneratorRecord Generator(CatalogRow row) => new(
        Name(row, "RDB$GENERATOR_NAME"), row.Long("RDB$INITIAL_VALUE"), row.Int("RDB$GENERATOR_INCREMENT"), Optional(row, "RDB$OWNER_NAME"),
        Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    /// <summary>The user exceptions.</summary>
    public static IReadOnlyList<ExceptionRecord> Exceptions(IEnumerable<CatalogRow> rows) =>
        rows.Select(Exception).Where(exception => IsUser(exception.SystemFlag)).OrderBy(exception => exception.Name, StringComparer.Ordinal).ToArray();

    static ExceptionRecord Exception(CatalogRow row) => new(
        Name(row, "RDB$EXCEPTION_NAME"), Int(row, "RDB$EXCEPTION_NUMBER"), Source(row, "RDB$MESSAGE") ?? "", Optional(row, "RDB$OWNER_NAME"),
        Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    /// <summary>The user domains, an array one with the bounds of its dimensions (<see cref="Queries.FieldDimensions"/>).</summary>
    public static IReadOnlyList<DomainRecord> Domains(IEnumerable<CatalogRow> rows, IEnumerable<CatalogRow> dimensionRows)
    {
        var bounds = Bounds(dimensionRows);
        return rows.Select(row => Domain(row, bounds)).Where(domain => IsUserDomain(domain.Name, domain.SystemFlag))
            .OrderBy(domain => domain.Name, StringComparer.Ordinal).ToArray();
    }

    static DomainRecord Domain(CatalogRow row, IReadOnlyDictionary<string, IReadOnlyList<(int Lower, int Upper)>> bounds)
    {
        var name = Name(row, "RDB$FIELD_NAME");
        return new DomainRecord(name, WithBounds(Type(row, "RDB$COLLATION_ID"), bounds, name), Source(row, "RDB$VALIDATION_SOURCE"),
            CatalogText.Default(Source(row, "RDB$DEFAULT_SOURCE")), CatalogText.Computed(Source(row, "RDB$COMPUTED_SOURCE"), name),
            Flag(row, "RDB$NULL_FLAG"), Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));
    }

    /// <summary>
    /// Every privilege as a <see cref="PrivilegeRow"/>: the codes raw, the names trimmed of their CHAR
    /// padding — <c>D</c> of a default role membership, the grantee, the grantor and the subject are
    /// compared exactly downstream. An all-blank field name is no column.
    /// </summary>
    public static IReadOnlyList<PrivilegeRow> Privileges(IEnumerable<CatalogRow> rows) => rows.Select(Privilege).ToArray();

    static PrivilegeRow Privilege(CatalogRow row)
    {
        var privilege = Name(row, "RDB$PRIVILEGE");
        if (privilege.Length != 1)
        {
            // The engine writes one letter; anything else is no privilege the renderer could read.
            throw new InvalidOperationException($"RDB$PRIVILEGE {Layout.Quote(privilege)} on {Name(row, "RDB$RELATION_NAME")} is not a privilege code");
        }
        return new PrivilegeRow(Name(row, "RDB$USER"), privilege[0], Name(row, "RDB$RELATION_NAME"),
            row.Short("RDB$OBJECT_TYPE"), row.Short("RDB$USER_TYPE"), Text(Optional(row, "RDB$FIELD_NAME")),
            row.Short("RDB$GRANT_OPTION") is > 0, Optional(row, "RDB$GRANTOR"));
    }

    // ---- tables, views and their columns ----

    // The type columns of a row, without bounds: a domain's own, or the domain's a column, parameter or
    // argument is based on.
    static DataTypeInfo Type(CatalogRow row, string collationColumn) => new(
        row.Short("RDB$FIELD_TYPE") ?? throw Null("RDB$FIELD_TYPE"), row.Short("RDB$FIELD_SUB_TYPE") ?? 0,
        row.Short("RDB$FIELD_LENGTH") ?? 0, row.Short("RDB$FIELD_SCALE") ?? 0, row.Short("RDB$FIELD_PRECISION"),
        row.Short("RDB$CHARACTER_LENGTH"), row.Short("RDB$CHARACTER_SET_ID"), row.Short(collationColumn),
        row.Short("RDB$SEGMENT_LENGTH"), row.Short("RDB$DIMENSIONS"), null);

    // The bounds of every array field's dimensions by the field's name in RDB$FIELDS — a domain's own, or
    // the record a column is based on — each in dimension order: RDB$DIMENSION counts from 0, and the
    // rows are sorted by it again here, whatever order they came in.
    static IReadOnlyDictionary<string, IReadOnlyList<(int Lower, int Upper)>> Bounds(IEnumerable<CatalogRow> rows) =>
        rows.GroupBy(row => Name(row, "RDB$FIELD_NAME"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<(int Lower, int Upper)>)group.OrderBy(row => Int(row, "RDB$DIMENSION"))
                    .Select(row => (Int(row, "RDB$LOWER_BOUND"), Int(row, "RDB$UPPER_BOUND"))).ToArray(),
                StringComparer.Ordinal);

    // The type with the bounds of the field <paramref name="field"/> names, when it is an array: none
    // for a field the table has no row for, and no bounds made up.
    static DataTypeInfo WithBounds(DataTypeInfo type, IReadOnlyDictionary<string, IReadOnlyList<(int Lower, int Upper)>> bounds, string field) =>
        bounds.GetValueOrDefault(field) is { } ofField ? type with { Bounds = ofField } : type;

    /// <summary>
    /// The user tables, each with its columns by position — an array column with the bounds of the
    /// dimensions of the field it is based on, a domain's or the engine's record for it
    /// (<see cref="Queries.FieldDimensions"/>).
    /// </summary>
    public static IReadOnlyList<TableRecord> Tables(IEnumerable<CatalogRow> tables, IEnumerable<CatalogRow> columns, IEnumerable<CatalogRow> dimensionRows)
    {
        var columnsOf = Columns(columns, Bounds(dimensionRows));
        return tables.Select(row => Table(row, columnsOf.GetValueOrDefault(Name(row, "RDB$RELATION_NAME")) ?? []))
            .Where(table => IsUser(table.SystemFlag)).OrderBy(table => table.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// The computed columns' dependency rows, in the query's order (relation, column, target — all
    /// ordinal): the apply order of the tables reads this. Names are trimmed like every mapped name.
    /// </summary>
    public static IReadOnlyList<DependencyRecord> Dependencies(IEnumerable<CatalogRow> rows) =>
        rows.Select(row => new DependencyRecord(
                Name(row, "RDB$RELATION_NAME"), Name(row, "RDB$FIELD_NAME"),
                Name(row, "RDB$DEPENDED_ON_NAME"), Int(row, "RDB$DEPENDED_ON_TYPE")))
            .ToArray();

    static TableRecord Table(CatalogRow row, IReadOnlyList<ColumnRecord> columns) =>
        new(Name(row, "RDB$RELATION_NAME"), Int(row, "RDB$RELATION_TYPE"), SqlSecurityOf(row), Text(Source(row, "RDB$EXTERNAL_FILE")),
            Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag), columns);

    // The user columns by table, by position. A column of a table that is not among the tables is
    // nobody's here; the queries select both by the same rule, so there is none.
    static IReadOnlyDictionary<string, IReadOnlyList<ColumnRecord>> Columns(IEnumerable<CatalogRow> rows,
        IReadOnlyDictionary<string, IReadOnlyList<(int Lower, int Upper)>> bounds) =>
        rows.Select(row => Column(row, bounds)).Where(column => IsUser(column.SystemFlag))
            .GroupBy(column => column.RelationName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<ColumnRecord>)group.OrderBy(column => column.Position).ToArray(), StringComparer.Ordinal);

    static ColumnRecord Column(CatalogRow row, IReadOnlyDictionary<string, IReadOnlyList<(int Lower, int Upper)>> bounds)
    {
        var relation = Name(row, "RDB$RELATION_NAME");
        var name = Name(row, "RDB$FIELD_NAME");
        var domain = Name(row, "RDB$FIELD_SOURCE");
        return new ColumnRecord(relation, name, Int(row, "RDB$FIELD_POSITION"), domain, IsUserDomain(domain, row.Short("DOMAIN_SYSTEM_FLAG")),
            WithBounds(Type(row, "DOMAIN_COLLATION_ID"), bounds, domain),
            CatalogText.Default(Source(row, "RDB$DEFAULT_SOURCE")), CatalogText.Computed(Source(row, "RDB$COMPUTED_SOURCE"), $"{relation}.{name}"),
            Flag(row, "RDB$NULL_FLAG"),
            row.Short("RDB$IDENTITY_TYPE") is { } identity
                ? new IdentityInfo(identity, Name(row, "RDB$GENERATOR_NAME"), row.Long("IDENTITY_INITIAL_VALUE"), row.Int("IDENTITY_INCREMENT"))
                : null,
            row.Short("RDB$COLLATION_ID"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));
    }

    /// <summary>The user views, each with its columns by position.</summary>
    public static IReadOnlyList<ViewRecord> Views(IEnumerable<CatalogRow> views, IEnumerable<CatalogRow> columns)
    {
        var columnsOf = columns.GroupBy(row => Name(row, "RDB$RELATION_NAME"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<ViewColumnRecord>)group.OrderBy(row => Int(row, "RDB$FIELD_POSITION"))
                    .Select(row => new ViewColumnRecord(Name(row, "RDB$FIELD_NAME"), Int(row, "RDB$FIELD_POSITION"), Source(row, "RDB$DESCRIPTION")))
                    .ToArray(),
                StringComparer.Ordinal);
        return views.Where(row => IsUser(row.Short(SystemFlag)))
            .Select(row => new ViewRecord(Name(row, "RDB$RELATION_NAME"), Source(row, "RDB$VIEW_SOURCE"), SqlSecurityOf(row),
                Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag),
                columnsOf.GetValueOrDefault(Name(row, "RDB$RELATION_NAME")) ?? []))
            .OrderBy(view => view.Name, StringComparer.Ordinal).ToArray();
    }

    // ---- constraints ----

    // A row of RDB$RELATION_CONSTRAINTS, before its partner is resolved.
    sealed record ConstraintRow(string Name, string Relation, ConstraintKind Kind, bool Deferrable, bool InitiallyDeferred, string? Index,
        string? Partner, string? Match, string? Update, string? Delete, int? RelationSystemFlag);

    /// <summary>
    /// The constraints of the user tables, by table and name: primary keys, unique keys, foreign keys and
    /// checks from <c>RDB$RELATION_CONSTRAINTS</c> — a foreign key with the table and columns it
    /// references, through the constraints of every table — and one NOT NULL constraint per column that
    /// does not accept NULL, made from the columns and named after them.
    /// </summary>
    public static IReadOnlyList<ConstraintRecord> Constraints(IEnumerable<CatalogRow> constraints, IEnumerable<CatalogRow> segmentRows,
        IEnumerable<CatalogRow> checkSources, IEnumerable<CatalogRow> notNullColumns)
    {
        var segments = Segments(segmentRows);
        // Two triggers to a CHECK, with one text between them: the first row of a constraint says it.
        var checks = checkSources.GroupBy(row => Name(row, "RDB$CONSTRAINT_NAME"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Source(group.First(), "RDB$TRIGGER_SOURCE"), StringComparer.Ordinal);
        // Every table's constraints, by name: a foreign key of a user table may reference an engine table's.
        var byName = constraints.Select(Constraint).Where(constraint => constraint.Kind != ConstraintKind.NotNull)
            .ToDictionary(constraint => constraint.Name, StringComparer.Ordinal);
        var result = new List<ConstraintRecord>();
        foreach (var constraint in byName.Values.Where(constraint => IsUser(constraint.RelationSystemFlag)))
        {
            var partner = byName.GetValueOrDefault(constraint.Partner ?? "");
            result.Add(new ConstraintRecord(constraint.Relation, constraint.Name, constraint.Kind,
                segments.GetValueOrDefault(constraint.Index ?? "") ?? [], constraint.Index,
                partner?.Relation, constraint.Partner, partner is null ? null : segments.GetValueOrDefault(partner.Index ?? "") ?? [],
                constraint.Match, constraint.Update, constraint.Delete, checks.GetValueOrDefault(constraint.Name),
                constraint.Deferrable, constraint.InitiallyDeferred));
        }
        result.AddRange(notNullColumns.Select(row => new ConstraintRecord(Name(row, "RDB$RELATION_NAME"), Name(row, "RDB$FIELD_NAME"),
            ConstraintKind.NotNull, [Name(row, "RDB$FIELD_NAME")], null, null, null, null, null, null, null, null, false, false)));
        return result.OrderBy(constraint => constraint.RelationName, StringComparer.Ordinal)
            .ThenBy(constraint => constraint.Name, StringComparer.Ordinal).ToArray();
    }

    static ConstraintRow Constraint(CatalogRow row) => new(
        Name(row, "RDB$CONSTRAINT_NAME"), Name(row, "RDB$RELATION_NAME"), Kind(Name(row, "RDB$CONSTRAINT_TYPE")),
        Optional(row, "RDB$DEFERRABLE") == "YES", Optional(row, "RDB$INITIALLY_DEFERRED") == "YES", Text(Optional(row, "RDB$INDEX_NAME")),
        Text(Optional(row, "RDB$CONST_NAME_UQ")), Text(Optional(row, "RDB$MATCH_OPTION")), Text(Optional(row, "RDB$UPDATE_RULE")),
        Text(Optional(row, "RDB$DELETE_RULE")), row.Short("RELATION_SYSTEM_FLAG"));

    // What RDB$CONSTRAINT_TYPE says, its CHAR(11) padding off.
    static ConstraintKind Kind(string type) => type switch
    {
        "PRIMARY KEY" => ConstraintKind.PrimaryKey,
        "FOREIGN KEY" => ConstraintKind.ForeignKey,
        "UNIQUE" => ConstraintKind.Unique,
        "CHECK" => ConstraintKind.Check,
        "NOT NULL" => ConstraintKind.NotNull,
        _ => throw new InvalidOperationException($"RDB$CONSTRAINT_TYPE {Layout.Quote(type)} is no constraint type this tool knows"),
    };

    // The segments of each index by name, in position order.
    static IReadOnlyDictionary<string, IReadOnlyList<string>> Segments(IEnumerable<CatalogRow> rows) =>
        rows.GroupBy(row => Name(row, "RDB$INDEX_NAME"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<string>)group.OrderBy(row => Int(row, "RDB$FIELD_POSITION")).Select(row => Name(row, "RDB$FIELD_NAME")).ToArray(),
                StringComparer.Ordinal);

    // ---- indices ----

    /// <summary>
    /// The user indices that are not a constraint's: the index behind a primary key, unique key or
    /// foreign key — <c>enforcer</c> in the query — is created by its constraint and left out here.
    /// </summary>
    public static IReadOnlyList<IndexRecord> Indices(IEnumerable<CatalogRow> indices, IEnumerable<CatalogRow> segmentRows)
    {
        var segments = Segments(segmentRows);
        return indices.Where(row => row.Int("ENFORCER") == 0)
            .Select(row => Index(row, segments.GetValueOrDefault(Name(row, "RDB$INDEX_NAME")) ?? []))
            .Where(index => IsUser(index.SystemFlag)).OrderBy(index => index.Name, StringComparer.Ordinal).ToArray();
    }

    static IndexRecord Index(CatalogRow row, IReadOnlyList<string> segments) => new(
        Name(row, "RDB$INDEX_NAME"), Name(row, "RDB$RELATION_NAME"), row.Short("RDB$UNIQUE_FLAG") == 1, row.Short("RDB$INDEX_TYPE") == 1,
        row.Short("RDB$INDEX_INACTIVE") is not 1, segments, Source(row, "RDB$EXPRESSION_SOURCE"), SourceWhereSelected(row, "RDB$CONDITION_SOURCE"),
        Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));

    // ---- procedures ----

    /// <summary>The procedures that are not in a package, each with its input parameters and its <c>RETURNS</c> list.</summary>
    public static IReadOnlyList<ProcedureRecord> Procedures(IEnumerable<CatalogRow> procedures, IEnumerable<CatalogRow> parameters)
    {
        // RDB$PARAMETER_TYPE: 0 an input parameter, 1 one of the RETURNS list.
        var inputs = Parameters(parameters.Where(row => row.Short("RDB$PARAMETER_TYPE") is not 1));
        var outputs = Parameters(parameters.Where(row => row.Short("RDB$PARAMETER_TYPE") == 1));
        return procedures.Where(row => !IsPackaged(row)).Select(row => Procedure(row, inputs, outputs))
            .Where(procedure => IsUser(procedure.SystemFlag)).OrderBy(procedure => procedure.Name, StringComparer.Ordinal).ToArray();
    }

    static IReadOnlyDictionary<string, IReadOnlyList<ProcedureParameterRecord>> Parameters(IEnumerable<CatalogRow> rows) =>
        rows.Select(Parameter).GroupBy(parameter => parameter.ProcedureName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<ProcedureParameterRecord>)group.OrderBy(parameter => parameter.Position).ToArray(), StringComparer.Ordinal);

    static ProcedureRecord Procedure(CatalogRow row, IReadOnlyDictionary<string, IReadOnlyList<ProcedureParameterRecord>> inputs,
        IReadOnlyDictionary<string, IReadOnlyList<ProcedureParameterRecord>> outputs)
    {
        var name = Name(row, "RDB$PROCEDURE_NAME");
        return new ProcedureRecord(name, Source(row, "RDB$PROCEDURE_SOURCE"), SqlSecurityOf(row), Text(Optional(row, "RDB$ENGINE_NAME")),
            Text(Optional(row, "RDB$ENTRYPOINT")), row.Short("RDB$PROCEDURE_TYPE"),
            inputs.GetValueOrDefault(name) ?? [], outputs.GetValueOrDefault(name) ?? [],
            Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));
    }

    static ProcedureParameterRecord Parameter(CatalogRow row)
    {
        var domain = Name(row, "RDB$FIELD_SOURCE");
        return new ProcedureParameterRecord(Name(row, "RDB$PROCEDURE_NAME"), Name(row, "RDB$PARAMETER_NAME"), Int(row, "RDB$PARAMETER_NUMBER"),
            Type(row, "DOMAIN_COLLATION_ID"), domain, IsUserDomain(domain, row.Short("DOMAIN_SYSTEM_FLAG")), row.Short("RDB$PARAMETER_MECHANISM"),
            Text(Optional(row, "TYPE_OF_RELATION")), Text(Optional(row, "TYPE_OF_COLUMN")),
            CatalogText.Default(Source(row, "RDB$DEFAULT_SOURCE")), Flag(row, "RDB$NULL_FLAG"), row.Short("RDB$COLLATION_ID"),
            Source(row, "RDB$DESCRIPTION"));
    }

    // ---- functions ----

    /// <summary>
    /// The functions that are not in a package, in two lists: the legacy UDFs — declared with
    /// <c>DECLARE EXTERNAL FUNCTION</c>, the only functions with a module name — and the rest, PSQL and
    /// external-engine alike. Each with its arguments by position, the returned value's among them.
    /// </summary>
    public static (IReadOnlyList<ExternalFunctionRecord> External, IReadOnlyList<FunctionRecord> Functions) Functions(
        IEnumerable<CatalogRow> functions, IEnumerable<CatalogRow> argumentRows)
    {
        var argumentsOf = argumentRows.Select(Argument).GroupBy(argument => argument.FunctionName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<FunctionArgumentRecord>)group.OrderBy(argument => argument.Position).ToArray(), StringComparer.Ordinal);
        var external = new List<ExternalFunctionRecord>();
        var psql = new List<FunctionRecord>();
        foreach (var row in functions.Where(row => !IsPackaged(row) && IsUser(row.Short(SystemFlag))))
        {
            var name = Name(row, "RDB$FUNCTION_NAME");
            var arguments = argumentsOf.GetValueOrDefault(name) ?? [];
            var returnArgument = row.Short("RDB$RETURN_ARGUMENT");
            var owner = Optional(row, "RDB$OWNER_NAME");
            var description = Source(row, "RDB$DESCRIPTION");
            var flag = row.Short(SystemFlag);
            if (Source(row, "RDB$MODULE_NAME") is { Length: > 0 } module)
            {
                external.Add(new ExternalFunctionRecord(name, module, Name(row, "RDB$ENTRYPOINT"), returnArgument, arguments, owner, description, flag));
            }
            else
            {
                psql.Add(new FunctionRecord(name, Source(row, "RDB$FUNCTION_SOURCE"), Text(Optional(row, "RDB$ENGINE_NAME")),
                    Text(Optional(row, "RDB$ENTRYPOINT")), row.Short("RDB$DETERMINISTIC_FLAG") == 1, SqlSecurityOf(row), returnArgument,
                    arguments, owner, description, flag));
            }
        }
        return (external.OrderBy(function => function.Name, StringComparer.Ordinal).ToArray(),
            psql.OrderBy(function => function.Name, StringComparer.Ordinal).ToArray());
    }

    // The type of a function argument: its domain's (<see cref="Type"/>), or — a legacy UDF's, which has
    // no domain (RDB$FIELD_SOURCE NULL, live) — the argument's own type columns, the ones
    // RDB$FUNCTION_ARGUMENTS keeps for that case alone. A CSTRING's is type 40.
    static DataTypeInfo ArgumentType(CatalogRow row) =>
        Optional(row, "RDB$FIELD_SOURCE") is not null ? Type(row, "DOMAIN_COLLATION_ID")
        : new DataTypeInfo(
            row.Short("ARGUMENT_FIELD_TYPE") ?? throw Null("ARGUMENT_FIELD_TYPE"),
            row.Short("ARGUMENT_FIELD_SUB_TYPE") ?? 0,
            row.Short("ARGUMENT_FIELD_LENGTH") ?? 0,
            row.Short("ARGUMENT_FIELD_SCALE") ?? 0,
            row.Short("ARGUMENT_FIELD_PRECISION"),
            row.Short("ARGUMENT_CHARACTER_LENGTH"),
            row.Short("ARGUMENT_CHARACTER_SET_ID"),
            null, null, null, null);

    static FunctionArgumentRecord Argument(CatalogRow row)
    {
        var domain = Optional(row, "RDB$FIELD_SOURCE");
        return new FunctionArgumentRecord(Name(row, "RDB$FUNCTION_NAME"), Int(row, "RDB$ARGUMENT_POSITION"), Text(Optional(row, "RDB$ARGUMENT_NAME")),
            row.Short("RDB$MECHANISM"), ArgumentType(row), domain, domain is { } named && IsUserDomain(named, row.Short("DOMAIN_SYSTEM_FLAG")),
            row.Short("RDB$ARGUMENT_MECHANISM"), Text(Optional(row, "TYPE_OF_RELATION")), Text(Optional(row, "TYPE_OF_COLUMN")),
            CatalogText.Default(Source(row, "RDB$DEFAULT_SOURCE")), Flag(row, "RDB$NULL_FLAG"), row.Short("RDB$COLLATION_ID"),
            Source(row, "RDB$DESCRIPTION"));
    }

    // ---- packages, triggers ----

    /// <summary>The user packages.</summary>
    public static IReadOnlyList<PackageRecord> Packages(IEnumerable<CatalogRow> rows) =>
        rows.Select(Package).Where(package => IsUser(package.SystemFlag)).OrderBy(package => package.Name, StringComparer.Ordinal).ToArray();

    static PackageRecord Package(CatalogRow row) => new(
        Name(row, "RDB$PACKAGE_NAME"), Source(row, "RDB$PACKAGE_HEADER_SOURCE"), Source(row, "RDB$PACKAGE_BODY_SOURCE"), SqlSecurityOf(row),
        row.Short("RDB$VALID_BODY_FLAG") is { } valid ? valid != 0 : null, Optional(row, "RDB$OWNER_NAME"), Source(row, "RDB$DESCRIPTION"),
        row.Short(SystemFlag));

    /// <summary>The user triggers, each with its <c>RDB$TRIGGER_TYPE</c> both as stored and decoded.</summary>
    public static IReadOnlyList<TriggerRecord> Triggers(IEnumerable<CatalogRow> rows) =>
        rows.Select(Trigger).Where(trigger => IsUser(trigger.SystemFlag)).OrderBy(trigger => trigger.Name, StringComparer.Ordinal).ToArray();

    static TriggerRecord Trigger(CatalogRow row)
    {
        var type = Long(row, "RDB$TRIGGER_TYPE");
        return new TriggerRecord(Name(row, "RDB$TRIGGER_NAME"), Text(Optional(row, "RDB$RELATION_NAME")), type, TriggerTypes.Decode(type),
            Int(row, "RDB$TRIGGER_SEQUENCE"), row.Short("RDB$TRIGGER_INACTIVE") != 1, Source(row, "RDB$TRIGGER_SOURCE"),
            Text(Optional(row, "RDB$ENGINE_NAME")), Text(Optional(row, "RDB$ENTRYPOINT")), SqlSecurityOf(row),
            Source(row, "RDB$DESCRIPTION"), row.Short(SystemFlag));
    }
}
