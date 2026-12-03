using System.Globalization;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The DDL of the simple categories — role, sequence, exception, collation, character set and the legacy
/// UDF — written from a record and a <see cref="DdlContext"/> into artifacts. The strings here are the
/// canonical output of the product (ADR-0002): each test pins a whole artifact list — path, statement,
/// phase — and the file order of an object: definition, comment, grants. Every statement is written
/// without its terminator and is not PSQL; the renderer adds the rest.
/// </summary>
public class SimpleCategoriesTests : IDisposable
{
    // A generator reaches the Log only through the grants layer's warnings; a warning lands in this
    // writer, never on the console, and the scope puts the Log back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public SimpleCategoriesTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- inputs --

    static readonly Func<string, bool> IsKeyword = Keywords.IsKeyword;

    // The character sets the types name: UTF8 (4 bytes a character) is the database's default here,
    // WIN1251 is one a declaration can name instead.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 51, "WIN1251", 1, "SYSDBA", null, 1);

    // The engine's UTF8 collations the collation statements below name as a base: UNICODE is the binary
    // one (PAD SPACE only, as the engine stores it), a user's NO PAD one is the base of a derived collation.
    static readonly CollationRecord Unicode = new("UNICODE", 1, 4, "UNICODE", 1, null, "SYSDBA", null, 1);

    static DdlContext Context(IReadOnlyList<PrivilegeRow>? privileges = null, IReadOnlyList<CollationRecord>? collations = null,
        string? defaultCharsetName = "UTF8", Func<string, bool>? isKeyword = null) =>
        new(privileges ?? [], isKeyword ?? IsKeyword, "SYSDBA", [Utf8, Win1251], collations ?? [Unicode], defaultCharsetName);

    static PrivilegeRow Member(string grantee, int userType = 8, string role = "MY_ROLE", bool admin = false, bool def = false) =>
        new(grantee, 'M', role, 13, userType, def ? "D" : null, admin, "SYSDBA");

    static PrivilegeRow Usage(string grantee, string subject, int subjectType) => new(grantee, 'G', subject, subjectType, 8, null, false, "SYSDBA");

    // USAGE on a sequence (subject type 14) and on an exception (7).
    static PrivilegeRow SequenceUsage(string grantee, string subject) => Usage(grantee, subject, 14);

    static PrivilegeRow ExceptionUsage(string grantee, string subject) => Usage(grantee, subject, 7);

    static PrivilegeRow Execute(string grantee) => new(grantee, 'X', "MY_UDF", 15, 8, null, false, "SYSDBA");

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    static RoleRecord Role(string name = "MY_ROLE", string? owner = "SYSDBA", string? description = null) =>
        new(name, owner, description, 0);

    static GeneratorRecord Sequence(string name = "MY_GEN", long? start = 1, int? increment = 1, string? description = null) =>
        new(name, start, increment, "SYSDBA", description, 0);

    static ExceptionRecord Exception(string name = "MY_EXC", string message = "something went wrong", string? description = null) =>
        new(name, 1, message, "SYSDBA", description, 0);

    static CollationRecord Collation(string name = "MY_COLL", string? baseCollation = null, int attributes = 1,
        string? specific = null, string? description = null) =>
        new(name, 126, 4, baseCollation, attributes, specific, "SYSDBA", description, 0);

    static CharacterSetRecord CharacterSet(string? defaultCollation = "UTF8", string? description = null) =>
        new("UTF8", 4, defaultCollation, 4, "SYSDBA", description, 1);

    // A legacy UDF's argument, typed directly (no domain): the mechanism as RDB$MECHANISM stores it.
    static FunctionArgumentRecord Arg(int position, int? mechanism, DataTypeInfo type) =>
        new("MY_UDF", position, null, mechanism, type, null, false, null, null, null, null, false, null, null);

    // The seven type columns RDB$FUNCTION_ARGUMENTS keeps for an argument without a domain.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, null, null, null, null);

    static readonly DataTypeInfo Integer = Type(8, length: 4);

    // CSTRING(255) in UTF8 as the engine stores it: 255 characters, 1020 bytes.
    static DataTypeInfo Cstring(int characters = 255, int? charset = 4, bool withCharacters = true) =>
        Type(40, length: characters * 4, characters: withCharacters ? characters : null, charset: charset);

    static DataTypeInfo Blob(int subType = 0) => Type(261, subType, length: 8);

    static ExternalFunctionRecord Udf(params FunctionArgumentRecord[] arguments) =>
        new("MY_UDF", "module", "entry", 0, arguments, "SYSDBA", null, 0);

    static ExternalFunctionRecord Returning(int? mechanism, DataTypeInfo? type = null, string? description = null) =>
        Udf(Arg(1, 1, Cstring()), Arg(0, mechanism, type ?? Integer)) with { Description = description };

