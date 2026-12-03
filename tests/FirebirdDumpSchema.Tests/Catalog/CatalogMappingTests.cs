namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The rows of the simple collections — what their queries hand <see cref="CatalogMapping"/> — and the
/// records made of them: names without their CHAR padding, sources verbatim, defaults and computed
/// expressions with the <c>db.py</c> rules applied, a NULL <c>RDB$SYSTEM_FLAG</c> a user object's, and
/// privileges as Task 14's <see cref="PrivilegeRow"/>, trimmed. Every row is built under the column
/// names its query selects, so a mapper reading a column the query does not select fails here.
/// </summary>
public class CatalogMappingTests : IDisposable
{
    // A dropped stray parenthesis is reported; the warnings land here.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public CatalogMappingTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    static string Pad(string text) => CatalogRows.Char(text);

    // -- the database --

    [Fact]
    public void The_database_carries_its_dialect_comment_charset_and_owner()
    {
        var row = CatalogRows.Row(("RDB$DESCRIPTION", CatalogRows.Blob("the warehouse")), ("RDB$CHARACTER_SET_NAME", Pad("WIN1251")),
            ("RDB$OWNER_NAME", Pad("SYSDBA")));
        Assert.Equal(new DatabaseInfo(1, "the warehouse", "WIN1251", "SYSDBA"), CatalogMapping.Database(1, row));
        Assert.Equal(new DatabaseInfo(3, null, "UTF8", "JOE"), CatalogMapping.Database(3,
            CatalogRows.Row(("RDB$DESCRIPTION", null), ("RDB$CHARACTER_SET_NAME", Pad("UTF8")), ("RDB$OWNER_NAME", Pad("JOE")))));
    }

    // -- roles: the system ones kept, they are granted --

    [Fact]
    public void Roles_come_sorted_with_the_system_ones_flagged()
    {
        var roles = CatalogMapping.Roles(
        [
            Role("RDB$ADMIN", "SYSDBA", flag: 1),
            Role("APP", "JOE", "the application", 0),
            Role("LEGACY", null, flag: null),
        ]);
        Assert.Equal(["APP", "LEGACY", "RDB$ADMIN"], roles.Select(role => role.Name));
        Assert.Equal([false, false, true], roles.Select(role => role.IsSystem));
        Assert.Equal("JOE", roles[0].OwnerName);
        Assert.Equal("the application", roles[0].Description);
        Assert.Null(roles[1].OwnerName);
        Assert.Equal((int?)null, roles[1].SystemFlag);
    }

    // -- collations, character sets --

    [Fact]
    public void Every_collation_is_kept_the_engine_s_flagged_so_a_collation_id_can_be_resolved()
    {
        // A column's, domain's or parameter's COLLATE may name a collation of either kind, and the
        // engine's — UNICODE_CI and its like — are what most of them name: all of them are read.
        var collations = CatalogMapping.Collations(
        [
            Collation("UNICODE_CI", baseCollation: "UNICODE", attributes: 2, charset: 3, id: 2, flag: 1),
            Collation("DE_CI", baseCollation: "DE", attributes: 3, specific: "icu-version=73", charset: 3, flag: null),
        ]);
        Assert.Equal(["DE_CI", "UNICODE_CI"], collations.Select(collation => collation.Name));
        var de = collations[0];
        Assert.Equal<(string, int, int, string?, int, string?, string?)>(("DE_CI", 5, 3, "DE", 3, "icu-version=73", "OPS$MAKER"), (de.Name, de.CollationId, de.CharacterSetId, de.BaseCollationName, de.Attributes, de.SpecificAttributes, de.OwnerName));
        Assert.False(de.IsSystem);
        Assert.Equal((true, "UNICODE", 2, 3), (collations[1].IsSystem, collations[1].BaseCollationName, collations[1].CollationId, collations[1].CharacterSetId));
    }

    [Fact]
    public void Every_character_set_is_kept_with_its_default_collation()
    {
        var sets = CatalogMapping.CharacterSets(
        [
            Charset("WIN1251", 52, "PXW_CYRL", 1, "cyrillic"),
            Charset("UTF8", 3, "UTF8", 4, null),
        ]);
        Assert.Equal(["UTF8", "WIN1251"], sets.Select(set => set.Name));
        Assert.Equal([3, 52], sets.Select(set => set.Id));
        Assert.Equal(["UTF8", "PXW_CYRL"], sets.Select(set => set.DefaultCollationName));
        Assert.Equal([4, 1], sets.Select(set => set.BytesPerCharacter));
        Assert.Equal("cyrillic", sets[1].Description);
        Assert.All(sets, set => Assert.True(set.IsSystem));
    }

