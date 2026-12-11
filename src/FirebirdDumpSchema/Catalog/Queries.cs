namespace FirebirdDumpSchema;

/// <summary>
/// The catalog queries: one constant per collection, the SQL as data. Nothing is built at run time, so
/// a query is the same on every run, and <c>QueriesTests</c> hold every name in them against the
/// engine's own data dictionary, per engine version.
/// <list type="bullet">
/// <item>Catalog columns are selected under their catalog names; where two tables of a join share a
/// column, one of them is aliased — and never another <c>RDB$</c> name.</item>
/// <item>A user object is one whose <c>RDB$SYSTEM_FLAG</c> is 0 — or NULL, in a database that started
/// life on InterBase. The queries leave the engine's objects out by that rule, and the mappers apply it
/// again to the rows they are given: one rule, pinned by a test, and no system row fetched.</item>
/// <item>Six collections have a column Firebird 4 added, <c>RDB$SQL_SECURITY</c>; the indices have one
/// Firebird 5 added, <c>RDB$CONDITION_SOURCE</c>. Each has a second form without it, for the older
/// engine; <see cref="CatalogReader"/> picks the form by the columns the server's catalog has.</item>
/// <item>The rows come in the order the mappers need: by name, and by position within an object.</item>
/// </list>
/// </summary>
public static class Queries
{
    // ---- what the server is ----

    /// <summary>
    /// Every column of every system table the server has (<c>RDB$RELATION_FIELDS</c> of the <c>RDB$</c>
    /// relations): the catalog describes itself, which is how the reader tells a Firebird 3 server —
    /// without <c>RDB$SQL_SECURITY</c> — from a Firebird 4 one, and a Firebird 4 from a Firebird 5 one.
    /// </summary>
    public const string CatalogColumns = """
        select rdb$relation_name, rdb$field_name
        from rdb$relation_fields
        where rdb$relation_name starting with 'RDB$'
        """;

    /// <summary>
    /// The database's SQL dialect (<c>MON$DATABASE.MON$SQL_DIALECT</c>, 1 or 3). It is the one fact of
    /// the database that no <c>RDB$</c> table carries; a user without access to the monitoring tables
    /// fails this query, and the reader assumes 3 then, with a warning.
    /// </summary>
    public const string Dialect = """
        select mon$sql_dialect
        from mon$database
        """;

    /// <summary>The database's comment and default character set, and — the catalog keeps it on the <c>RDB$DATABASE</c> relation — its owner.</summary>
    public const string Database = """
        select d.rdb$description, d.rdb$character_set_name, r.rdb$owner_name
        from rdb$database d
        left join rdb$relations r on r.rdb$relation_name = 'RDB$DATABASE'
        """;

    // ---- the simple collections: one row an object ----

    /// <summary>Every role, the engine's included: who holds <c>RDB$ADMIN</c> is written to the database file.</summary>
    public const string Roles = """
        select rdb$role_name, rdb$owner_name, rdb$description, rdb$system_flag
        from rdb$roles
        order by rdb$role_name
        """;

    /// <summary>
    /// Every collation (<c>RDB$COLLATIONS</c>), the engine's included: a column's, domain's or
    /// parameter's <c>RDB$COLLATION_ID</c> names a collation of either kind — <c>UNICODE_CI</c> and its
    /// like are the engine's — and resolves to a name through this list.
    /// </summary>
    public const string Collations = """
        select rdb$collation_name, rdb$collation_id, rdb$character_set_id, rdb$base_collation_name, rdb$collation_attributes, rdb$specific_attributes, rdb$owner_name, rdb$description, rdb$system_flag
        from rdb$collations
        order by rdb$collation_name
        """;

    /// <summary>Every character set, the engine's included: their ids resolve the types, and a changed default collation is written to the database file.</summary>
    public const string CharacterSets = """
        select rdb$character_set_name, rdb$character_set_id, rdb$default_collate_name, rdb$bytes_per_character, rdb$owner_name, rdb$description, rdb$system_flag
        from rdb$character_sets
        order by rdb$character_set_name
        """;

