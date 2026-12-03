using System.Globalization;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="TypeSpeller.Spell"/> — the type of a domain, a column or a parameter as a declaration
/// spells it, from the raw codes of <see cref="DataTypeInfo"/>. These strings are the canonical output of
/// the product (ADR-0002): one row per type class. The rules are the Firebird 5.0.3 grammar's
/// (<c>src/dsql/parse.y</c>), and where the live seed database has a field of a class, its row is the data.
/// </summary>
public class TypeSpellerTests
{
    // -- inputs --

    // UTF8 (4 bytes a character) is the database's default here; WIN1251 (1 byte) is one a declaration
    // can name instead. The ids are the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 52, "WIN1251", 1, "SYSDBA", null, 1);

    static DdlContext Context(string? defaultCharsetName = "UTF8") =>
        new([], Keywords.IsKeyword, "SYSDBA", [Utf8, Win1251], [], defaultCharsetName);

    // A type as RDB$FIELDS stores it, by the columns a class reads; the collation is not the speller's.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null, int? segment = null, int? dimensions = null,
        IReadOnlyList<(int Lower, int Upper)>? bounds = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, null, segment, dimensions, bounds);

    static string Spell(DataTypeInfo type, DdlContext? ctx = null) => TypeSpeller.Spell(type, ctx ?? Context(), "domain D");

    // ---- scalar types ----

    [Theory]
    [InlineData(7, 0, 2, 0, null, "SMALLINT")]
    [InlineData(8, 0, 4, 0, 0, "INTEGER")] // live: a plain INTEGER on 5.0 carries precision 0
    [InlineData(8, 0, 4, 0, 9, "INTEGER")]
    [InlineData(16, 0, 8, 0, 18, "BIGINT")]
    [InlineData(26, 0, 16, 0, null, "INT128")]
    [InlineData(23, 0, 1, 0, null, "BOOLEAN")]
    [InlineData(10, 0, 4, 0, null, "FLOAT")]
    [InlineData(27, 0, 8, 0, null, "DOUBLE PRECISION")]
    [InlineData(12, 0, 4, 0, null, "DATE")]
    [InlineData(13, 0, 4, 0, null, "TIME")]
    [InlineData(35, 0, 8, 0, null, "TIMESTAMP")]
    [InlineData(24, 0, 8, 0, null, "DECFLOAT(16)")]
    [InlineData(25, 0, 16, 0, null, "DECFLOAT(34)")]
    [InlineData(10, 1, 4, 0, 7, "FLOAT")] // sub-type and precision are a scaled integer's; another type goes by its name
    [InlineData(27, 2, 8, 0, 15, "DOUBLE PRECISION")]
    public void A_type_that_takes_no_clause_is_spelled_by_its_name(int fieldType, int subType, int length, int scale,
        int? precision, string spelled)
    {
        Assert.Equal(spelled, Spell(Type(fieldType, subType, length, scale, precision)));
    }

    [Theory]
    [InlineData(28, "TIME WITH TIME ZONE")]
    [InlineData(29, "TIMESTAMP WITH TIME ZONE")]
    [InlineData(30, "TIME WITH TIME ZONE")]
    [InlineData(31, "TIMESTAMP WITH TIME ZONE")]
    public void A_time_zone_type_is_spelled_with_its_zone_whatever_stores_it(int fieldType, string spelled)
    {
        // 28 and 29 are what TIME and TIMESTAMP WITH TIME ZONE are stored as. 30 and 31 — blr_ex_time_tz and
        // blr_ex_timestamp_tz — are the same SQL types in their extended form, which no declaration produces:
        // the 5.0.3 grammar has them as the targets of SET BIND … TO EXTENDED TIME WITH TIME ZONE alone.
        // Spelled the same, a field that carried one would come back as its storage type.
        Assert.Equal(spelled, Spell(Type(fieldType, length: 8)));
    }

    [Theory]
    [InlineData(7, 1, 2, 0, 5, "NUMERIC(5,0)")]
    [InlineData(7, 2, 2, -1, 4, "DECIMAL(4,1)")]
    [InlineData(8, 1, 4, -2, 9, "NUMERIC(9,2)")]
    [InlineData(16, 2, 8, -2, 12, "DECIMAL(12,2)")] // live: LC_DOM_DEC
    [InlineData(16, 1, 8, 0, 18, "NUMERIC(18,0)")]
    [InlineData(26, 2, 16, -6, 38, "DECIMAL(38,6)")]
    [InlineData(26, 1, 16, 0, 20, "NUMERIC(20,0)")]
    public void A_scaled_integer_is_numeric_or_decimal_by_its_precision_and_scale(int fieldType, int subType, int length,
        int scale, int? precision, string spelled)
    {
        Assert.Equal(spelled, Spell(Type(fieldType, subType, length, scale, precision)));
    }

    [Theory]
    [InlineData(8, 2, 4, -2, 0, "DECIMAL(9,2)")] // a DECIMAL(9,2) of a database born before the engine kept precisions: never DECIMAL(0,2), and never NUMERIC
    [InlineData(7, 2, 2, -1, null, "DECIMAL(4,1)")]
    [InlineData(8, 1, 4, -2, null, "NUMERIC(9,2)")]
    [InlineData(8, 0, 4, -2, null, "NUMERIC(9,2)")]
    [InlineData(7, 1, 2, -1, null, "NUMERIC(4,1)")]
    [InlineData(16, 1, 8, -2, 0, "NUMERIC(18,2)")]
    [InlineData(26, 2, 16, -3, 0, "DECIMAL(38,3)")]
    [InlineData(27, 0, 8, -2, 0, "NUMERIC(15,2)")] // live shape: a dialect-1 NUMERIC(10,2) is a double with scale -2
    [InlineData(27, 2, 8, -2, 0, "DECIMAL(15,2)")]
    [InlineData(27, 0, 8, -3, null, "NUMERIC(15,3)")]
    [InlineData(8, 0, 4, 0, 0, "INTEGER")] // no digits after the point and no precision: the bare storage type
    public void A_numeric_without_a_usable_precision_takes_its_storage_types_own_width(int fieldType, int subType,
        int length, int scale, int? precision, string spelled)
    {
        // The precision is usable when the engine kept one: 0 is what a database that predates the column
        // has, and is not a precision. NUMERIC or DECIMAL as the sub-type says, as for a kept precision.
        Assert.Equal(spelled, Spell(Type(fieldType, subType, length, scale, precision)));
    }

    // ---- character types ----

    [Theory]
    [InlineData(14, 40, 10, 4, "CHAR(10)")]
    [InlineData(37, 160, 40, 4, "VARCHAR(40)")] // live: LC_DOM_STR
    [InlineData(37, 10, 10, 52, "VARCHAR(10) CHARACTER SET WIN1251")] // live: LC_DOM_WIN
    [InlineData(14, 10, 10, 52, "CHAR(10) CHARACTER SET WIN1251")]
    public void A_character_type_is_spelled_with_its_length_in_characters(int fieldType, int length, int characters,
        int charset, string spelled)
    {
        Assert.Equal(spelled, Spell(Type(fieldType, length: length, characters: characters, charset: charset)));
    }

    [Fact]
    public void A_character_type_without_its_length_in_characters_takes_its_bytes_over_the_character_width()
    {
        // 40 bytes of UTF8 are 10 characters; in a one-byte character set the bytes are the characters.
        Assert.Equal("VARCHAR(10)", Spell(Type(37, length: 40, charset: 4)));
        Assert.Equal("CHAR(10)", Spell(Type(14, length: 40, charset: 4)));
        Assert.Equal("VARCHAR(20) CHARACTER SET WIN1251", Spell(Type(37, length: 20, charset: 52)));

        // A character set whose width the snapshot does not have, or has as zero: the bytes are the
        // characters — never a division by nothing.
        var odd = new CharacterSetRecord("ODD", 77, "ODD", null, "SYSDBA", null, 1);
        var zero = new CharacterSetRecord("ZERO", 78, "ZERO", 0, "SYSDBA", null, 1);
        var ctx = new DdlContext([], Keywords.IsKeyword, "SYSDBA", [odd, zero], [], "UTF8");
        Assert.Equal("VARCHAR(20) CHARACTER SET ODD", Spell(Type(37, length: 20, charset: 77), ctx));
        Assert.Equal("VARCHAR(20) CHARACTER SET ZERO", Spell(Type(37, length: 20, charset: 78), ctx));
    }

    [Fact]
    public void The_catalogs_character_length_is_the_length_and_the_bytes_are_only_its_fallback()
    {
        // The engine keeps the two consistent; where a row does not, it is the characters that are declared.
        Assert.Equal("VARCHAR(40)", Spell(Type(37, length: 20, characters: 40, charset: 4)));
        Assert.Equal("CHAR(1) CHARACTER SET WIN1251", Spell(Type(14, length: 4, characters: 1, charset: 52)));
    }

    [Fact]
    public void A_character_type_names_only_a_character_set_other_than_the_database_default()
    {
        Assert.Equal("VARCHAR(40)", Spell(Type(37, length: 160, characters: 40, charset: 4)));
        Assert.Equal("VARCHAR(40) CHARACTER SET WIN1251", Spell(Type(37, length: 40, characters: 40, charset: 52)));

        // Without the database's default nothing can be left out: the character set is always said.
        Assert.Equal("VARCHAR(40) CHARACTER SET UTF8", Spell(Type(37, length: 160, characters: 40, charset: 4), Context(defaultCharsetName: null)));
    }

    // ---- BLOB ----

    [Theory]
    [InlineData(0, null, null, "BLOB")]
    [InlineData(0, 80, null, "BLOB")] // live: BLOB SUB_TYPE BINARY — 80 is the grammar's default segment size
    [InlineData(0, 80, 4, "BLOB")] // the database's default character set says nothing
    [InlineData(1, 100, 4, "BLOB SUB_TYPE 1 SEGMENT SIZE 100")] // live: BLOB SUB_TYPE TEXT SEGMENT SIZE 100
    [InlineData(1, 80, 4, "BLOB SUB_TYPE 1")]
    [InlineData(1, null, null, "BLOB SUB_TYPE 1")]
    [InlineData(0, 8192, null, "BLOB SEGMENT SIZE 8192")]
    [InlineData(0, 40, null, "BLOB SEGMENT SIZE 40")] // below the default is not the default
    [InlineData(1, 8192, 4, "BLOB SUB_TYPE 1 SEGMENT SIZE 8192")]
    [InlineData(1, 80, 52, "BLOB SUB_TYPE 1 CHARACTER SET WIN1251")]
    [InlineData(-1, 80, null, "BLOB SUB_TYPE -1")] // a user-defined negative sub-type, by its number
    public void A_blob_is_bare_when_it_is_the_engines_default_and_names_what_differs(int subType, int? segment,
        int? charset, string spelled)
    {
        // Bare BLOB is sub-type 0, segment size 80 and the database's character set — what the engine makes of
        // the word alone. Each clause is written when the catalog says otherwise, in the grammar's order:
        // BLOB [SUB_TYPE n] [SEGMENT SIZE n] [CHARACTER SET x].
        Assert.Equal(spelled, Spell(Type(261, subType, 8, segment: segment, charset: charset)));
    }

    [Fact]
    public void A_blob_names_only_a_character_set_other_than_the_database_default_or_none_at_all()
    {
        Assert.Equal("BLOB SUB_TYPE 1 CHARACTER SET UTF8",
            Spell(Type(261, 1, 8, segment: 80, charset: 4), Context(defaultCharsetName: null)));
    }

    // ---- arrays ----

    [Fact]
    public void An_array_is_spelled_by_its_bounds_after_its_element_type()
    {
        // Live: LC_DOM_ARR and LC_DOM_ARR1 of the seed.
        Assert.Equal("INTEGER [1:3, 0:4]", Spell(Type(8, 0, 4, 0, 0, dimensions: 2, bounds: [(1, 3), (0, 4)])));
        Assert.Equal("VARCHAR(10) [1:10]", Spell(Type(37, length: 40, characters: 10, charset: 4, dimensions: 1, bounds: [(1, 10)])));
        // The grammar's order for a character array: the bounds, then the character set.
        Assert.Equal("VARCHAR(10) [1:10] CHARACTER SET WIN1251",
            Spell(Type(37, length: 10, characters: 10, charset: 52, dimensions: 1, bounds: [(1, 10)])));
        // The bounds are the catalog's, whatever they are, in the order the record carries them.
        Assert.Equal("INTEGER [-5:-1]", Spell(Type(8, dimensions: 1, bounds: [(-5, -1)])));
        Assert.Equal("DECIMAL(12,2) [0:0]", Spell(Type(16, 2, 8, -2, 12, dimensions: 1, bounds: [(0, 0)])));
        Assert.Equal("INTEGER [10:20, 1:2]", Spell(Type(8, dimensions: 2, bounds: [(10, 20), (1, 2)])));
    }

    [Fact]
    public void An_array_is_spelled_from_its_bounds_even_where_the_dimension_count_is_missing()
    {
        // The count is the field's RDB$DIMENSIONS; the bounds are the rows of RDB$FIELD_DIMENSIONS, and
        // they are what the brackets say.
        Assert.Equal("INTEGER [1:2]", Spell(Type(8, bounds: [(1, 2)])));
    }

    [Fact]
    public void An_array_whose_dimensions_the_catalog_has_no_bounds_for_fails_instead_of_becoming_a_scalar()
    {
        // A domain of two dimensions written without its brackets would be another type altogether: no
        // bounds are made up, for one dimension any more than for two.
        var missing = Assert.Throws<InvalidOperationException>(() => Spell(Type(8, dimensions: 2)));
        Assert.Contains("domain D", missing.Message);
        Assert.Contains("2", missing.Message);
        var single = Assert.Throws<InvalidOperationException>(() => Spell(Type(8, dimensions: 1)));
        Assert.Contains("domain D", single.Message);

        var partial = Assert.Throws<InvalidOperationException>(() => Spell(Type(8, dimensions: 2, bounds: [(1, 3)])));
        Assert.Contains("domain D", partial.Message);
        var extra = Assert.Throws<InvalidOperationException>(() => Spell(Type(8, dimensions: 1, bounds: [(1, 3), (0, 4)])));
        Assert.Contains("domain D", extra.Message);

        Assert.Equal("INTEGER", Spell(Type(8, dimensions: 0)));
        Assert.Equal("INTEGER", Spell(Type(8, dimensions: null)));
    }

    // ---- numbers ----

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
            Assert.Equal("NUMERIC(9,2)", Spell(Type(8, 1, 4, -2, 9)));
            Assert.Equal("INTEGER [-5:-1]", Spell(Type(8, dimensions: 1, bounds: [(-5, -1)])));
            Assert.Equal("BLOB SUB_TYPE -1", Spell(Type(261, -1, 8)));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    // ---- the collation clause ----

    // UTF8's collations by their number: the binary one is 0 and is named after the set.
    static readonly CollationRecord Utf8Binary = new("UTF8", 0, 4, "UTF8", 0, null, "SYSDBA", null, 1);
    static readonly CollationRecord UnicodeCiAi = new("UNICODE_CI_AI", 4, 4, "UNICODE", 7, null, "SYSDBA", null, 1);

    static DdlContext CollationContext(CharacterSetRecord utf8, params CollationRecord[] collations) =>
        new([], Keywords.IsKeyword, "SYSDBA", [utf8, Win1251], collations, "UTF8");

    // UTF8 with its default collation altered to UNICODE_CI_AI (ALTER CHARACTER SET UTF8 SET DEFAULT COLLATION).
    static readonly CharacterSetRecord Utf8Altered = new("UTF8", 4, "UNICODE_CI_AI", 4, "SYSDBA", null, 1);

    [Fact]
    public void The_collation_clause_is_left_out_exactly_when_the_collation_is_the_character_sets_current_default()
    {
        // With the default unaltered the binary collation is the default, and says nothing.
        var plain = CollationContext(Utf8, Utf8Binary, UnicodeCiAi);
        Assert.Null(TypeSpeller.Collation(null, 4, plain));
        Assert.Null(TypeSpeller.Collation(0, 4, plain));
        Assert.Equal(" COLLATE UNICODE_CI_AI", TypeSpeller.Collation(4, 4, plain));

        // After the alter 0 is no longer the default and 4 is: the one is written, the other left out.
        var altered = CollationContext(Utf8Altered, Utf8Binary, UnicodeCiAi);
        Assert.Equal(" COLLATE UTF8", TypeSpeller.Collation(0, 4, altered));
        Assert.Null(TypeSpeller.Collation(4, 4, altered));
        // No collation is no clause, whatever the default is.
        Assert.Null(TypeSpeller.Collation(null, 4, altered));
    }

    [Fact]
    public void A_collation_is_written_when_the_character_sets_default_is_not_known_or_has_no_row_for_number_zero()
    {
        // Nothing can be left out safely without a known default.
        Assert.Equal(" COLLATE UTF8", TypeSpeller.Collation(0, 4, CollationContext(new CharacterSetRecord("UTF8", 4, null, 4, "SYSDBA", null, 1), Utf8Binary)));
        Assert.Equal(" COLLATE UTF8", TypeSpeller.Collation(0, 4, CollationContext(new CharacterSetRecord("UTF8", 4, "", 4, "SYSDBA", null, 1), Utf8Binary)));
        // Number 0 is the binary collation, named after its character set — the name is the set's where the
        // snapshot has no collation row for it.
        Assert.Equal(" COLLATE UTF8", TypeSpeller.Collation(0, 4, CollationContext(Utf8Altered)));
    }

    [Fact]
    public void A_collation_name_is_quoted_where_firebird_needs_it_and_compared_as_it_is_spelled()
    {
        var user = new CollationRecord("USER", 126, 4, "UNICODE", 1, null, "SYSDBA", null, 0);
        Assert.Equal(" COLLATE \"USER\"", TypeSpeller.Collation(126, 4, CollationContext(Utf8Altered, user)));

        // A collation whose name differs from the default's by case alone is another collation: names are
        // compared ordinally, never linguistically.
        var lowerCase = new CollationRecord("utf8", 127, 4, "UTF8", 0, null, "SYSDBA", null, 0);
        Assert.Equal(" COLLATE \"utf8\"", TypeSpeller.Collation(127, 4, CollationContext(Utf8, Utf8Binary, lowerCase)));
    }

    [Fact]
    public void A_collation_or_a_character_set_that_is_not_in_the_context_fails_naming_the_owner()
    {
        var ctx = CollationContext(Utf8, Utf8Binary);
        var collation = Assert.Throws<InvalidOperationException>(() => TypeSpeller.Collation(99, 4, ctx, "domain D"));
        Assert.Equal("domain D names collation 99 of character set 4, which the snapshot does not have", collation.Message);
        var set = Assert.Throws<InvalidOperationException>(() => TypeSpeller.Collation(4, 99, ctx, "domain D"));
        Assert.Equal("domain D names character set 99, which the snapshot does not have", set.Message);

        // Without an owner the message says what it can.
        var anonymous = Assert.Throws<InvalidOperationException>(() => TypeSpeller.Collation(99, 4, ctx));
        Assert.Equal("a type names collation 99 of character set 4, which the snapshot does not have", anonymous.Message);
    }

    // ---- what cannot be spelled ----

    [Theory]
    [InlineData(9)] // QUAD
    [InlineData(40)] // CSTRING: the external function dialect's alone
    [InlineData(45)] // BLOB_ID
    public void A_type_no_declaration_spells_fails_with_its_owner_named(int fieldType)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Spell(Type(fieldType, length: 8)));
        Assert.Contains("domain D", error.Message);
        Assert.Contains(TypeSpeller.Num(fieldType), error.Message);
    }

    [Fact]
    public void A_character_type_naming_a_character_set_that_is_not_in_the_context_fails()
    {
        var unknown = Assert.Throws<InvalidOperationException>(() => Spell(Type(37, length: 40, characters: 10, charset: 99)));
        Assert.Contains("domain D", unknown.Message);
        Assert.Contains("99", unknown.Message);

        var none = Assert.Throws<InvalidOperationException>(() => Spell(Type(37, length: 40, characters: 10)));
        Assert.Contains("domain D", none.Message);
        Assert.Contains("NULL", none.Message);
    }
}
