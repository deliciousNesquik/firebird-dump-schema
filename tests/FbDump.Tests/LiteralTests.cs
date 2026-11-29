namespace FbDump.Tests;

/// <summary>
/// <see cref="Literal.Quote"/> — a string literal as Firebird reads it back: the text in single quotes,
/// a quote inside doubled, and nothing else touched.
/// </summary>
public class LiteralTests
{
    [Fact]
    public void The_text_goes_in_single_quotes_unchanged()
    {
        Assert.Equal("''", Literal.Quote(""));
        Assert.Equal("'plain'", Literal.Quote("plain"));
        Assert.Equal("'it''s bad'", Literal.Quote("it's bad"));
        Assert.Equal("'''quoted'''", Literal.Quote("'quoted'"));
        Assert.Equal("'three''''quotes'", Literal.Quote("three''quotes"));
    }

    [Fact]
    public void Nothing_else_is_escaped()
    {
        // A line break, a double quote, a double hyphen and a backslash are the literal's own characters.
        Assert.Equal("'line one\nline two'", Literal.Quote("line one\nline two"));
        Assert.Equal("'a \"role\"'", Literal.Quote("a \"role\""));
        Assert.Equal("'-- not a comment'", Literal.Quote("-- not a comment"));
        Assert.Equal("'C:\\path\\'", Literal.Quote("C:\\path\\"));
        Assert.Equal("'%s %d @1'", Literal.Quote("%s %d @1"));
    }
}
