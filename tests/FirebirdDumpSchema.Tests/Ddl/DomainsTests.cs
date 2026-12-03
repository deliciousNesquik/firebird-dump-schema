using System.Globalization;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Domains.Domain"/> — a domain's DDL from a <see cref="DomainRecord"/> and a
/// <see cref="DdlContext"/>: <c>CREATE DOMAIN name AS type [DEFAULT …] [NOT NULL] [CHECK (…)] [COLLATE …]</c>,
/// the clause order of the 5.0.3 grammar, and its comment as an artifact of its own. These strings are the
/// canonical output of the product (ADR-0002); the seed database's domains are the data where it has them —
/// their records are Phase 2's live read of the snapshot — so the round-trip of Task 24 meets exactly these.
/// </summary>
public class DomainsTests
{
    // -- inputs --

    // UTF8 is the database's default here; WIN1251 is the set the seed's WIN1251 domain is of. The ids are
    // the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 52, "WIN1251", 1, "SYSDBA", null, 1);

    // The engine's collations the seed's domains name, by their number within their character set (live):
    // UNICODE_CI_AI is 4 of UTF8, PXW_CYRL is 1 of WIN1251.
    static readonly CollationRecord UnicodeCiAi = new("UNICODE_CI_AI", 4, 4, "UNICODE", 7, null, "SYSDBA", null, 1);
    static readonly CollationRecord PxwCyrl = new("PXW_CYRL", 1, 52, "PXW_CYRL", 1, null, "SYSDBA", null, 1);

    static DdlContext Context(IReadOnlyList<CollationRecord>? collations = null, Func<string, bool>? isKeyword = null) =>
        new([], isKeyword ?? Keywords.IsKeyword, "SYSDBA", [Utf8, Win1251], collations ?? [UnicodeCiAi, PxwCyrl], "UTF8");