    // -- generators: an identity column's sequence is not a sequence of its own --

    [Fact]
    public void Generators_come_without_the_engine_s_and_without_the_identity_columns_ones()
    {
        var generators = CatalogMapping.Generators(
        [
            Generator("GEN_B", initial: 20, increment: 10, flag: 0),
            Generator("RDB$SYSTEM", flag: 1),
            Generator("SEQ_A", initial: 0, increment: 1, flag: null),
            Generator("RDB$IDENTITY_SEQ_12", initial: 1, increment: 1, flag: GeneratorRecord.IdentityFlag),
        ]);
        Assert.Equal(["GEN_B", "SEQ_A"], generators.Select(generator => generator.Name));
        Assert.Equal<(long?, int?)>((20, 10), (generators[0].InitialValue, generators[0].Increment));
        Assert.Equal<(long?, int?)>((0, 1), (generators[1].InitialValue, generators[1].Increment));
        Assert.All(generators, generator => Assert.False(generator.IsIdentity));
    }

    [Fact]
    public void An_identity_sequence_is_recognized_by_its_flag()
    {
        var identity = new GeneratorRecord("RDB$1", 1, 1, "SYSDBA", null, GeneratorRecord.IdentityFlag);
        Assert.True(identity.IsIdentity);
        Assert.True(identity.IsSystem);
    }

    // -- exceptions: the message is content --

    [Fact]
    public void Exceptions_come_with_their_number_and_their_message_verbatim()
    {
        var exceptions = CatalogMapping.Exceptions(
        [
            Exception("E2", 9, "  second  ", flag: 0),
            Exception("RDB$SYSTEM_EXCEPTION", 1, "sys", flag: 1),
            Exception("E1", 7, "first", flag: null),
        ]);
        Assert.Equal(["E1", "E2"], exceptions.Select(exception => exception.Name));
        Assert.Equal([7, 9], exceptions.Select(exception => exception.Number));
        Assert.Equal(["first", "  second  "], exceptions.Select(exception => exception.Message));
    }

    // -- domains: type, check, default, computed expression --

    [Fact]
    public void A_domain_carries_its_type_check_default_and_comment()
    {
        var domain = Assert.Single(CatalogMapping.Domains(
        [
            Domain("POSITIVE", 8, 1, 4, -2, 9, validation: "CHECK (VALUE > 0)", defaultSource: "DEFAULT 5", notNull: 1),
        ], []));
        Assert.Equal(new DataTypeInfo(FieldType: 8, FieldSubType: 1, FieldLength: 4, FieldScale: -2, FieldPrecision: 9, CharacterLength: null, CharacterSetId: null, CollationId: null, SegmentLength: null, Dimensions: 0, Bounds: null), domain.Type);
        Assert.Equal("CHECK (VALUE > 0)", domain.ValidationSource);
        Assert.Equal("5", domain.DefaultSource);
        Assert.True(domain.NotNull);
        Assert.False(domain.IsComputed);
        Assert.Equal("OPS$MAKER", domain.OwnerName);
    }

    [Fact]
    public void A_domain_s_computed_expression_loses_its_stray_parenthesis_and_the_operator_is_told()
    {
        var domain = Assert.Single(CatalogMapping.Domains(
        [
            Domain("COMPUTED_DOMAIN", 27, 0, 8, 0, 15, computed: "(iif(a > 0, 1, 0))\r\n)"),
        ], []));
        Assert.Equal("(iif(a > 0, 1, 0))", domain.ComputedSource);
        Assert.True(domain.IsComputed);
        Assert.Equal("[WARNING] computed expression of COMPUTED_DOMAIN carries 1 stray character(s) after its last balanced parenthesis; they were dropped\n",
            stderr.ToString());
    }

    [Fact]
    public void A_default_is_stripped_of_its_keyword_whatever_its_case_and_spacing()
    {
        var domain = Assert.Single(CatalogMapping.Domains([Domain("D", 37, 0, 20, 0, null, charLength: 20, defaultSource: "  =  'x' ")], []));
        Assert.Equal("'x'", domain.DefaultSource);
    }

    [Fact]
    public void The_engine_s_domains_are_left_out_by_their_flag_or_by_their_name()
    {
        // A column that is not based on a domain gets a record of its own in RDB$FIELDS, named RDB$...;
        // in some databases its flag is not set, so the name says what it is.
        Assert.Empty(CatalogMapping.Domains(
        [
            Domain("RDB$1", 7, 0, 2, 0, 4, flag: 0),
            Domain("RDB$SYSTEM_DOMAIN", 7, 0, 2, 0, 4, flag: 1),
            Domain("RDB$LEGACY_AUTO", 7, 0, 2, 0, 4, flag: null),
        ], []));
    }