    static string Declared(string returns, string arguments = "CSTRING(255)", string name = "MY_UDF") =>
        $"DECLARE EXTERNAL FUNCTION {name}{(arguments.Length > 0 ? " " + arguments : "")} {returns} ENTRY_POINT 'entry' MODULE_NAME 'module'";

    const string UdfPath = "03_EXTERNAL_FUNCTIONS/MY_UDF.sql";

    // ---- the context ----

    [Fact]
    public void The_grant_index_is_built_once_from_the_privileges()
    {
        var ctx = Context([Member("U1")]);
        var grants = ctx.Grants();
        Assert.Same(grants, ctx.Grants());
        Assert.Equal(["U1"], grants.ForObject("role", "MY_ROLE").Select(p => p.UserName));
        Assert.Empty(ctx.Grants().ForObject("role", "OTHER"));
        Assert.Equal("SYSDBA", ctx.DatabaseOwner);
        Assert.Same(IsKeyword, ctx.IsKeyword);
    }

    [Fact]
    public void A_context_is_built_from_a_snapshot()
    {
        var empty = DdlContext.For(CatalogSnapshot.Empty, IsKeyword);
        Assert.Null(empty.DatabaseOwner);
        Assert.Null(empty.DefaultCharsetName);
        Assert.Null(empty.CharacterSet(4));
        Assert.Null(empty.Collation("UNICODE", 4));
        Assert.Empty(empty.Grants().Database);

        var snapshot = CatalogSnapshot.Empty with
        {
            DatabaseInfo = new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
            Privileges = [Member("U1")],
            CharacterSets = [Utf8, Win1251],
            Collations = [Unicode],
        };
        var ctx = DdlContext.For(snapshot, IsKeyword);
        Assert.Equal("SYSDBA", ctx.DatabaseOwner);
        Assert.Equal("UTF8", ctx.DefaultCharsetName);
        Assert.Equal("UTF8", ctx.CharacterSet(4)?.Name);
        Assert.Equal(4, ctx.CharacterSet(4)?.BytesPerCharacter);
        Assert.Same(Unicode, ctx.Collation("UNICODE", 4));
        Assert.Null(ctx.Collation("UNICODE", 51));
        Assert.Equal(["U1"], ctx.Grants().ForObject("role", "MY_ROLE").Select(p => p.UserName));
    }