    /// <summary>
    /// The user functions that are not in a package — PSQL, external-engine and legacy UDF alike, told
    /// apart by <c>RDB$MODULE_NAME</c>, which only a legacy UDF has. Firebird 4 and later. A top-level
    /// routine's <c>RDB$PACKAGE_NAME</c> is NULL; a blank one — the column is a CHAR — reads the same.
    /// </summary>
    public const string Functions = """
        select f.rdb$function_name, f.rdb$package_name, f.rdb$module_name, f.rdb$entrypoint, f.rdb$return_argument, f.rdb$engine_name, f.rdb$function_source, f.rdb$deterministic_flag, f.rdb$sql_security, f.rdb$owner_name, f.rdb$description, f.rdb$system_flag
        from rdb$functions f
        where coalesce(f.rdb$package_name, '') = '' and coalesce(f.rdb$system_flag, 0) = 0
        order by f.rdb$function_name
        """;

    /// <summary><see cref="Functions"/> for a Firebird 3 server, whose <c>RDB$FUNCTIONS</c> has no <c>RDB$SQL_SECURITY</c>.</summary>
    public const string FunctionsFirebird3 = """
        select f.rdb$function_name, f.rdb$package_name, f.rdb$module_name, f.rdb$entrypoint, f.rdb$return_argument, f.rdb$engine_name, f.rdb$function_source, f.rdb$deterministic_flag, f.rdb$owner_name, f.rdb$description, f.rdb$system_flag
        from rdb$functions f
        where coalesce(f.rdb$package_name, '') = '' and coalesce(f.rdb$system_flag, 0) = 0
        order by f.rdb$function_name
        """;

    /// <summary>
    /// The arguments of those functions (<c>RDB$FUNCTION_ARGUMENTS</c>), with the type of the domain each
    /// is based on (<c>RDB$FIELDS</c>). A legacy UDF's argument has no domain: the row's own type columns
    /// say its type then — they are selected as well, under <c>argument_*</c> names, and are empty for
    /// every argument that has a domain. A legacy UDF's returned value is the argument at position 0.
    /// </summary>
    public const string FunctionArguments = """
        select a.rdb$function_name, a.rdb$argument_position, a.rdb$argument_name, a.rdb$mechanism, a.rdb$argument_mechanism, a.rdb$field_source, a.rdb$field_name as type_of_column, a.rdb$relation_name as type_of_relation, a.rdb$default_source, a.rdb$null_flag, a.rdb$collation_id, a.rdb$description,
               d.rdb$field_type, d.rdb$field_sub_type, d.rdb$field_length, d.rdb$field_scale, d.rdb$field_precision, d.rdb$character_length, d.rdb$character_set_id, d.rdb$collation_id as domain_collation_id, d.rdb$segment_length, d.rdb$dimensions, d.rdb$system_flag as domain_system_flag,
               a.rdb$field_type as argument_field_type, a.rdb$field_sub_type as argument_field_sub_type, a.rdb$field_length as argument_field_length, a.rdb$field_scale as argument_field_scale, a.rdb$field_precision as argument_field_precision, a.rdb$character_length as argument_character_length, a.rdb$character_set_id as argument_character_set_id
        from rdb$function_arguments a
        join rdb$functions f on f.rdb$function_name = a.rdb$function_name
        left join rdb$fields d on d.rdb$field_name = a.rdb$field_source
        where coalesce(a.rdb$package_name, '') = '' and coalesce(f.rdb$package_name, '') = '' and coalesce(f.rdb$system_flag, 0) = 0
        order by a.rdb$function_name, a.rdb$argument_position
        """;

