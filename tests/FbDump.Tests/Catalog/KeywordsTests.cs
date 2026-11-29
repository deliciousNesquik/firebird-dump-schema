using System.Text.RegularExpressions;

namespace FbDump.Tests;

/// <summary>
/// <see cref="Keywords"/>: the Firebird 3/4/5 lexicon as data — a reserved word is recognized whatever
/// its case, a word the engine does not know is not, and the data itself is what the lookup assumes:
/// sorted, unique, and spelled like the plain identifiers <see cref="GrantRenderer.QuoteIdent"/> asks about.
/// </summary>
public class KeywordsTests
{
    [Theory]
    [InlineData("USER")]
    [InlineData("SCHEMA")]
    [InlineData("TYPE")]
    [InlineData("SELECT")]
    [InlineData("VALUE")]
    public void Reserved_and_non_reserved_words_of_every_supported_version_are_keywords(string word)
    {
        // TYPE is a keyword of Firebird 5 only, USER and SCHEMA of all three; an identifier the parser
        // reads as a word is quoted on every server, so the output never depends on the engine's version.
        Assert.True(Keywords.IsKeyword(word));
    }

    [Theory]
    [InlineData("ACCOUNT")]
    [InlineData("TOTAL")]
    [InlineData("MY_TABLE")]
    [InlineData("T")]
    [InlineData("")]
    public void Words_the_engine_does_not_know_are_plain_identifiers(string word)
    {
        Assert.False(Keywords.IsKeyword(word));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("User")]
    [InlineData("sCheMa")]
    public void The_test_ignores_case_but_nothing_else(string word)
    {
        // Unquoted identifiers fold to upper case, so a lower-case user is the reserved USER as well.
        Assert.True(Keywords.IsKeyword(word));
    }

    [Fact]
    public void Every_word_the_Firebird_5_lexer_knows_is_in_the_data()
    {
        // The 3.0 and 4.0 lists the Python tool carried are subsets of the 5.0 token table; the data is
        // that table, 499 words — one that goes missing would leave its identifiers unquoted.
        Assert.Equal(499, Keywords.Count);
        Assert.Equal(Keywords.Count, Keywords.All.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_words_are_handed_out_read_only()
    {
        // The lookup's own table: a caller can look, but cannot reorder or replace a word in it.
        Assert.False(Keywords.All is string[]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)Keywords.All)[0] = "ACCOUNT");
        Assert.True(Keywords.IsKeyword("ABS"));
    }

    [Fact]
    public void The_words_are_sorted_ordinally()
    {
        // The lookup is a binary search: it finds a word only in an ordinally sorted table.
        var sorted = Keywords.All.OrderBy(word => word, StringComparer.Ordinal);
        Assert.Equal(sorted, Keywords.All);
    }

    [Fact]
    public void Every_word_is_spelled_like_a_plain_identifier()
    {
        // QuoteIdent asks about a name only when it is [A-Z][A-Z0-9_$]*; a word outside that shape could
        // never match one and would be a mistake in the data.
        Assert.DoesNotContain(Keywords.All, word => !Regex.IsMatch(word, @"\A[A-Z][A-Z0-9_$]*\z"));
    }

    [Theory]
    [InlineData("AUTONOMOUS")]
    [InlineData("INT128")]
    [InlineData("DECFLOAT")]
    [InlineData("BLOB_APPEND")]
    [InlineData("RETURNING")]
    [InlineData("LIST")]
    public void Words_added_by_later_versions_are_present(string word)
    {
        Assert.True(Keywords.IsKeyword(word));
    }
}