    [Fact]
    public void The_numbers_do_not_depend_on_the_culture()
    {
        // Under this culture a negative number is written with a typographical minus; the statement
        // carries the ASCII one. The first assertion makes sure the culture still differs.
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.NotEqual("-2", (-2).ToString(CultureInfo.CurrentCulture));
            Assert.Equal([In("04_GENERATORS/G.sql", "CREATE SEQUENCE G START WITH -5 INCREMENT BY -2", Phase.Generator)],
                SimpleCategories.Generator(Sequence("G", -5, -2), Context()));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    // ---- role ----

    [Fact]
    public void A_role_is_created_commented_and_its_memberships_granted_in_that_order()
    {
        var privileges = new[]
        {
            Member("U2", admin: true), Member("U1"), Member("U3", def: true),
            Member("R2", userType: 13),
            Member("SYSDBA", admin: true),            // the owner's implicit membership: not written
            Member("SYSDBA", admin: true, def: true), // …but DEFAULT is configuration
            Member("OTHER", role: "OTHER_ROLE"),      // another role's file
        };
        Assert.Equal(
        [
            In("01_ROLES/MY_ROLE.sql", "CREATE ROLE MY_ROLE", Phase.Role),
            In("01_ROLES/MY_ROLE.sql", "COMMENT ON ROLE MY_ROLE IS 'the first role'", Phase.Comment),
            In("01_ROLES/MY_ROLE.sql", "GRANT DEFAULT MY_ROLE TO USER SYSDBA WITH ADMIN OPTION", Phase.Grant),
            In("01_ROLES/MY_ROLE.sql", "GRANT MY_ROLE TO USER U1", Phase.Grant),
            In("01_ROLES/MY_ROLE.sql", "GRANT MY_ROLE TO USER U2 WITH ADMIN OPTION", Phase.Grant),
            In("01_ROLES/MY_ROLE.sql", "GRANT DEFAULT MY_ROLE TO USER U3", Phase.Grant),
            In("01_ROLES/MY_ROLE.sql", "GRANT MY_ROLE TO ROLE R2", Phase.Grant),
        ], SimpleCategories.Role(Role(description: "the first role"), Context(privileges)));
    }

    [Fact]
    public void A_role_without_a_comment_or_memberships_is_one_artifact()
    {
        Assert.Equal([In("01_ROLES/R.sql", "CREATE ROLE R", Phase.Role)], SimpleCategories.Role(Role("R"), Context()));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_role_without_an_owner_writes_every_membership_and_no_granted_by()
    {
        // No owner known: nothing is implicit, and the grantor is never compared with an owner.
        var ctx = Context([new PrivilegeRow("U1", 'M', "R", 13, 8, null, false, "ADMIN")]);
        Assert.Equal(
        [
            In("01_ROLES/R.sql", "CREATE ROLE R", Phase.Role),
            In("01_ROLES/R.sql", "GRANT R TO USER U1", Phase.Grant),
        ], SimpleCategories.Role(Role("R", owner: null), ctx));
    }

    [Theory]
    [InlineData("MiXeD Case", "01_ROLES/MiXeD Case.sql", "\"MiXeD Case\"")]
    [InlineData("USER", "01_ROLES/USER.sql", "\"USER\"")]
    [InlineData("a\"b", "01_ROLES/a_b.sql", "\"a\"\"b\"")]
    public void A_role_name_is_quoted_where_firebird_needs_it_and_names_its_file(string name, string path, string quoted)
    {
        var ctx = Context([new PrivilegeRow("U1", 'M', name, 13, 8, null, false, "SYSDBA")]);
        Assert.Equal(
        [
            In(path, $"CREATE ROLE {quoted}", Phase.Role),
            In(path, $"GRANT {quoted} TO USER U1", Phase.Grant),
        ], SimpleCategories.Role(Role(name), ctx));
    }

    [Fact]
    public void A_comment_doubles_its_quotes_and_keeps_its_line_breaks_and_double_hyphens()
    {
        // The only escaping of a literal is the doubled quote; a line break and a "--" stay as they are.
        Assert.Equal(
        [
            In("01_ROLES/R.sql", "CREATE ROLE R", Phase.Role),
            In("01_ROLES/R.sql", "COMMENT ON ROLE R IS 'it''s\na \"role\" -- really'", Phase.Comment),
        ], SimpleCategories.Role(Role("R", description: "it's\na \"role\" -- really"), Context()));
    }

    // ---- sequence ----

    [Theory]
    [InlineData(5L, 3, "CREATE SEQUENCE MY_GEN START WITH 5 INCREMENT BY 3")]
    [InlineData(1L, 1, "CREATE SEQUENCE MY_GEN")]
    [InlineData(null, null, "CREATE SEQUENCE MY_GEN")]
    [InlineData(100L, 1, "CREATE SEQUENCE MY_GEN START WITH 100")]
    [InlineData(1L, 7, "CREATE SEQUENCE MY_GEN INCREMENT BY 7")]
    [InlineData(10L, -2, "CREATE SEQUENCE MY_GEN START WITH 10 INCREMENT BY -2")]
    [InlineData(0L, 1, "CREATE SEQUENCE MY_GEN START WITH 0")]
    [InlineData(long.MaxValue, int.MaxValue, "CREATE SEQUENCE MY_GEN START WITH 9223372036854775807 INCREMENT BY 2147483647")]
    public void A_sequence_carries_its_start_and_increment_only_when_they_are_not_the_defaults(long? start, int? increment, string sql)
    {
        Assert.Equal([In("04_GENERATORS/MY_GEN.sql", sql, Phase.Generator)], SimpleCategories.Generator(Sequence(start: start, increment: increment), Context()));
    }

    [Fact]
    public void A_sequence_is_commented_and_its_usage_granted()
    {
        var privileges = new[] { SequenceUsage("U1", "MY_GEN"), SequenceUsage("U2", "OTHER_GEN"), ExceptionUsage("U1", "MY_GEN") };
        Assert.Equal(
        [
            In("04_GENERATORS/MY_GEN.sql", "CREATE SEQUENCE MY_GEN START WITH 10 INCREMENT BY 5", Phase.Generator),
            In("04_GENERATORS/MY_GEN.sql", "COMMENT ON SEQUENCE MY_GEN IS 'starts at 10, steps 5'", Phase.Comment),
            In("04_GENERATORS/MY_GEN.sql", "GRANT USAGE ON SEQUENCE MY_GEN TO USER U1", Phase.Grant),
        ], SimpleCategories.Generator(Sequence(start: 10, increment: 5, description: "starts at 10, steps 5"), Context(privileges)));
    }

    // ---- exception ----

    [Fact]
    public void An_exception_message_is_a_literal_its_quotes_doubled_and_its_line_breaks_kept()
    {
        var privileges = new[] { ExceptionUsage("U1", "MY_EXC"), SequenceUsage("U1", "MY_EXC") };
        Assert.Equal(
        [
            In("05_EXCEPTIONS/MY_EXC.sql", "CREATE OR ALTER EXCEPTION MY_EXC 'it''s bad'", Phase.Exception),
            In("05_EXCEPTIONS/MY_EXC.sql", "COMMENT ON EXCEPTION MY_EXC IS 'the first exception'", Phase.Comment),
            In("05_EXCEPTIONS/MY_EXC.sql", "GRANT USAGE ON EXCEPTION MY_EXC TO USER U1", Phase.Grant),
        ], SimpleCategories.Exception(Exception(message: "it's bad", description: "the first exception"), Context(privileges)));

        Assert.Equal(
            [In("05_EXCEPTIONS/E.sql", "CREATE OR ALTER EXCEPTION E 'line one\nline two: a @1 slot'", Phase.Exception)],
            SimpleCategories.Exception(Exception("E", "line one\nline two: a @1 slot"), Context()));
    }

    [Fact]
    public void An_empty_exception_message_is_an_empty_literal()
    {
        Assert.Equal([In("05_EXCEPTIONS/E.sql", "CREATE OR ALTER EXCEPTION E ''", Phase.Exception)],
            SimpleCategories.Exception(Exception("E", ""), Context()));
    }

    // ---- collation ----

    [Fact]
    public void A_collation_names_its_character_set_resolved_by_id()
    {
        Assert.Equal(
        [
            In("02_COLLATIONS/MY_COLL.sql", "CREATE COLLATION MY_COLL FOR UTF8", Phase.Collation),
            In("02_COLLATIONS/MY_COLL.sql", "COMMENT ON COLLATION MY_COLL IS 'a user collation on UTF8'", Phase.Comment),
        ], SimpleCategories.Collation(Collation(description: "a user collation on UTF8"), Context()));
    }

    [Theory]
    [InlineData("UNICODE", 7, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM UNICODE CASE INSENSITIVE ACCENT INSENSITIVE")]
    [InlineData("UNICODE", 0, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM UNICODE NO PAD")]
    [InlineData("UNICODE", 3, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM UNICODE CASE INSENSITIVE")]
    [InlineData("UNICODE", 1, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM UNICODE")]
    [InlineData("en-x-icu", 1, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM EXTERNAL ('en-x-icu')")]
    [InlineData("en-x-icu", 7, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM EXTERNAL ('en-x-icu') CASE INSENSITIVE ACCENT INSENSITIVE")]
    [InlineData("en-x-icu", 6, null, "CREATE COLLATION MY_COLL FOR UTF8 FROM EXTERNAL ('en-x-icu') NO PAD CASE INSENSITIVE ACCENT INSENSITIVE")]
    [InlineData("MY_COLL", 1, null, "CREATE COLLATION MY_COLL FOR UTF8")]
    [InlineData("UNICODE", 7, "colStrength=secondary", "CREATE COLLATION MY_COLL FOR UTF8 FROM UNICODE CASE INSENSITIVE ACCENT INSENSITIVE 'colStrength=secondary'")]
    [InlineData(null, 0, "it's", "CREATE COLLATION MY_COLL FOR UTF8 NO PAD 'it''s'")]
    public void A_collation_names_its_base_and_the_attributes_that_differ_from_it(string? baseCollation, int attributes, string? specific, string sql)
    {
        Assert.Equal([In("02_COLLATIONS/MY_COLL.sql", sql, Phase.Collation)],
            SimpleCategories.Collation(Collation(baseCollation: baseCollation, attributes: attributes, specific: specific), Context()));
    }

    [Fact]
    public void A_derived_collation_writes_the_attribute_it_restores_on_a_base_that_has_it_the_other_way()
    {
        // The base here is NO PAD; the derived collation pads again — PAD SPACE has to be said, or the
        // statement would inherit the base's NO PAD. The same for case and accent.
        var noPad = new CollationRecord("NO_PAD_BASE", 125, 4, "UNICODE", 0, null, "SYSDBA", null, 0);
        var ciAi = new CollationRecord("CI_AI_BASE", 124, 4, "UNICODE", 7, null, "SYSDBA", null, 0);
        Assert.Equal([In("02_COLLATIONS/D.sql", "CREATE COLLATION D FOR UTF8 FROM NO_PAD_BASE PAD SPACE", Phase.Collation)],
            SimpleCategories.Collation(Collation("D", "NO_PAD_BASE", 1), Context(collations: [Unicode, noPad])));
        Assert.Equal([In("02_COLLATIONS/D.sql", "CREATE COLLATION D FOR UTF8 FROM CI_AI_BASE CASE SENSITIVE ACCENT SENSITIVE", Phase.Collation)],
            SimpleCategories.Collation(Collation("D", "CI_AI_BASE", 1), Context(collations: [Unicode, ciAi])));
        Assert.Equal([In("02_COLLATIONS/D.sql", "CREATE COLLATION D FOR UTF8 FROM CI_AI_BASE NO PAD CASE SENSITIVE", Phase.Collation)],
            SimpleCategories.Collation(Collation("D", "CI_AI_BASE", 4), Context(collations: [Unicode, ciAi])));
    }

    [Fact]
    public void A_collation_whose_character_set_is_not_in_the_context_fails()
    {
        var orphan = new CollationRecord("MY_COLL", 126, 99, null, 1, null, "SYSDBA", null, 0);
        var error = Assert.Throws<InvalidOperationException>(() => SimpleCategories.Collation(orphan, Context()));
        Assert.Contains("MY_COLL", error.Message);
        Assert.Contains("99", error.Message);
    }

    [Fact]
    public void A_base_that_is_a_collation_of_another_character_set_is_external_here()
    {
        // A collation is known by its character set too: WIN1251's PXW_CYRL is not one UTF8 can name.
        var cyrillic = new CollationRecord("PXW_CYRL", 3, 51, "PXW_SYWD", 1, null, "SYSDBA", null, 1);
        Assert.Equal([In("02_COLLATIONS/MY_COLL.sql", "CREATE COLLATION MY_COLL FOR UTF8 FROM EXTERNAL ('PXW_CYRL')", Phase.Collation)],
            SimpleCategories.Collation(Collation(baseCollation: "PXW_CYRL"), Context(collations: [Unicode, cyrillic])));
    }

    [Fact]
    public void A_context_without_collations_takes_every_base_for_an_external_one()
    {
        // The helper would put the engine's collations in; this context is built without any.
        var bare = new DdlContext([], IsKeyword, "SYSDBA", [Utf8, Win1251], null, "UTF8");
        Assert.Equal([In("02_COLLATIONS/MY_COLL.sql", "CREATE COLLATION MY_COLL FOR UTF8 FROM EXTERNAL ('UNICODE')", Phase.Collation)],
            SimpleCategories.Collation(Collation(baseCollation: "UNICODE"), bare));
    }

    // ---- character set ----

    [Fact]
    public void A_character_set_with_a_default_collation_other_than_its_own_is_altered_and_commented()
    {
        Assert.Equal(
        [
            In("DATABASE.sql", "ALTER CHARACTER SET UTF8 SET DEFAULT COLLATION MY_COLL", Phase.CharacterSet),
            In("DATABASE.sql", "COMMENT ON CHARACTER SET UTF8 IS 'sorted case-insensitively'", Phase.Comment),
        ], SimpleCategories.CharacterSet(CharacterSet("MY_COLL", "sorted case-insensitively"), Context()));
    }

    [Theory]
    [InlineData("UTF8")]
    [InlineData(null)]
    [InlineData("")]
    public void A_character_set_whose_default_collation_is_its_own_makes_no_artifact(string? defaultCollation)
    {
        Assert.Empty(SimpleCategories.CharacterSet(CharacterSet(defaultCollation), Context()));
    }

    [Fact]
    public void A_character_set_comment_does_not_depend_on_a_changed_default_collation()
    {
        // The comment is the character set's own; it is not part of the ALTER that may not be there.
        Assert.Equal([In("DATABASE.sql", "COMMENT ON CHARACTER SET UTF8 IS 'the default character set'", Phase.Comment)],
            SimpleCategories.CharacterSet(CharacterSet("UTF8", "the default character set"), Context()));
    }

    // ---- external function ----

    [Fact]
    public void An_external_function_is_declared_commented_and_its_execution_granted()
    {
        var udf = Udf(Arg(1, 1, Cstring()), Arg(0, 0, Integer)) with { Description = "adds two numbers" };
        Assert.Equal(
        [
            In(UdfPath, "DECLARE EXTERNAL FUNCTION MY_UDF CSTRING(255) RETURNS INTEGER BY VALUE ENTRY_POINT 'entry' MODULE_NAME 'module'", Phase.Udf),
            In(UdfPath, "COMMENT ON FUNCTION MY_UDF IS 'adds two numbers'", Phase.Comment),
            In(UdfPath, "GRANT EXECUTE ON FUNCTION MY_UDF TO USER U1", Phase.Grant),
        ], SimpleCategories.Udf(udf, Context([Execute("U1")])));
    }

    [Fact]
    public void Arguments_are_separated_by_commas_in_position_order_whatever_order_they_came_in()
    {
        // Types that differ, so the order shows.
        var udf = Udf(Arg(2, 1, Integer), Arg(0, 0, Integer), Arg(1, 1, Cstring(100)));
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "CSTRING(100), INTEGER"), Phase.Udf)],
            SimpleCategories.Udf(udf, Context()));
    }

    [Fact]
    public void A_function_without_arguments_has_no_argument_list_and_single_spaces()
    {
        var udf = Udf(Arg(0, 0, Integer)) with { Name = "F" };
        Assert.Equal([In("03_EXTERNAL_FUNCTIONS/F.sql", "DECLARE EXTERNAL FUNCTION F RETURNS INTEGER BY VALUE ENTRY_POINT 'entry' MODULE_NAME 'module'", Phase.Udf)],
            SimpleCategories.Udf(udf, Context()));
    }

    [Theory]
    [InlineData(null, "RETURNS INTEGER")]
    [InlineData(1, "RETURNS INTEGER")]
    [InlineData(0, "RETURNS INTEGER BY VALUE")]
    [InlineData(2, "RETURNS INTEGER BY DESCRIPTOR")]
    [InlineData(-1, "RETURNS INTEGER FREE_IT")]
    [InlineData(-2, "RETURNS INTEGER BY DESCRIPTOR FREE_IT")]
    public void The_return_is_passed_the_way_the_catalog_stored_it(int? mechanism, string returns)
    {
        // Nothing means by reference; BY VALUE only the return may be; a negative mechanism frees the value.
        Assert.Equal([In(UdfPath, Declared(returns), Phase.Udf)], SimpleCategories.Udf(Returning(mechanism), Context()));
    }

    [Fact]
    public void A_string_returned_and_freed_is_the_live_shape_of_ib_udf_lower()
    {
        var lower = new ExternalFunctionRecord("LC_UDF_LOWER", "ib_udf", "ib_udf_lower", 0,
            [Arg(1, 1, Cstring()), Arg(0, -1, Cstring())], "SYSDBA", "a legacy UDF, declared against ib_udf", 0);
        Assert.Equal(
        [
            In("03_EXTERNAL_FUNCTIONS/LC_UDF_LOWER.sql",
                "DECLARE EXTERNAL FUNCTION LC_UDF_LOWER CSTRING(255) RETURNS CSTRING(255) FREE_IT ENTRY_POINT 'ib_udf_lower' MODULE_NAME 'ib_udf'", Phase.Udf),
            In("03_EXTERNAL_FUNCTIONS/LC_UDF_LOWER.sql", "COMMENT ON FUNCTION LC_UDF_LOWER IS 'a legacy UDF, declared against ib_udf'", Phase.Comment),
        ], SimpleCategories.Udf(lower, Context()));
    }

    [Theory]
    [InlineData(null, "INTEGER")]
    [InlineData(1, "INTEGER")]
    [InlineData(0, "INTEGER BY VALUE")]
    [InlineData(2, "INTEGER BY DESCRIPTOR")]
    [InlineData(4, "INTEGER BY SCALAR_ARRAY")]
    [InlineData(5, "INTEGER NULL")]
    public void An_argument_is_passed_the_way_the_catalog_stored_it(int? mechanism, string argument)
    {
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", argument), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, mechanism, Integer), Arg(0, 0, Integer)), Context()));
    }

    [Fact]
    public void A_blob_argument_is_passed_by_the_engines_blob_structure_and_says_nothing()
    {
        // RDB$MECHANISM 3 is the engine's own marker for a BLOB passed as a blob struct; no clause spells it.
        // The row's sub-type is not the external function's to spell either: the type is the bare word.
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "BLOB, BLOB"), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 3, Blob()), Arg(2, 3, Blob(1)), Arg(0, 0, Integer)), Context()));
    }

    [Fact]
    public void A_blob_argument_is_the_bare_word_whatever_its_catalog_row_carries()
    {
        // The external function grammar takes BLOB alone (udf_data_type: … | BLOB): no sub-type, no segment
        // size and no character set — that clause is the character types' (character_type charset_clause)
        // and CSTRING's, never a BLOB's. A row that carries them is written without.
        var carried = new DataTypeInfo(261, 1, 8, 0, null, null, 51, null, 8192, null, null);
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "BLOB"), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 1, carried), Arg(0, 0, Integer)), Context()));
        // A returned BLOB alike.
        var returns = Udf(Arg(0, -1, carried));
        Assert.Equal([In(UdfPath, Declared("RETURNS BLOB FREE_IT", arguments: ""), Phase.Udf)],
            SimpleCategories.Udf(returns, Context()));
    }

