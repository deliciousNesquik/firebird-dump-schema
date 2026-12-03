namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Literal.Quote"/> — a string literal as Firebird reads it back: the text in single quotes,
/// a quote inside doubled, its line breaks LF, and nothing else touched.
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

    [Fact]
    public void A_carriage_return_inside_the_text_is_written_as_a_line_feed()
    {
        // No \r in anything fb-dump writes (AGENTS.md), a literal included: a comment, an exception
        // message. A CRLF and a lone CR are the author's platform's line break, as in a stored source, and
        // come out as LF; nothing else in the text changes, a quote inside is still doubled.
        Assert.Equal("'line one\nline two'", Literal.Quote("line one\r\nline two"));
        Assert.Equal("'line one\nline two'", Literal.Quote("line one\rline two"));
        Assert.Equal("'it''s\nline two'", Literal.Quote("it's\r\nline two"));
    }
}