    /// <summary>The user sequences. An identity column's internal sequence (<c>RDB$SYSTEM_FLAG</c> 6) is left out: it is created with its column.</summary>
    public const string Generators = """
        select g.rdb$generator_name, g.rdb$initial_value, g.rdb$generator_increment, g.rdb$owner_name, g.rdb$description, g.rdb$system_flag
        from rdb$generators g
        where coalesce(g.rdb$system_flag, 0) = 0
        order by g.rdb$generator_name
        """;

    /// <summary>The user exceptions.</summary>
    public const string Exceptions = """
        select e.rdb$exception_name, e.rdb$exception_number, e.rdb$message, e.rdb$owner_name, e.rdb$description, e.rdb$system_flag
        from rdb$exceptions e
        where coalesce(e.rdb$system_flag, 0) = 0
        order by e.rdb$exception_name
        """;

    /// <summary>
    /// The user domains (<c>RDB$FIELDS</c>). The records the engine makes for a column that is not based
    /// on a domain are not domains: theirs are <c>RDB$</c>-prefixed, and the column brings its own type.
    /// </summary>
    public const string Domains = """
        select f.rdb$field_name, f.rdb$field_type, f.rdb$field_sub_type, f.rdb$field_length, f.rdb$field_scale, f.rdb$field_precision, f.rdb$character_length, f.rdb$character_set_id, f.rdb$collation_id, f.rdb$segment_length, f.rdb$dimensions, f.rdb$null_flag, f.rdb$validation_source, f.rdb$default_source, f.rdb$computed_source, f.rdb$owner_name, f.rdb$description, f.rdb$system_flag
        from rdb$fields f
        where coalesce(f.rdb$system_flag, 0) = 0 and f.rdb$field_name not starting with 'RDB$'
        order by f.rdb$field_name
        """;

    /// <summary>
    /// The bounds of every array field (<c>RDB$FIELD_DIMENSIONS</c>): one row per dimension of a field
    /// of <c>RDB$FIELDS</c> that is an array — a user's domain, or the record the engine makes for a
    /// column declared with an array type and no domain. <c>RDB$DIMENSION</c> counts from 0. The table
    /// carries no system flag and needs none: the mapper looks a field up by name, and only the user
    /// collections' fields are asked for.
    /// </summary>
    public const string FieldDimensions = """
        select rdb$field_name, rdb$dimension, rdb$lower_bound, rdb$upper_bound
        from rdb$field_dimensions
        order by rdb$field_name, rdb$dimension
        """;

    // ---- tables, their columns and constraints, indices ----

    /// <summary>
    /// The user tables (<c>RDB$RELATIONS</c> without an <c>RDB$VIEW_BLR</c>): stored, external and
    /// global temporary ones. Firebird 4 and later.
    /// </summary>
    public const string Tables = """
        select r.rdb$relation_name, r.rdb$relation_type, r.rdb$sql_security, r.rdb$external_file, r.rdb$owner_name, r.rdb$description, r.rdb$system_flag
        from rdb$relations r
        where r.rdb$view_blr is null and coalesce(r.rdb$system_flag, 0) = 0
        order by r.rdb$relation_name
        """;

    /// <summary><see cref="Tables"/> for a Firebird 3 server, whose <c>RDB$RELATIONS</c> has no <c>RDB$SQL_SECURITY</c>.</summary>
    public const string TablesFirebird3 = """
        select r.rdb$relation_name, r.rdb$relation_type, r.rdb$external_file, r.rdb$owner_name, r.rdb$description, r.rdb$system_flag
        from rdb$relations r
        where r.rdb$view_blr is null and coalesce(r.rdb$system_flag, 0) = 0
        order by r.rdb$relation_name
        """;