    [Fact]
    public void A_function_returning_a_parameter_says_which()
    {
        var udf = new ExternalFunctionRecord("MY_UDF", "module", "entry", 2, [Arg(1, 1, Integer), Arg(2, 1, Cstring(100))], "SYSDBA", null, 0);
        Assert.Equal([In(UdfPath, Declared("RETURNS PARAMETER 2", "INTEGER, CSTRING(100)"), Phase.Udf)],
            SimpleCategories.Udf(udf, Context()));
    }

    [Theory]
    [InlineData(3, 0, "RETURNS BLOB")]
    [InlineData(-3, 0, "RETURNS BLOB FREE_IT")]
    [InlineData(3, 1, "RETURNS BLOB")]
    public void A_blob_return_is_the_row_after_the_last_parameter(int mechanism, int subType, string returns)
    {
        // RETURNS BLOB cannot be position 0: the engine stores the returned BLOB as the argument after the
        // last parameter and points RDB$RETURN_ARGUMENT at it. Its sub-type is not written, like an argument's.
        var udf = new ExternalFunctionRecord("MY_UDF", "module", "entry", 2, [Arg(1, 1, Integer), Arg(2, mechanism, Blob(subType))], "SYSDBA", null, 0);
        Assert.Equal([In(UdfPath, Declared(returns, "INTEGER"), Phase.Udf)], SimpleCategories.Udf(udf, Context()));
    }

