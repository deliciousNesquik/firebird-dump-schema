namespace FbDump.Tests;

/// <summary>
/// <see cref="Ident.Quote"/> — the one spelling of an identifier every layer writes, lifted from the
/// grants renderer. <see cref="GrantsTests"/> keep their two <c>Quote_ident</c> tests against the name
/// they were written with; these are the same cases against the function's home.
/// </summary>
public class IdentTests
{
    [Fact]
    public void A_plain_upper_case_name_is_written_as_it_is()
    {
        Assert.Equal("ACCOUNT", Ident.Quote("ACCOUNT"));
        Assert.Equal("BAS$ID", Ident.Quote("BAS$ID"));
        Assert.Equal("RDB$1", Ident.Quote("RDB$1"));
        Assert.Equal("A1_B2", Ident.Quote("A1_B2"));
    }

    [Fact]
    public void Anything_else_is_written_in_double_quotes_with_an_inner_quote_doubled()
    {
        Assert.Equal("\"account\"", Ident.Quote("account"));
        Assert.Equal("\"a\"\"b\"", Ident.Quote("a\"b"));
        Assert.Equal("\"MiXeD Case\"", Ident.Quote("MiXeD Case"));
        Assert.Equal("\"Ünïcødé\"", Ident.Quote("Ünïcødé"));
        Assert.Equal("\"Счёт\"", Ident.Quote("Счёт"));
    }

    [Fact]
    public void A_keyword_is_quoted_when_the_caller_says_so()
    {
        static bool IsKeyword(string name) => name == "USER";
        Assert.Equal("\"USER\"", Ident.Quote("USER", IsKeyword));
        Assert.Equal("ACCOUNT", Ident.Quote("ACCOUNT", IsKeyword));
        // The full lexicon: a non-reserved keyword is quoted too, so the spelling never depends on the engine.
        Assert.Equal("\"ABS\"", Ident.Quote("ABS", Keywords.IsKeyword));
        Assert.Equal("\"VALUE\"", Ident.Quote("VALUE", Keywords.IsKeyword));
        Assert.Equal("MY_TABLE", Ident.Quote("MY_TABLE", Keywords.IsKeyword));
        // Without a lexicon every plain name is taken as it is.
        Assert.Equal("USER", Ident.Quote("USER"));
        Assert.Equal("USER", Ident.Quote("USER", null));
    }

    [Fact]
    public void A_plain_name_is_asked_about_only_when_it_is_plain()
    {
        // A name that needs quotes anyway is never mistaken for a keyword, however the test would answer.
        Assert.Equal("\"user\"", Ident.Quote("user", _ => true));
        Assert.Equal("\"MiXeD Case\"", Ident.Quote("MiXeD Case", _ => true));
    }

    [Fact]
    public void An_empty_name_and_one_ending_in_a_newline_are_quoted()
    {
        // A bare name that ended in a newline would end the statement line with it.
        Assert.Equal("\"\"", Ident.Quote(""));
        Assert.Equal("\"A\n\"", Ident.Quote("A\n"));
        Assert.Equal("\"1START\"", Ident.Quote("1START"));
    }
}