    /// <summary>
    /// The columns of the user tables (<c>RDB$RELATION_FIELDS</c>), with the type of the domain each is
    /// based on and, for an identity column, the start and increment of its sequence.
    /// </summary>
    public const string TableColumns = """
        select c.rdb$relation_name, c.rdb$field_name, c.rdb$field_position, c.rdb$field_source, c.rdb$null_flag, c.rdb$default_source, c.rdb$collation_id, c.rdb$identity_type, c.rdb$generator_name, c.rdb$description, c.rdb$system_flag,
               d.rdb$field_type, d.rdb$field_sub_type, d.rdb$field_length, d.rdb$field_scale, d.rdb$field_precision, d.rdb$character_length, d.rdb$character_set_id, d.rdb$collation_id as domain_collation_id, d.rdb$segment_length, d.rdb$dimensions, d.rdb$computed_source, d.rdb$system_flag as domain_system_flag,
               g.rdb$initial_value as identity_initial_value, g.rdb$generator_increment as identity_increment
        from rdb$relation_fields c
        join rdb$relations r on r.rdb$relation_name = c.rdb$relation_name
        left join rdb$fields d on d.rdb$field_name = c.rdb$field_source
        left join rdb$generators g on g.rdb$generator_name = c.rdb$generator_name
        where r.rdb$view_blr is null and coalesce(r.rdb$system_flag, 0) = 0
        order by c.rdb$relation_name, c.rdb$field_position
        """;

    /// <summary>
    /// The dependencies of the user tables' computed columns (<c>RDB$DEPENDENCIES</c>): the engine keeps
    /// one row per object a computed expression reads, keyed by the column's field source —
    /// <c>RDB$DEPENDENT_NAME</c> is the <c>RDB$FIELD_SOURCE</c> of the computed column,
    /// <c>RDB$DEPENDENT_TYPE</c> 3 says "a column of a relation", and <c>RDB$DEPENDED_ON_NAME</c> with
    /// <c>RDB$DEPENDED_ON_TYPE</c> name what it reads. The join is the engine's own
    /// (<c>dfw.epp</c>, <c>MET_get_dependencies</c> — the same on 3.0, 4.0 and 5.0), and the columns are
    /// ODS 8.0's: the same query on every engine. The order the apply script applies in needs this: a
    /// computed expression that reads a table created later is refused at apply time.
    /// </summary>
    public const string TableDependencies = """
        select c.rdb$relation_name, c.rdb$field_name, d.rdb$depended_on_name, d.rdb$depended_on_type
        from rdb$dependencies d
        join rdb$relation_fields c on c.rdb$field_source = d.rdb$dependent_name
        join rdb$relations r on r.rdb$relation_name = c.rdb$relation_name
        where d.rdb$dependent_type = 3 and r.rdb$view_blr is null and coalesce(r.rdb$system_flag, 0) = 0
        order by c.rdb$relation_name, c.rdb$field_name, d.rdb$depended_on_name
        """;

    /// <summary>
    /// The user tables' columns that do not accept NULL — <c>RDB$NULL_FLAG</c> set, the same test the
    /// column mapper makes. A NOT NULL constraint is the column's flag, and the constraints collection is
    /// completed from here; the engine's own NOT NULL rows of <c>RDB$RELATION_CONSTRAINTS</c> are not read.
    /// </summary>
    public const string NotNullColumns = """
        select c.rdb$relation_name, c.rdb$field_name, c.rdb$field_position
        from rdb$relation_fields c
        join rdb$relations r on r.rdb$relation_name = c.rdb$relation_name
        where r.rdb$view_blr is null and coalesce(r.rdb$system_flag, 0) = 0 and coalesce(c.rdb$null_flag, 0) <> 0
        order by c.rdb$relation_name, c.rdb$field_position
        """;

    /// <summary>The user views (<c>RDB$RELATIONS</c> with an <c>RDB$VIEW_BLR</c>). Firebird 4 and later.</summary>
    public const string Views = """
        select r.rdb$relation_name, r.rdb$view_source, r.rdb$sql_security, r.rdb$owner_name, r.rdb$description, r.rdb$system_flag
        from rdb$relations r
        where r.rdb$view_blr is not null and coalesce(r.rdb$system_flag, 0) = 0
        order by r.rdb$relation_name
        """;