    [Fact]
    public void An_array_domain_carries_the_bounds_of_its_dimensions_in_dimension_order()
    {
        // Live, Firebird 5.0.3: a domain declared INTEGER [1:3, 0:4] is two rows of RDB$FIELD_DIMENSIONS,
        // numbered from 0 — and the rows need not arrive in that order. A scalar domain has none.
        var domains = CatalogMapping.Domains(
        [
            Domain("LC_DOM_ARR", 8, 0, 4, 0, 0, dimensions: 2),
            Domain("LC_DOM_SCALAR", 8, 0, 4, 0, 0),
        ],
        [
            CatalogRows.Dimension("LC_DOM_ARR", 1, 0, 4),
            CatalogRows.Dimension("LC_DOM_ARR", 0, 1, 3),
        ]);
        Assert.Equal([(1, 3), (0, 4)], domains[0].Type.Bounds);
        Assert.Equal(2, domains[0].Type.Dimensions);
        Assert.Null(domains[1].Type.Bounds);
        Assert.Equal(0, domains[1].Type.Dimensions);
        // A field whose RDB$FIELDS row counts dimensions that RDB$FIELD_DIMENSIONS has no row for: the
        // count is carried as read, and no bounds are made up.
        var orphan = Assert.Single(CatalogMapping.Domains([Domain("ORPHAN", 8, 0, 4, 0, 0, dimensions: 2)], []));
        Assert.Equal((2, (IReadOnlyList<(int Lower, int Upper)>?)null), (orphan.Type.Dimensions, orphan.Type.Bounds));
    }

    // -- privileges: Task 14's rows, trimmed --

    [Fact]
    public void A_privilege_row_is_trimmed_before_it_is_a_PrivilegeRow()
    {
        var privileges = CatalogMapping.Privileges(
        [
            Privilege("U1", "SYSDBA", "S", 0, "T", null, 8, 0),
            Privilege("ROLE1", "", "M", 1, "APP", "D", 13, 13),
            Privilege("PUBLIC", "SYSDBA", "U", 0, "T", "B", 8, 0),
        ]);
        Assert.Equal(
        [
            new PrivilegeRow("U1", 'S', "T", 0, 8, null, false, "SYSDBA"),
            new PrivilegeRow("ROLE1", 'M', "APP", 13, 13, "D", true, ""),
            new PrivilegeRow("PUBLIC", 'U', "T", 0, 8, "B", false, "SYSDBA"),
        ], privileges);
    }

    [Fact]
    public void An_empty_field_name_reads_as_no_column()
    {
        var privilege = Assert.Single(CatalogMapping.Privileges([Privilege("U1", "SYSDBA", "X", 0, "P", "   ", 8, 5)]));
        Assert.Null(privilege.FieldName);
    }

    [Fact]
    public void A_privilege_is_kept_whatever_its_codes()
    {
        // The renderer skips what it cannot read; the catalog layer keeps the row.
        var privilege = Assert.Single(CatalogMapping.Privileges([Privilege("U", null, "Z", 2, "X", null, 99, 34)]));
        Assert.Equal(new PrivilegeRow("U", 'Z', "X", 34, 99, null, true, null), privilege);
    }

