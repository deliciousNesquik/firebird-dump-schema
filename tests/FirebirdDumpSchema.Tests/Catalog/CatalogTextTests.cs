namespace FirebirdDumpSchema.Tests;

/// <summary>
/// How the catalog's text is read (<see cref="CatalogText"/>): names without the blanks a CHAR column
/// pads them with, sources as stored; a default clause without its leading <c>=</c> or <c>DEFAULT</c>;
/// a computed expression without a stray trailing parenthesis — the two defects of the Python tool's
/// library that <c>db.py</c> patched, ported rule for rule; and the system flag an InterBase-born
/// database leaves NULL.
/// </summary>
public class CatalogTextTests : IDisposable
{
    // Both rules on a computed expression tell the operator what they did; the warnings land here.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public CatalogTextTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- names and sources --

    [Fact]
    public void A_char_column_is_trimmed_of_its_padding_blanks()
    {
        var row = CatalogRows.Row(("RDB$RELATION_NAME", "RDB$DATABASE                   "), ("RDB$OWNER_NAME", "SYSDBA                          "));
        Assert.Equal("RDB$DATABASE", CatalogText.Name(row, "RDB$RELATION_NAME"));
        Assert.Equal("SYSDBA", CatalogText.Optional(row, "RDB$OWNER_NAME"));
    }

    [Fact]
    public void Padding_blanks_are_trimmed_from_the_end_only()
    {
        // CHAR columns are padded on the right; a blank inside or before a quoted name is the name's.
        var row = CatalogRows.Row(("RDB$RELATION_NAME", "A B                             "), ("RDB$OWNER_NAME", " X                              "));
        Assert.Equal("A B", CatalogText.Name(row, "RDB$RELATION_NAME"));
        Assert.Equal(" X", CatalogText.Optional(row, "RDB$OWNER_NAME"));
    }

    [Fact]
    public void A_null_name_is_refused()
    {
        // A NOT NULL column of the catalog that comes back NULL is a broken catalog, not an empty name.
        var row = CatalogRows.Row(("RDB$RELATION_NAME", null));
        Assert.Throws<InvalidOperationException>(() => CatalogText.Name(row, "RDB$RELATION_NAME"));
    }

    [Fact]
    public void An_optional_char_is_null_when_the_column_is()
    {
        Assert.Null(CatalogText.Optional(CatalogRows.Row(("RDB$OWNER_NAME", null)), "RDB$OWNER_NAME"));
    }

    [Fact]
    public void A_source_is_taken_verbatim_whatever_its_blanks()
    {
        // Sources and descriptions are BLOBs and messages are VARCHARs: neither is padded, and what they
        // hold — leading blanks, trailing blanks, line ends — is what was written.
        var row = CatalogRows.Row(("RDB$VIEW_SOURCE", CatalogRows.Blob(" select 1 \r\n")), ("RDB$MESSAGE", "keep  "));
        Assert.Equal(" select 1 \r\n", CatalogText.Source(row, "RDB$VIEW_SOURCE"));
        Assert.Equal("keep  ", CatalogText.Source(row, "RDB$MESSAGE"));
        Assert.Null(CatalogText.Source(CatalogRows.Row(("RDB$MESSAGE", null)), "RDB$MESSAGE"));
    }

    // -- the system flag --

    [Theory]
    [InlineData(null, false)]
    [InlineData((short)0, false)]
    [InlineData((short)1, true)]
    [InlineData((short)6, true)]
    public void A_null_system_flag_is_a_user_object_and_any_positive_value_a_system_one(short? flag, bool system)
    {
        Assert.Equal(system, CatalogText.IsSystem(flag));
    }

    // -- the default clause --

    [Theory]
    [InlineData("=1", "1")]
    [InlineData("= 1", "1")]
    [InlineData("=  'x'", "'x'")]
    [InlineData("DEFAULT 5", "5")]
    [InlineData("default 'y'", "'y'")]
    [InlineData("Default\n  current_timestamp", "current_timestamp")]
    [InlineData("  =   cast('2000-01-01' as date)", "cast('2000-01-01' as date)")]
    [InlineData("'literal'", "'literal'")]
    [InlineData("DEFAULTER", "DEFAULTER")]
    public void A_default_loses_its_leading_equals_or_DEFAULT_keyword_and_its_blanks(string raw, string expected)
    {
        Assert.Equal(expected, CatalogText.Default(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("DEFAULT")]
    [InlineData("=   ")]
    public void No_default_is_null(string? raw)
    {
        Assert.Null(CatalogText.Default(raw));
    }

    // -- the computed expression --

    [Theory]
    [InlineData("a + b")]
    [InlineData("(a + b) * 2")]
    [InlineData("(iif(a > 0, '(', ')'))")]
    [InlineData("(position(')', s))")]
    [InlineData("(case when a = 1 then 1 end)\r\n")]
    [InlineData("''''")]
    [InlineData("(\"col)\")")]
    public void A_balanced_expression_is_kept_as_stored_and_says_nothing(string raw)
    {
        // Parentheses inside literals, quoted names and comments do not count.
        Assert.Equal(raw, CatalogText.Computed(raw, "D"));
        Assert.Equal("", stderr.ToString());
    }

    [Theory]
    [InlineData("(iif(a > 0, 1, 0))\r\n)", "(iif(a > 0, 1, 0))", 1)]
    [InlineData("(a + b) ) )  ", "(a + b)", 5)]
    [InlineData("(a + b)))", "(a + b)", 2)]
    [InlineData("a + b)", "a + b", 1)]
    [InlineData("(a + b) -- )\n)", "(a + b) -- )", 1)]
    public void A_trailing_run_of_parentheses_and_blanks_is_dropped(string raw, string expected, int stray)
    {
        // The count is what follows the first parenthesis that closes more than was opened — blanks
        // included; what is kept is cut there and stripped of trailing blanks.
        Assert.Equal(expected, CatalogText.Computed(raw, "D"));
        Assert.Equal($"[WARNING] computed expression of D carries {stray} stray character(s) after its last balanced parenthesis; they were dropped\n",
            stderr.ToString());
    }

    [Theory]
    [InlineData("(a + b) ) and c")]
    [InlineData("(a + b)) x")]
    [InlineData("a) /* comment */")]
    [InlineData("(x) /* ) ( */) 7")]
    public void An_unbalanced_expression_with_anything_else_in_its_tail_is_kept_as_stored(string raw)
    {
        // Only a tail of nothing but parentheses and blanks is dropped; anything else means the assumption
        // behind the rule does not hold, and the operator is told.
        Assert.Equal(raw, CatalogText.Computed(raw, "D"));
        Assert.Equal("[WARNING] computed expression of D has unbalanced parentheses and was dumped as stored; the result may not be applicable\n",
            stderr.ToString());
    }

    [Fact]
    public void No_expression_is_null_and_says_nothing()
    {
        Assert.Null(CatalogText.Computed(null, "D"));
        Assert.Equal("", CatalogText.Computed("", "D"));
        Assert.Equal("", stderr.ToString());
    }
}