    // A type as RDB$FIELDS stores it, by the columns a domain reads.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null, int? collation = null, int? segment = null, int? dimensions = null,
        IReadOnlyList<(int Lower, int Upper)>? bounds = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, collation, segment, dimensions, bounds);

    static DomainRecord Domain(string name = "D", DataTypeInfo? type = null, string? validation = null, string? @default = null,
        bool notNull = false, string? description = null) =>
        new(name, type ?? Type(8, 0, 4), validation, @default, null, notNull, "SYSDBA", description, 0);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    const string Path = "06_DOMAINS/D.sql";

    // ---- the shape ----

    [Fact]
    public void A_plain_domain_is_one_artifact_in_the_numbered_layout()
    {
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER", Phase.Domain)], Domains.Domain(Domain(), Context()));
    }

    [Fact]
    public void The_seed_domains_are_spelled_as_they_were_declared()
    {
        // Each record is the live one of tools/live-check/seed.sql, cell for cell.
        var ctx = Context();
        Assert.Equal(
        [
            In("06_DOMAINS/LC_DOM_ARR.sql", "CREATE DOMAIN LC_DOM_ARR AS INTEGER [1:3, 0:4]", Phase.Domain),
            In("06_DOMAINS/LC_DOM_ARR.sql", "COMMENT ON DOMAIN LC_DOM_ARR IS 'a two-dimensional array, INTEGER [1:3, 0:4]'", Phase.Comment),
        ], Domains.Domain(Domain("LC_DOM_ARR", Type(8, 0, 4, 0, 0, dimensions: 2, bounds: [(1, 3), (0, 4)]),
            description: "a two-dimensional array, INTEGER [1:3, 0:4]"), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_ARR1.sql", "CREATE DOMAIN LC_DOM_ARR1 AS VARCHAR(10) [1:10]", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_ARR1", Type(37, 0, 40, 0, characters: 10, charset: 4, collation: 0, dimensions: 1, bounds: [(1, 10)])), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_CHECK.sql", "CREATE DOMAIN LC_DOM_CHECK AS INTEGER CHECK (VALUE BETWEEN 1 AND 10)", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_CHECK", Type(8, 0, 4, 0, 0), validation: "CHECK (VALUE BETWEEN 1 AND 10)"), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_D1.sql", "CREATE DOMAIN LC_DOM_D1 AS INTEGER DEFAULT 1", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_D1", Type(8, 0, 4, 0, 0), @default: "1"), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_DEC.sql", "CREATE DOMAIN LC_DOM_DEC AS DECIMAL(12,2) DEFAULT 0", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_DEC", Type(16, 2, 8, -2, 12), @default: "0"), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_INT.sql", "CREATE DOMAIN LC_DOM_INT AS INTEGER DEFAULT 5 NOT NULL CHECK (VALUE > 0)", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_INT", Type(8, 0, 4, 0, 0), validation: "CHECK (VALUE > 0)", @default: "5", notNull: true), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_NOTNULL.sql", "CREATE DOMAIN LC_DOM_NOTNULL AS VARCHAR(10) NOT NULL", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_NOTNULL", Type(37, 0, 40, 0, characters: 10, charset: 4, collation: 0), notNull: true), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_STR.sql", "CREATE DOMAIN LC_DOM_STR AS VARCHAR(40) COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_STR", Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 4)), ctx));
        Assert.Equal([In("06_DOMAINS/LC_DOM_WIN.sql", "CREATE DOMAIN LC_DOM_WIN AS VARCHAR(10) CHARACTER SET WIN1251 COLLATE PXW_CYRL", Phase.Domain)],
            Domains.Domain(Domain("LC_DOM_WIN", Type(37, 0, 10, 0, characters: 10, charset: 52, collation: 1)), ctx));
    }

    [Fact]
    public void A_domain_carries_its_default_not_null_check_and_collation_in_the_grammars_order()
    {
        // CREATE DOMAIN name [AS] type [DEFAULT …] {NOT NULL | CHECK (…)}* [COLLATE coll]
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(20) DEFAULT 'new' NOT NULL CHECK (VALUE <> '') COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 80, 0, characters: 20, charset: 4, collation: 4), validation: "CHECK (VALUE <> '')",
                @default: "'new'", notNull: true), Context()));
        // The catalog keeps no order the constraints were declared in: the canonical one holds for every subset.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER DEFAULT 0 NOT NULL CHECK (VALUE >= 0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "CHECK (VALUE >= 0)", @default: "0", notNull: true), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(20) NOT NULL COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 80, 0, characters: 20, charset: 4, collation: 4), notNull: true), Context()));
    }

    [Theory]
    [InlineData("5", "CREATE DOMAIN D AS INTEGER DEFAULT 5")]
    [InlineData("'it''s'", "CREATE DOMAIN D AS INTEGER DEFAULT 'it''s'")]
    [InlineData("CURRENT_TIMESTAMP", "CREATE DOMAIN D AS INTEGER DEFAULT CURRENT_TIMESTAMP")]
    [InlineData("NULL", "CREATE DOMAIN D AS INTEGER DEFAULT NULL")]
    [InlineData("-2.5", "CREATE DOMAIN D AS INTEGER DEFAULT -2.5")]
    public void A_default_is_the_catalogs_stripped_source_verbatim(string @default, string sql)
    {
        // The record carries it without its DEFAULT keyword (CatalogText.Default); nothing is re-spelled.
        Assert.Equal([In(Path, sql, Phase.Domain)], Domains.Domain(Domain(@default: @default), Context()));
    }

    // ---- the check ----

    [Fact]
    public void The_check_is_the_catalogs_own_clause_keyword_and_all_verbatim()
    {
        // RDB$VALIDATION_SOURCE is stored from the CHECK keyword to the closing parenthesis (the engine
        // stores check->source): the clause is written as it is, with no keyword added.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER CHECK (VALUE > 0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "CHECK (VALUE > 0)"), Context()));
        // As the user wrote it, in its case, its line breaks and its quotes.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER check (VALUE IN ('a''',\n  'b'))", Phase.Domain)],
            Domains.Domain(Domain(validation: "check (VALUE IN ('a''',\n  'b'))"), Context()));
    }

    [Fact]
    public void A_check_and_a_default_that_carry_carriage_returns_are_written_with_line_feeds()
    {
        // Production keeps \r\n in RDB$VALIDATION_SOURCE and RDB$DEFAULT_SOURCE when the declaration was
        // written on Windows: every verbatim clause is folded like a stored body is (Source.Verbatim) —
        // the script's bytes carry \n only, or a dump would never equal its re-dump.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER CHECK (VALUE >\n  0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "CHECK (VALUE >\r\n  0)"), Context()));
        // A default of breaks alone leaves nothing: no DEFAULT clause at all.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER", Phase.Domain)],
            Domains.Domain(Domain(@default: " \r\n "), Context()));
        // A lone CR folds as well — mid-text, where no trim reaches it.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER DEFAULT A\nB", Phase.Domain)],
            Domains.Domain(Domain(@default: "A\rB"), Context()));
    }

    [Fact]
    public void A_check_source_with_blanks_around_it_is_trimmed_and_an_empty_one_is_no_check()
    {
        // An artifact has no stray blank at either end; what is inside the clause is the catalog's.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER CHECK (VALUE > 0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "  CHECK (VALUE > 0) \n"), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER", Phase.Domain)], Domains.Domain(Domain(validation: ""), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER", Phase.Domain)], Domains.Domain(Domain(validation: " \n "), Context()));
    }

    [Theory]
    [InlineData("VALUE > 0")]
    [InlineData("(VALUE > 0)")]
    [InlineData("CHECKED (VALUE > 0)")]
    [InlineData("CHECK_X (VALUE > 0)")]
    [InlineData("CONSTRAINT C CHECK (VALUE > 0)")]
    [InlineData("CHECK")]
    public void A_check_source_that_does_not_start_with_the_check_keyword_fails_naming_the_domain(string validation)
    {
        // The engine stores a domain's check from the CHECK keyword — for CREATE DOMAIN and for ALTER
        // DOMAIN … ADD [CONSTRAINT] CHECK alike — so anything else is a broken catalog: never a clause to
        // write as it is, and never one to mend with a keyword of our own.
        var error = Assert.Throws<InvalidOperationException>(() => Domains.Domain(Domain(validation: validation), Context()));
        Assert.Equal($"domain D has a check source that does not start with the CHECK keyword: \"{validation}\"", error.Message);
    }

    [Fact]
    public void A_check_source_that_cannot_be_written_is_one_line_in_the_failure()
    {
        // A diagnostic is one line whatever the source holds.
        var error = Assert.Throws<InvalidOperationException>(() => Domains.Domain(Domain(validation: "(VALUE >\n\"x\")"), Context()));
        Assert.Equal("domain D has a check source that does not start with the CHECK keyword: \"(VALUE >\\n\\\"x\\\")\"", error.Message);
    }

    [Fact]
    public void The_check_keyword_is_recognized_whatever_its_case_and_what_follows_it()
    {
        // The keyword ends at its fifth letter; a blank is the engine's own spelling but not the only one.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER Check(VALUE > 0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "Check(VALUE > 0)"), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER CHECK /* c */ (VALUE > 0)", Phase.Domain)],
            Domains.Domain(Domain(validation: "CHECK /* c */ (VALUE > 0)"), Context()));
    }

    // ---- the collation ----

    [Fact]
    public void A_collation_is_left_out_when_it_is_the_character_sets_default_and_written_when_it_is_another()
    {
        // A domain's RDB$COLLATION_ID is the number of its collation within its character set — 0 is the
        // binary one, the set's own (live). With the set's default unaltered that is 0, and it says nothing;
        // an id that names another collation is written. Null is no collation at all.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40) COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 4)), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS CHAR(10) COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(14, 0, 40, 0, characters: 10, charset: 4, collation: 4)), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40)", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 0)), Context()));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40)", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4)), Context()));
        // COLLATE is a character type's clause: a number in the column of another type is not one.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS INTEGER", Phase.Domain)],
            Domains.Domain(Domain(type: Type(8, 0, 4, 0, 0, collation: 4)), Context()));
    }

    [Fact]
    public void A_text_blob_domain_carries_its_collation_too()
    {
        // A text BLOB — sub-type 1 — is what COLLATE follows as well as CHAR and VARCHAR: the grammar's
        // collate_clause closes a domain clause whatever the type (parse.y domain_clause), and the catalog
        // keeps the collation id of a text BLOB (DdlNodes.epp: a blob of subType isc_blob_text is given
        // its character set and its collation id).
        Assert.Equal([In(Path, "CREATE DOMAIN D AS BLOB SUB_TYPE 1 SEGMENT SIZE 100 COLLATE UNICODE_CI_AI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(261, 1, 8, segment: 100, charset: 4, collation: 4)), Context()));
        // The set's default collation — number 0, the set's own — is left out as for any character type.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS BLOB SUB_TYPE 1", Phase.Domain)],
            Domains.Domain(Domain(type: Type(261, 1, 8, segment: 80, charset: 4, collation: 0)), Context()));
        // A binary BLOB carries no character set to resolve a collation in: a number in its collation
        // column is catalog garbage, never asked for.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS BLOB", Phase.Domain)],
            Domains.Domain(Domain(type: Type(261, 0, 8, collation: 4)), Context()));
    }

    [Fact]
    public void A_collation_is_left_out_only_when_it_is_the_character_sets_current_default()
    {
        // UTF8 with its default collation altered — ALTER CHARACTER SET UTF8 SET DEFAULT COLLATION
        // UNICODE_CI_AI, which the script applies before any domain (Phase.CharacterSet precedes
        // Phase.Domain). From then on a type declared without COLLATE gets the set's current default: the
        // engine looks it up by RDB$DEFAULT_COLLATE_NAME and stores its number (metd.epp, METD_get_charset).
        // The binary collation — number 0, the set's own name — is no longer the default, so a domain that
        // has it must say so, or it would come back with the altered default.
        var altered = new CharacterSetRecord("UTF8", 4, "UNICODE_CI_AI", 4, "SYSDBA", null, 1);
        var binary = new CollationRecord("UTF8", 0, 4, "UTF8", 0, null, "SYSDBA", null, 1);
        var unicodeCi = new CollationRecord("UNICODE_CI", 3, 4, "UNICODE", 7, null, "SYSDBA", null, 1);
        var ctx = new DdlContext([], Keywords.IsKeyword, "SYSDBA", [altered, Win1251], [binary, UnicodeCiAi, unicodeCi], "UTF8");

        // The binary collation, number 0: not the default any more — written.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40) COLLATE UTF8", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 0)), ctx));
        // The altered default, number 4: what a domain declared without COLLATE has — left out.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40)", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 4)), ctx));
        // Any other collation is neither.
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40) COLLATE UNICODE_CI", Phase.Domain)],
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 3)), ctx));
    }

    [Fact]
    public void A_character_set_whose_default_collation_is_not_known_gets_the_collation_written()
    {
        // Nothing can be left out safely when the default is not known: the clause says what the domain has.
        var unknown = new CharacterSetRecord("UTF8", 4, null, 4, "SYSDBA", null, 1);
        var blank = new CharacterSetRecord("UTF8", 4, "", 4, "SYSDBA", null, 1);
        var binary = new CollationRecord("UTF8", 0, 4, "UTF8", 0, null, "SYSDBA", null, 1);
        var domain = Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 0));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40) COLLATE UTF8", Phase.Domain)],
            Domains.Domain(domain, new DdlContext([], Keywords.IsKeyword, "SYSDBA", [unknown, Win1251], [binary], "UTF8")));
        Assert.Equal([In(Path, "CREATE DOMAIN D AS VARCHAR(40) COLLATE UTF8", Phase.Domain)],
            Domains.Domain(domain, new DdlContext([], Keywords.IsKeyword, "SYSDBA", [blank, Win1251], [binary], "UTF8")));
    }

    [Fact]
    public void A_collation_the_snapshot_does_not_have_fails_naming_the_domain()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Domains.Domain(Domain(type: Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 99)), Context()));
        Assert.Equal("domain D names collation 99 of character set 4, which the snapshot does not have", error.Message);
    }

    // ---- names ----

    [Fact]
    public void A_domain_name_and_a_collation_name_are_quoted_where_firebird_needs_it()
    {
        // A user collation that is spelled like a keyword is quoted like any other identifier.
        var ctx = Context(collations: [UnicodeCiAi, new CollationRecord("USER", 126, 4, "UNICODE", 1, null, "SYSDBA", null, 0)]);
        Assert.Equal(
        [
            In("06_DOMAINS/user.sql", "CREATE DOMAIN \"user\" AS VARCHAR(40) COLLATE \"USER\"", Phase.Domain),
            In("06_DOMAINS/user.sql", "COMMENT ON DOMAIN \"user\" IS 'lower case, and a keyword for a collation'", Phase.Comment),
        ], Domains.Domain(Domain("user", Type(37, 0, 160, 0, characters: 40, charset: 4, collation: 126),
            description: "lower case, and a keyword for a collation"), ctx));
        Assert.Equal([In("06_DOMAINS/MiXeD Case.sql", "CREATE DOMAIN \"MiXeD Case\" AS INTEGER", Phase.Domain)],
            Domains.Domain(Domain("MiXeD Case"), Context()));
    }

    // ---- the comment ----

    [Fact]
    public void A_comment_is_an_artifact_of_its_own_after_the_definition()
    {
        Assert.Equal(
        [
            In(Path, "CREATE DOMAIN D AS INTEGER NOT NULL", Phase.Domain),
            In(Path, "COMMENT ON DOMAIN D IS 'it''s\na domain -- really'", Phase.Comment),
        ], Domains.Domain(Domain(notNull: true, description: "it's\na domain -- really"), Context()));
    }

    // ---- what every generator promises ----

    [Fact]
    public void A_domain_whose_type_cannot_be_spelled_fails_naming_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Domains.Domain(Domain(type: Type(45, length: 8)), Context()));
        Assert.Equal("domain D has field type 45, which no declaration spells", error.Message);

        var array = Assert.Throws<InvalidOperationException>(() => Domains.Domain(Domain(type: Type(8, dimensions: 2)), Context()));
        Assert.Equal("domain D is an array of 2 dimension(s) that the catalog has no bounds for", array.Message);
    }

    [Fact]
    public void The_numbers_do_not_depend_on_the_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.NotEqual("-2", (-2).ToString(CultureInfo.CurrentCulture));
            Assert.Equal([In(Path, "CREATE DOMAIN D AS DECIMAL(12,2) DEFAULT -2.5", Phase.Domain)],
                Domains.Domain(Domain(type: Type(16, 2, 8, -2, 12), @default: "-2.5"), Context()));
            Assert.Equal([In("06_DOMAINS/A.sql", "CREATE DOMAIN A AS INTEGER [-5:-1]", Phase.Domain)],
                Domains.Domain(Domain("A", Type(8, dimensions: 1, bounds: [(-5, -1)])), Context()));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Every_artifact_is_one_unterminated_non_psql_statement_in_the_numbered_layout()
    {
        var ctx = Context();
        IEnumerable<Artifact> all =
        [
            .. Domains.Domain(Domain("A", Type(7), @default: "1", notNull: true, description: "d"), ctx),
            .. Domains.Domain(Domain("B", Type(261, 1, 8, segment: 100, charset: 4, collation: 0), validation: "CHECK (VALUE IS NOT NULL)"), ctx),
            .. Domains.Domain(Domain("C", Type(26, 0, 16, 0, 38), @default: "0", description: "an INT128"), ctx),
        ];
        var artifacts = all.ToList();
        Assert.Equal(5, artifacts.Count);
        Assert.All(artifacts, a =>
        {
            Assert.False(a.Psql);
            Assert.DoesNotContain(";", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.StartsWith("06_DOMAINS/", a.Path);
        });
        Assert.Equal(
        [
            "CREATE DOMAIN A AS SMALLINT DEFAULT 1 NOT NULL",
            "COMMENT ON DOMAIN A IS 'd'",
            "CREATE DOMAIN B AS BLOB SUB_TYPE 1 SEGMENT SIZE 100 CHECK (VALUE IS NOT NULL)",
            "CREATE DOMAIN C AS INT128 DEFAULT 0",
            "COMMENT ON DOMAIN C IS 'an INT128'",
        ], artifacts.Select(a => a.Sql));
        Assert.Equal([Phase.Domain, Phase.Comment, Phase.Domain, Phase.Domain, Phase.Comment], artifacts.Select(a => a.Phase));
    }
}