    [Theory]
    [InlineData(7, 0, 2, 0, null, "SMALLINT")]
    [InlineData(8, 0, 4, 0, null, "INTEGER")]
    [InlineData(16, 0, 8, 0, null, "BIGINT")]
    [InlineData(26, 0, 16, 0, null, "INT128")]
    [InlineData(23, 0, 1, 0, null, "BOOLEAN")]
    [InlineData(10, 0, 4, 0, null, "FLOAT")]
    [InlineData(27, 0, 8, 0, null, "DOUBLE PRECISION")]
    [InlineData(12, 0, 4, 0, null, "DATE")]
    [InlineData(13, 0, 4, 0, null, "TIME")]
    [InlineData(35, 0, 8, 0, null, "TIMESTAMP")]
    [InlineData(28, 0, 8, 0, null, "TIME WITH TIME ZONE")]
    [InlineData(29, 0, 12, 0, null, "TIMESTAMP WITH TIME ZONE")]
    [InlineData(24, 0, 8, 0, null, "DECFLOAT(16)")]
    [InlineData(25, 0, 16, 0, null, "DECFLOAT(34)")]
    [InlineData(8, 1, 4, -2, 9, "NUMERIC(9,2)")]
    [InlineData(8, 2, 4, -4, 12, "DECIMAL(12,4)")]
    [InlineData(16, 1, 8, 0, 18, "NUMERIC(18,0)")]
    [InlineData(26, 2, 16, -6, 38, "DECIMAL(38,6)")]
    [InlineData(8, 0, 4, 0, 9, "INTEGER")]
    [InlineData(16, 0, 8, 0, 18, "BIGINT")]
    [InlineData(7, 1, 2, -1, null, "NUMERIC(4,1)")]
    [InlineData(8, 0, 4, -2, null, "NUMERIC(9,2)")]
    [InlineData(8, 2, 4, -2, 0, "DECIMAL(9,2)")] // precision 0 is a database that predates the column, not a precision
    [InlineData(27, 0, 8, -3, null, "NUMERIC(15,3)")]
    public void A_scalar_argument_is_spelled_from_its_type_columns(int fieldType, int subType, int length, int scale, int? precision, string argument)
    {
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", argument), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 1, Type(fieldType, subType, length, scale, precision)), Arg(0, 0, Integer)), Context()));
    }