    /// <summary><see cref="Views"/> for a Firebird 3 server.</summary>
    public const string ViewsFirebird3 = """
        select r.rdb$relation_name, r.rdb$view_source, r.rdb$owner_name, r.rdb$description, r.rdb$system_flag
        from rdb$relations r
        where r.rdb$view_blr is not null and coalesce(r.rdb$system_flag, 0) = 0
        order by r.rdb$relation_name
        """;

    /// <summary>The columns of the user views: what <c>COMMENT ON COLUMN</c> can name.</summary>
    public const string ViewColumns = """
        select c.rdb$relation_name, c.rdb$field_name, c.rdb$field_position, c.rdb$description
        from rdb$relation_fields c
        join rdb$relations r on r.rdb$relation_name = c.rdb$relation_name
        where r.rdb$view_blr is not null and coalesce(r.rdb$system_flag, 0) = 0
        order by c.rdb$relation_name, c.rdb$field_position
        """;

    /// <summary>
    /// The user indices (<c>RDB$INDICES</c>). One behind a constraint — <c>enforcer</c>, the index an
    /// <c>RDB$RELATION_CONSTRAINTS</c> row names — is created by its constraint and is left out by the
    /// mapper. Firebird 5 and later, with <c>RDB$CONDITION_SOURCE</c>, the <c>WHERE</c> of a partial index.
    /// </summary>
    public const string Indices = """
        select i.rdb$index_name, i.rdb$relation_name, i.rdb$unique_flag, i.rdb$index_type, i.rdb$index_inactive, i.rdb$expression_source, i.rdb$condition_source,
               i.rdb$description, i.rdb$system_flag,
               case when exists (select 1 from rdb$relation_constraints k where k.rdb$index_name = i.rdb$index_name) then 1 else 0 end as enforcer
        from rdb$indices i
        where coalesce(i.rdb$system_flag, 0) = 0
        order by i.rdb$index_name
        """;

    /// <summary><see cref="Indices"/> for a Firebird 3 or 4 server, whose <c>RDB$INDICES</c> has no <c>RDB$CONDITION_SOURCE</c>.</summary>
    public const string IndicesFirebird4 = """
        select i.rdb$index_name, i.rdb$relation_name, i.rdb$unique_flag, i.rdb$index_type, i.rdb$index_inactive, i.rdb$expression_source,
               i.rdb$description, i.rdb$system_flag,
               case when exists (select 1 from rdb$relation_constraints k where k.rdb$index_name = i.rdb$index_name) then 1 else 0 end as enforcer
        from rdb$indices i
        where coalesce(i.rdb$system_flag, 0) = 0
        order by i.rdb$index_name
        """;

    /// <summary>The segments of the user indices (<c>RDB$INDEX_SEGMENTS</c>), by position.</summary>
    public const string IndexSegments = """
        select s.rdb$index_name, s.rdb$field_name, s.rdb$field_position
        from rdb$index_segments s
        join rdb$indices i on i.rdb$index_name = s.rdb$index_name
        where coalesce(i.rdb$system_flag, 0) = 0
        order by s.rdb$index_name, s.rdb$field_position
        """;

    /// <summary>
    /// The constraints of every table (<c>RDB$RELATION_CONSTRAINTS</c>), the engine's tables' included —
    /// a foreign key of a user table may reference one — with the foreign key rules (<c>RDB$REF_CONSTRAINTS</c>)
    /// and the flag of the table each is on. The engine's NOT NULL rows are left out: they are the
    /// columns' <c>RDB$NULL_FLAG</c> (<see cref="NotNullColumns"/>).
    /// </summary>
    public const string Constraints = """
        select k.rdb$constraint_name, k.rdb$constraint_type, k.rdb$relation_name, k.rdb$deferrable, k.rdb$initially_deferred, k.rdb$index_name,
               r.rdb$const_name_uq, r.rdb$match_option, r.rdb$update_rule, r.rdb$delete_rule,
               t.rdb$system_flag as relation_system_flag
        from rdb$relation_constraints k
        left join rdb$ref_constraints r on r.rdb$constraint_name = k.rdb$constraint_name
        left join rdb$relations t on t.rdb$relation_name = k.rdb$relation_name
        where k.rdb$constraint_type <> 'NOT NULL'
        order by k.rdb$relation_name, k.rdb$constraint_name
        """;

