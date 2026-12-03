namespace FirebirdDumpSchema.Tests;

public class RenderTests
{
    // ---- the basics; every expected string is spelled out in full ----

    [Fact]
    public void Non_psql_statement_gets_semicolon() =>
        Assert.Equal("CREATE DOMAIN D INTEGER;\n", Renderer.Render([Plain("CREATE DOMAIN D INTEGER")]));

    [Fact]
    public void Consecutive_psql_shares_one_block() =>
        Assert.Equal("SET TERM ^ ;\n\nCREATE PROCEDURE A\nAS\nBEGIN\nEND\n^\n\nCREATE PROCEDURE B\nAS\nBEGIN\nEND\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql("CREATE PROCEDURE A\nAS\nBEGIN\nEND"), Psql("CREATE PROCEDURE B\nAS\nBEGIN\nEND")]));

    [Fact]
    public void Terminator_falls_back_when_caret_in_body() =>
        Assert.Contains("SET TERM ~ ;", Renderer.Render([Psql("CREATE PROCEDURE P\nAS\nBEGIN\n/* a ^ b */\nEND")]));

    [Fact]
    public void Comment_line_closes_psql_block() =>
        Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n\n-- note\n", Renderer.Render([Psql("P"), Plain("-- note")]));

    [Fact]
    public void Trailing_line_comment_puts_semicolon_on_own_line() =>
        Assert.Equal("SELECT 1 -- note\n;\n", Renderer.Render([Plain("SELECT 1 -- note")]));

    [Fact]
    public void Strips_trailing_terminator_char() =>
        Assert.Equal("SET TERM ^ ;\n\nEND\n^\n\nSET TERM ; ^\n", Renderer.Render([Psql("END^")]));

    // ---- terminator: the first candidate no PSQL body contains; ^ again once all six are taken ----

    [Theory]
    [InlineData("P ^ Q", "SET TERM ~ ;\n\nP ^ Q\n~\n\nSET TERM ; ~\n")]
    [InlineData("P ^ Q ~ R", "SET TERM @ ;\n\nP ^ Q ~ R\n@\n\nSET TERM ; @\n")]
    [InlineData("P ^ ~ @ Q", "SET TERM # ;\n\nP ^ ~ @ Q\n#\n\nSET TERM ; #\n")]
    [InlineData("P ^ ~ @ # Q", "SET TERM ! ;\n\nP ^ ~ @ # Q\n!\n\nSET TERM ; !\n")]
    [InlineData("P ^ ~ @ # ! Q", "SET TERM % ;\n\nP ^ ~ @ # ! Q\n%\n\nSET TERM ; %\n")]
    [InlineData("P ^ ~ @ # ! % Q", "SET TERM ^ ;\n\nP ^ ~ @ # ! % Q\n^\n\nSET TERM ; ^\n")]
    public void Terminator_is_the_first_candidate_the_bodies_lack(string body, string expected) =>
        Assert.Equal(expected, Renderer.Render([Psql(body)]));

    [Fact]
    public void Only_psql_bodies_limit_the_terminator() =>
        Assert.Equal("X ^ Y;\n\nSET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n", Renderer.Render([Plain("X ^ Y"), Psql("P")]));

    [Fact]
    public void Every_psql_body_of_the_document_is_checked() =>
        Assert.Equal("SET TERM @ ;\n\nP ^ Q\n@\n\nR ~ S\n@\n\nSET TERM ; @\n",
            Renderer.Render([Psql("P ^ Q^"), Psql("R ~ S~")]));

    [Fact]
    public void Terminator_avoids_characters_the_bodies_contain() =>
        Assert.Equal("SET TERM ~ ;\n\nCREATE OR ALTER PROCEDURE P AS BEGIN v = 'a^b'; END\n~\n\nSET TERM ; ~\n",
            Renderer.Render([Psql("CREATE OR ALTER PROCEDURE P AS BEGIN v = 'a^b'; END")]));

    // ---- what counts as a statement ----

    [Fact]
    public void No_statements_render_an_empty_string() => Assert.Equal("", Renderer.Render([]));

    [Fact]
    public void Documents_of_only_empty_statements_render_an_empty_string() =>
        Assert.Equal("", Renderer.Render([Plain(""), Psql("  \n ")]));

    [Fact]
    public void Empty_and_whitespace_statements_are_skipped() =>
        Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql(""), Plain("   "), Psql("\n\t"), Psql("P")]));

    [Theory]
    [InlineData("  P \n ", "SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n")]
    [InlineData("   -- note", "-- note\n")]
    [InlineData("\u001C-- note", "SET TERM ^ ;\n\n\u001C-- note\n^\n\nSET TERM ; ^\n")] // U+001C is not trimmed, so this is a statement, not a comment
    public void Statements_are_stripped_before_they_are_classified(string sql, string expected) =>
        Assert.Equal(expected, Renderer.Render([Psql(sql)]));

    [Fact]
    public void Comment_only_documents_open_no_block() =>
        Assert.Equal("-- a\n\n-- b\n", Renderer.Render([Plain("-- a"), Plain("  -- b")]));

    [Fact]
    public void Comment_lines_are_verbatim_even_when_flagged_psql() =>
        Assert.Equal("-- only a comment\n", Renderer.Render([Psql("-- only a comment")]));

    [Fact]
    public void A_comment_line_in_front_of_a_body_makes_the_whole_statement_a_comment() =>
        // The statement, not the line, is what is classified: the body follows verbatim and gets no
        // terminator. A comment is an artifact of its own.
        Assert.Equal("-- note\nCREATE TABLE T (A INT)\n", Renderer.Render([Plain("-- note\nCREATE TABLE T (A INT)")]));

    // A comment flagged PSQL counts for the terminator like any PSQL body — and opens no block itself.
    [Fact]
    public void A_psql_flagged_comment_is_verbatim_and_still_reserves_the_terminator() =>
        Assert.Equal("-- uses ^ here\n\nSET TERM ~ ;\n\nP\n~\n\nSET TERM ; ~\n",
            Renderer.Render([Psql("-- uses ^ here"), Psql("P")]));

    [Fact]
    public void A_trailing_terminator_in_a_psql_comment_does_not_reserve_it() =>
        // The one character dropped from every PSQL body — the stray terminator the catalog leaves — is
        // dropped from a comment's too, before the reservation looks at it; the comment is emitted with it.
        Assert.Equal("-- uses ^\n\nSET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql("-- uses ^"), Psql("P")]));

    [Theory]
    [InlineData("---", "---\n")]
    [InlineData("- -", "- -;\n")]
    public void Only_a_leading_double_dash_makes_a_comment(string sql, string expected) =>
        Assert.Equal(expected, Renderer.Render([Plain(sql)]));

    [Fact]
    public void Plain_statements_get_semicolons() =>
        Assert.Equal("CREATE TABLE T (A INT);\n\nALTER TABLE T ADD X INT;\n",
            Renderer.Render([Plain("CREATE TABLE T (A INT)"), Plain("ALTER TABLE T ADD X INT;")]));

    [Fact]
    public void Trailing_semicolon_run_is_stripped_then_one_is_added() =>
        Assert.Equal("GRANT ALL;;;\n", Renderer.Render([Plain("GRANT ALL;;  ; \n")]));

    // ---- the ends are trimmed with the runtime's whitespace set (Trim/TrimEnd): U+001C..U+001F are not part of
    // it, so they stay on a body — and a terminator they follow is then not a trailing one ----

    [Theory]
    [InlineData("P\u001C", "SET TERM ^ ;\n\nP\u001C\n^\n\nSET TERM ; ^\n")]
    [InlineData("\u001D P \u001E", "SET TERM ^ ;\n\n\u001D P \u001E\n^\n\nSET TERM ; ^\n")]
    [InlineData("P\u001C^", "SET TERM ^ ;\n\nP\u001C\n^\n\nSET TERM ; ^\n")] // the trailing terminator is dropped; the character before it stays
    [InlineData("P ^ \u001C", "SET TERM ~ ;\n\nP ^ \u001C\n~\n\nSET TERM ; ~\n")] // not a trailing terminator: it reserves '^' like any other
    [InlineData("P\r\n", "SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n")]
    public void Psql_bodies_are_trimmed_at_the_ends(string body, string expected) =>
        Assert.Equal(expected, Renderer.Render([Psql(body)]));

    [Theory]
    [InlineData("GRANT\u001C\u001F", "GRANT\u001C\u001F;\n")]
    [InlineData("\u001DGRANT", "\u001DGRANT;\n")]
    [InlineData("GRANT;\u001F", "GRANT;\u001F;\n")] // the stray ';' is no longer the last character: it stays, and one is added
    [InlineData("A\r\nB", "A\r\nB;\n")] // only the ends are trimmed: line endings inside a statement stay as they are
    public void Plain_statements_are_trimmed_at_the_ends(string sql, string expected) =>
        Assert.Equal(expected, Renderer.Render([Plain(sql)]));

    // ---- non-PSQL: a trailing line comment would swallow a `;`, so it moves to its own line ----

    [Theory]
    [InlineData("SELECT 'a' -- note", "SELECT 'a' -- note\n;\n")] // two quotes before `--`: even
    [InlineData("SELECT 1 -- it's", "SELECT 1 -- it's\n;\n")] // quotes after `--` do not count
    [InlineData("SELECT 'a\nSELECT 1 -- x", "SELECT 'a\nSELECT 1 -- x\n;\n")] // only the last line counts
    [InlineData("GRANT 'a' -- b -- c", "GRANT 'a' -- b -- c\n;\n")] // quotes before the first `--` count
    [InlineData("GRANT ''a'' -- x", "GRANT ''a'' -- x\n;\n")]
    [InlineData("GRANT X -- a'b'c", "GRANT X -- a'b'c\n;\n")]
    [InlineData("GRANT X -- note;", "GRANT X -- note\n;\n")] // the stray `;` is dropped before the comment check
    [InlineData("SELECT 1 --", "SELECT 1 --\n;\n")]
    public void Semicolon_goes_on_its_own_line_after_a_line_comment(string sql, string expected) =>
        Assert.Equal(expected, Renderer.Render([Plain(sql)]));

    [Theory]
    [InlineData("INSERT INTO T VALUES ('-- x')", "INSERT INTO T VALUES ('-- x');\n")]
    [InlineData("SELECT 'a -- note", "SELECT 'a -- note;\n")] // one quote before `--`: odd, so not a comment
    [InlineData("GRANT 'a'' -- x", "GRANT 'a'' -- x;\n")] // three quotes before `--`: odd
    [InlineData("SELECT ''\nSELECT ' -- x", "SELECT ''\nSELECT ' -- x;\n")]
    [InlineData("SELECT 'a'", "SELECT 'a';\n")]
    public void A_double_dash_inside_a_literal_is_not_a_comment(string sql, string expected) =>
        Assert.Equal(expected, Renderer.Render([Plain(sql)]));

    // ---- where SET TERM blocks open and close ----

    [Fact]
    public void A_plain_statement_closes_the_block_and_more_plain_statements_stay_outside_it() =>
        Assert.Equal("SET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE P AS BEGIN END\n^\n\nSET TERM ; ^\n\n"
            + "COMMENT ON PROCEDURE P IS 'x';\n\nGRANT EXECUTE ON PROCEDURE P TO U;\n",
            Renderer.Render([
                Psql("CREATE OR ALTER PROCEDURE P AS BEGIN END"),
                Plain("COMMENT ON PROCEDURE P IS 'x'"),
                Plain("GRANT EXECUTE ON PROCEDURE P TO U"),
            ]));

    [Fact]
    public void A_psql_statement_after_a_plain_one_opens_a_new_block() =>
        Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n\nX;\n\nSET TERM ^ ;\n\nQ\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql("P"), Plain("X"), Psql("Q")]));

    [Fact]
    public void Empty_statements_inside_a_block_do_not_close_it() =>
        Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nQ\n^\n\nSET TERM ; ^\n", Renderer.Render([Psql("P"), Plain("  "), Psql("Q")]));

    [Fact]
    public void A_comment_between_psql_statements_splits_the_block() =>
        Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n\n-- note\n\nSET TERM ^ ;\n\nQ\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql("P"), Plain("-- note"), Psql("Q")]));

    [Fact]
    public void Comment_lines_are_verbatim_and_empty_statements_are_skipped() =>
        Assert.Equal("SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n",
            Renderer.Render([Plain("SET SQL DIALECT 3"), Plain("-- Default character set: UTF8"), Plain("   ")]));

    [Fact]
    public void Consecutive_psql_share_one_block_and_the_trailing_block_is_closed() =>
        Assert.Equal("SET TERM ^ ;\n\nCREATE OR ALTER PACKAGE K AS BEGIN END\n^\n\nRECREATE PACKAGE BODY K AS BEGIN END\n^\n\nSET TERM ; ^\n",
            Renderer.Render([Psql("CREATE OR ALTER PACKAGE K AS BEGIN END"), Psql("RECREATE PACKAGE BODY K AS BEGIN END^")]));

    // ---- a stray terminator at the end of a PSQL body: exactly one character, whatever it meant ----

    [Theory]
    [InlineData("END -- ^", "SET TERM ^ ;\n\nEND --\n^\n\nSET TERM ; ^\n")] // even one closing a comment
    [InlineData("END -- ~", "SET TERM ^ ;\n\nEND --\n^\n\nSET TERM ; ^\n")]
    [InlineData("END\n-- ^\n", "SET TERM ^ ;\n\nEND\n--\n^\n\nSET TERM ; ^\n")]
    [InlineData("END^ \n", "SET TERM ^ ;\n\nEND\n^\n\nSET TERM ; ^\n")]
    [InlineData("END %", "SET TERM ^ ;\n\nEND\n^\n\nSET TERM ; ^\n")] // every candidate counts, not just ^
    [InlineData("END^^", "SET TERM ~ ;\n\nEND^\n~\n\nSET TERM ; ~\n")] // only one is dropped; the survivor reserves ^
    public void One_trailing_terminator_is_stripped(string body, string expected) =>
        Assert.Equal(expected, Renderer.Render([Psql(body)]));

    [Theory]
    [InlineData("END -- x", "SET TERM ^ ;\n\nEND -- x\n^\n\nSET TERM ; ^\n")]
    [InlineData("END /* ^ */", "SET TERM ~ ;\n\nEND /* ^ */\n~\n\nSET TERM ; ~\n")]
    public void Psql_terminator_sits_on_its_own_line(string body, string expected) =>
        Assert.Equal(expected, Renderer.Render([Psql(body)]));

    // `new Statement(...)` spelled short, so the expected strings stay the widest thing on each line.
    static Statement Psql(string sql) => new(sql, true);

    static Statement Plain(string sql) => new(sql, false);
}