    [Fact]
    public void A_privilege_code_that_is_not_one_letter_is_refused()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => CatalogMapping.Privileges([Privilege("U", "G", "SX", 0, "T", null, 8, 0)]));
        Assert.Equal("RDB$PRIVILEGE \"SX\" on T is not a privilege code", ex.Message);
    }

    [Fact]
    public void A_null_or_zero_system_flag_is_a_user_s_and_a_set_one_the_engine_s()
    {
        // The queries leave the engine's objects out with coalesce(rdb$system_flag, 0) = 0 — the exact
        // predicate is pinned in QueriesTests — and the mappers apply the same rule to the rows they
        // are given: NULL is a user object's flag in a database born on InterBase, 0 is one everywhere.
        Assert.Equal(["G_NULL", "G_ZERO"], CatalogMapping.Generators(
            [Generator("G_ONE", flag: 1), Generator("G_ZERO", flag: 0), Generator("G_NULL", flag: null)]).Select(generator => generator.Name));
        Assert.Equal(["E_NULL", "E_ZERO"], CatalogMapping.Exceptions(
            [Exception("E_ONE", 1, "x", flag: 1), Exception("E_ZERO", 2, "x", flag: 0), Exception("E_NULL", 3, "x", flag: null)]).Select(exception => exception.Name));
        Assert.Equal(["D_NULL", "D_ZERO"], CatalogMapping.Domains(
            [Domain("D_ONE", 7, 0, 2, 0, 4, flag: 1), Domain("D_ZERO", 7, 0, 2, 0, 4, flag: 0), Domain("D_NULL", 7, 0, 2, 0, 4, flag: null)], []).Select(domain => domain.Name));
    }

    // -- the rows, under the names their queries select --

    static CatalogRow Role(string name, string? owner, string? description = null, short? flag = 0) =>
        CatalogRows.Row(("RDB$ROLE_NAME", Pad(name)), ("RDB$OWNER_NAME", owner is null ? null : Pad(owner)),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", flag));

    static CatalogRow Collation(string name, string? baseCollation = null, int attributes = 0, string? specific = null, int charset = 0, short? flag = 0, int id = 5) =>
        CatalogRows.Row(("RDB$COLLATION_NAME", Pad(name)), ("RDB$COLLATION_ID", (short)id), ("RDB$CHARACTER_SET_ID", (short)charset),
            ("RDB$BASE_COLLATION_NAME", baseCollation is null ? null : Pad(baseCollation)), ("RDB$COLLATION_ATTRIBUTES", (short)attributes),
            ("RDB$SPECIFIC_ATTRIBUTES", specific is null ? null : CatalogRows.Blob(specific)), ("RDB$OWNER_NAME", Pad("OPS$MAKER")),
            ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag));

    static CatalogRow Charset(string name, int id, string defaultCollation, int bytes, string? description) =>
        CatalogRows.Row(("RDB$CHARACTER_SET_NAME", Pad(name)), ("RDB$CHARACTER_SET_ID", (short)id), ("RDB$DEFAULT_COLLATE_NAME", Pad(defaultCollation)),
            ("RDB$BYTES_PER_CHARACTER", (short)bytes), ("RDB$OWNER_NAME", Pad("SYSDBA")),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", (short)1));

    static CatalogRow Generator(string name, long? initial = null, int? increment = null, short? flag = 0) =>
        CatalogRows.Row(("RDB$GENERATOR_NAME", Pad(name)), ("RDB$INITIAL_VALUE", initial), ("RDB$GENERATOR_INCREMENT", increment),
            ("RDB$OWNER_NAME", Pad("OPS$MAKER")), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag));

    static CatalogRow Exception(string name, int number, string message, short? flag = 0) =>
        CatalogRows.Row(("RDB$EXCEPTION_NAME", Pad(name)), ("RDB$EXCEPTION_NUMBER", number), ("RDB$MESSAGE", message),
            ("RDB$OWNER_NAME", Pad("OPS$MAKER")), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag));

    static CatalogRow Domain(string name, int type, int subType, int length, int scale, int? precision, string? validation = null,
        string? defaultSource = null, string? computed = null, short? notNull = null, int? charLength = null, short? flag = 0, int dimensions = 0) =>
        CatalogRows.Row(("RDB$FIELD_NAME", Pad(name)), ("RDB$FIELD_TYPE", (short)type), ("RDB$FIELD_SUB_TYPE", (short)subType),
            ("RDB$FIELD_LENGTH", (short)length), ("RDB$FIELD_SCALE", (short)scale), ("RDB$FIELD_PRECISION", precision is null ? null : (short)precision),
            ("RDB$CHARACTER_LENGTH", charLength is null ? null : (short)charLength), ("RDB$CHARACTER_SET_ID", null), ("RDB$COLLATION_ID", null),
            ("RDB$SEGMENT_LENGTH", null), ("RDB$DIMENSIONS", (short)dimensions), ("RDB$NULL_FLAG", notNull),
            ("RDB$VALIDATION_SOURCE", validation is null ? null : CatalogRows.Blob(validation)),
            ("RDB$DEFAULT_SOURCE", defaultSource is null ? null : CatalogRows.Blob(defaultSource)),
            ("RDB$COMPUTED_SOURCE", computed is null ? null : CatalogRows.Blob(computed)),
            ("RDB$OWNER_NAME", Pad("OPS$MAKER")), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag));

    static CatalogRow Privilege(string user, string? grantor, string privilege, short grantOption, string subject, string? field, short userType, short subjectType) =>
        CatalogRows.Row(("RDB$USER", Pad(user)), ("RDB$GRANTOR", grantor is null ? null : Pad(grantor)), ("RDB$PRIVILEGE", privilege.PadRight(6)),
            ("RDB$GRANT_OPTION", grantOption), ("RDB$RELATION_NAME", Pad(subject)), ("RDB$FIELD_NAME", field is null ? null : Pad(field)),
            ("RDB$USER_TYPE", userType), ("RDB$OBJECT_TYPE", subjectType));
}