    /// <summary>The segments of every constraint's index (<c>RDB$INDEX_SEGMENTS</c>), by position.</summary>
    public const string ConstraintSegments = """
        select s.rdb$index_name, s.rdb$field_name, s.rdb$field_position
        from rdb$index_segments s
        where exists (select 1 from rdb$relation_constraints k where k.rdb$index_name = s.rdb$index_name)
        order by s.rdb$index_name, s.rdb$field_position
        """;

    /// <summary>
    /// The text of every CHECK constraint (<c>RDB$CHECK_CONSTRAINTS</c> → the constraint's trigger in
    /// <c>RDB$TRIGGERS</c>): <c>CHECK (…)</c>, as the parser stored it. The engine makes two triggers
    /// for a CHECK, one for insert and one for update, with the same text — two rows a constraint.
    /// </summary>
    public const string CheckSources = """
        select k.rdb$constraint_name, t.rdb$trigger_source
        from rdb$check_constraints k
        join rdb$triggers t on t.rdb$trigger_name = k.rdb$trigger_name
        join rdb$relation_constraints c on c.rdb$constraint_name = k.rdb$constraint_name and c.rdb$constraint_type = 'CHECK'
        order by k.rdb$constraint_name, k.rdb$trigger_name
        """;

    // ---- routines, packages, triggers ----

    /// <summary>The procedures that are not in a package; <c>RDB$PACKAGE_NAME</c> is selected as well, so that the mapper can leave a packaged one out by its own rule. Firebird 4 and later.</summary>
    public const string Procedures = """
        select p.rdb$procedure_name, p.rdb$package_name, p.rdb$procedure_type, p.rdb$procedure_source, p.rdb$engine_name, p.rdb$entrypoint, p.rdb$sql_security, p.rdb$owner_name, p.rdb$description, p.rdb$system_flag
        from rdb$procedures p
        where coalesce(p.rdb$package_name, '') = '' and coalesce(p.rdb$system_flag, 0) = 0
        order by p.rdb$procedure_name
        """;

    /// <summary><see cref="Procedures"/> for a Firebird 3 server, whose <c>RDB$PROCEDURES</c> has no <c>RDB$SQL_SECURITY</c>.</summary>
    public const string ProceduresFirebird3 = """
        select p.rdb$procedure_name, p.rdb$package_name, p.rdb$procedure_type, p.rdb$procedure_source, p.rdb$engine_name, p.rdb$entrypoint, p.rdb$owner_name, p.rdb$description, p.rdb$system_flag
        from rdb$procedures p
        where coalesce(p.rdb$package_name, '') = '' and coalesce(p.rdb$system_flag, 0) = 0
        order by p.rdb$procedure_name
        """;