    [Theory]
    [InlineData(14, "CHAR(10)")]
    [InlineData(37, "VARCHAR(20)")]
    [InlineData(40, "CSTRING(255)")]
    public void A_character_argument_is_spelled_with_its_length_in_characters(int fieldType, string argument)
    {
        var type = Type(fieldType, 0, 80, 0, null, fieldType == 40 ? 255 : fieldType == 14 ? 10 : 20, 51);
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", $"{argument} CHARACTER SET WIN1251"), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 1, type), Arg(0, 0, Integer)), Context()));
    }

    [Fact]
    public void A_character_argument_names_only_a_character_set_other_than_the_database_default()
    {
        var inDefault = Udf(Arg(1, 1, Cstring(255, 4)), Arg(0, 0, Integer));
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "CSTRING(255)"), Phase.Udf)], SimpleCategories.Udf(inDefault, Context()));

        var other = Udf(Arg(1, 1, Cstring(254, 51)), Arg(0, 0, Integer));
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "CSTRING(254) CHARACTER SET WIN1251"), Phase.Udf)], SimpleCategories.Udf(other, Context()));

        // Without the database's default nothing can be left out: the character set is always said.
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "CSTRING(255) CHARACTER SET UTF8"), Phase.Udf)],
            SimpleCategories.Udf(inDefault, Context(defaultCharsetName: null)));
    }

    [Fact]
    public void A_character_argument_without_its_length_in_characters_takes_its_bytes_over_the_character_width()
    {
        // 1020 bytes of UTF8 are 255 characters; in a one-byte character set the bytes are the characters.
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "CSTRING(255)"), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 1, Cstring(255, 4, withCharacters: false)), Arg(0, 0, Integer)), Context()));
        var win1251 = Type(37, 0, 20, 0, null, null, 51);
        Assert.Equal([In(UdfPath, Declared("RETURNS INTEGER BY VALUE", "VARCHAR(20) CHARACTER SET WIN1251"), Phase.Udf)],
            SimpleCategories.Udf(Udf(Arg(1, 1, win1251), Arg(0, 0, Integer)), Context()));
    }

    [Fact]
    public void An_argument_of_a_type_no_declaration_spells_fails_instead_of_being_guessed()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SimpleCategories.Udf(Udf(Arg(1, 1, Type(45, length: 8)), Arg(0, 0, Integer)), Context()));
        Assert.Contains("MY_UDF", error.Message);
        Assert.Contains("45", error.Message);
    }

    [Fact]
    public void An_argument_naming_a_character_set_that_is_not_in_the_context_fails()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SimpleCategories.Udf(Udf(Arg(1, 1, Cstring(255, 99)), Arg(0, 0, Integer)), Context()));
        Assert.Contains("MY_UDF", error.Message);
        Assert.Contains("99", error.Message);
    }

    [Fact]
    public void An_external_function_without_a_return_argument_fails()
    {
        // DECLARE EXTERNAL FUNCTION requires a RETURNS: a record without one is a broken catalog, never a
        // statement without the clause.
        Assert.Throws<InvalidOperationException>(() => SimpleCategories.Udf(Udf(Arg(1, 1, Integer)), Context()));
        Assert.Throws<InvalidOperationException>(() => SimpleCategories.Udf(Udf() with { ReturnArgument = 3 }, Context()));
    }

    [Fact]
    public void The_entry_point_and_module_are_literals()
    {
        var udf = Udf(Arg(0, 0, Integer)) with { Entrypoint = "it's", ModuleName = "mod\"ule" };
        Assert.Equal([In(UdfPath, "DECLARE EXTERNAL FUNCTION MY_UDF RETURNS INTEGER BY VALUE ENTRY_POINT 'it''s' MODULE_NAME 'mod\"ule'", Phase.Udf)],
            SimpleCategories.Udf(udf, Context()));
    }

    [Fact]
    public void An_external_function_name_is_quoted_and_the_grant_subject_with_it()
    {
        var udf = Udf(Arg(0, 0, Integer)) with { Name = "user" };
        var ctx = Context([new PrivilegeRow("U1", 'X', "user", 15, 8, null, false, "SYSDBA")]);
        Assert.Equal(
        [
            In("03_EXTERNAL_FUNCTIONS/user.sql", "DECLARE EXTERNAL FUNCTION \"user\" RETURNS INTEGER BY VALUE ENTRY_POINT 'entry' MODULE_NAME 'module'", Phase.Udf),
            In("03_EXTERNAL_FUNCTIONS/user.sql", "GRANT EXECUTE ON FUNCTION \"user\" TO USER U1", Phase.Grant),
        ], SimpleCategories.Udf(udf, ctx));
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_artifact_is_one_unterminated_non_psql_statement_in_the_numbered_layout()
    {
        var ctx = Context([Member("U1"), SequenceUsage("U1", "MY_GEN"), ExceptionUsage("U1", "MY_EXC"), Execute("U1")]);
        IEnumerable<Artifact> all =
        [
            .. SimpleCategories.Role(Role(description: "d"), ctx),
            .. SimpleCategories.Generator(Sequence(description: "d"), ctx),
            .. SimpleCategories.Exception(Exception(description: "d"), ctx),
            .. SimpleCategories.Collation(Collation(description: "d"), ctx),
            .. SimpleCategories.CharacterSet(CharacterSet("MY_COLL", "d"), ctx),
            .. SimpleCategories.Udf(Udf(Arg(1, 1, Integer), Arg(0, 0, Integer)) with { Description = "d" }, ctx),
        ];
        var artifacts = all.ToList();
        Assert.NotEmpty(artifacts);
        Assert.All(artifacts, a =>
        {
            Assert.False(a.Psql);
            Assert.DoesNotContain(";", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
            Assert.Equal(a.Sql.Trim(), a.Sql);
        });
        Assert.Equal(
        [
            "01_ROLES/MY_ROLE.sql", "01_ROLES/MY_ROLE.sql", "01_ROLES/MY_ROLE.sql",
            "04_GENERATORS/MY_GEN.sql", "04_GENERATORS/MY_GEN.sql", "04_GENERATORS/MY_GEN.sql",
            "05_EXCEPTIONS/MY_EXC.sql", "05_EXCEPTIONS/MY_EXC.sql", "05_EXCEPTIONS/MY_EXC.sql",
            "02_COLLATIONS/MY_COLL.sql", "02_COLLATIONS/MY_COLL.sql",
            "DATABASE.sql", "DATABASE.sql",
            "03_EXTERNAL_FUNCTIONS/MY_UDF.sql", "03_EXTERNAL_FUNCTIONS/MY_UDF.sql", "03_EXTERNAL_FUNCTIONS/MY_UDF.sql",
        ], artifacts.Select(a => a.Path));
        Assert.Equal(
        [
            Phase.Role, Phase.Comment, Phase.Grant,
            Phase.Generator, Phase.Comment, Phase.Grant,
            Phase.Exception, Phase.Comment, Phase.Grant,
            Phase.Collation, Phase.Comment,
            Phase.CharacterSet, Phase.Comment,
            Phase.Udf, Phase.Comment, Phase.Grant,
        ], artifacts.Select(a => a.Phase));
        Assert.Equal("", stderr.ToString());
    }
}