    /// <summary>The parameters of those procedures (<c>RDB$PROCEDURE_PARAMETERS</c>), with the type of the domain each is based on.</summary>
    public const string ProcedureParameters = """
        select a.rdb$procedure_name, a.rdb$parameter_name, a.rdb$parameter_number, a.rdb$parameter_type, a.rdb$parameter_mechanism, a.rdb$field_source, a.rdb$field_name as type_of_column, a.rdb$relation_name as type_of_relation, a.rdb$default_source, a.rdb$null_flag, a.rdb$collation_id, a.rdb$description,
               d.rdb$field_type, d.rdb$field_sub_type, d.rdb$field_length, d.rdb$field_scale, d.rdb$field_precision, d.rdb$character_length, d.rdb$character_set_id, d.rdb$collation_id as domain_collation_id, d.rdb$segment_length, d.rdb$dimensions, d.rdb$system_flag as domain_system_flag
        from rdb$procedure_parameters a
        join rdb$procedures p on p.rdb$procedure_name = a.rdb$procedure_name
        left join rdb$fields d on d.rdb$field_name = a.rdb$field_source
        where coalesce(a.rdb$package_name, '') = '' and coalesce(p.rdb$package_name, '') = '' and coalesce(p.rdb$system_flag, 0) = 0
        order by a.rdb$procedure_name, a.rdb$parameter_type, a.rdb$parameter_number
        """;

    /// <summary>
    /// The user packages (<c>RDB$PACKAGES</c>): header and body, and the <c>SQL SECURITY</c> the header
    /// declared. Firebird 4 and later: the body takes no clause of its own, the header's is stored.
    /// </summary>
    public const string Packages = """
        select p.rdb$package_name, p.rdb$package_header_source, p.rdb$package_body_source, p.rdb$sql_security, p.rdb$valid_body_flag, p.rdb$owner_name, p.rdb$description, p.rdb$system_flag
        from rdb$packages p
        where coalesce(p.rdb$system_flag, 0) = 0
        order by p.rdb$package_name
        """;

    /// <summary><see cref="Packages"/> for a Firebird 3 server, whose <c>RDB$PACKAGES</c> has no <c>RDB$SQL_SECURITY</c>.</summary>
    public const string PackagesFirebird3 = """
        select p.rdb$package_name, p.rdb$package_header_source, p.rdb$package_body_source, p.rdb$valid_body_flag, p.rdb$owner_name, p.rdb$description, p.rdb$system_flag
        from rdb$packages p
        where coalesce(p.rdb$system_flag, 0) = 0
        order by p.rdb$package_name
        """;

    /// <summary>The user triggers (<c>RDB$TRIGGERS</c>). Firebird 4 and later.</summary>
    public const string Triggers = """
        select t.rdb$trigger_name, t.rdb$relation_name, t.rdb$trigger_type, t.rdb$trigger_sequence, t.rdb$trigger_inactive, t.rdb$trigger_source, t.rdb$engine_name, t.rdb$entrypoint, t.rdb$sql_security, t.rdb$description, t.rdb$system_flag
        from rdb$triggers t
        where coalesce(t.rdb$system_flag, 0) = 0
        order by t.rdb$trigger_name
        """;

    /// <summary><see cref="Triggers"/> for a Firebird 3 server, whose <c>RDB$TRIGGERS</c> has no <c>RDB$SQL_SECURITY</c>.</summary>
    public const string TriggersFirebird3 = """
        select t.rdb$trigger_name, t.rdb$relation_name, t.rdb$trigger_type, t.rdb$trigger_sequence, t.rdb$trigger_inactive, t.rdb$trigger_source, t.rdb$engine_name, t.rdb$entrypoint, t.rdb$description, t.rdb$system_flag
        from rdb$triggers t
        where coalesce(t.rdb$system_flag, 0) = 0
        order by t.rdb$trigger_name
        """;

    // ---- privileges ----

    /// <summary>
    /// Every row of <c>RDB$USER_PRIVILEGES</c>, raw codes and all — the engine's objects' privileges
    /// included: who holds <c>RDB$ADMIN</c> is written to the database file, and the rest of the system
    /// rows are counted as unconsumed.
    /// </summary>
    public const string Privileges = """
        select rdb$user, rdb$grantor, rdb$privilege, rdb$grant_option, rdb$relation_name, rdb$field_name, rdb$user_type, rdb$object_type
        from rdb$user_privileges
        order by rdb$user, rdb$user_type, rdb$relation_name, rdb$object_type, rdb$field_name, rdb$privilege, rdb$grantor
        """;
}
