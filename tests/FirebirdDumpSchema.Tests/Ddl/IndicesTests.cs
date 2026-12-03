namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Indices.Index"/> — a user index's DDL from an <see cref="IndexRecord"/> and a
/// <see cref="DdlContext"/>: <c>CREATE [UNIQUE ][DESCENDING ]INDEX</c> over the quoted segments or the
/// catalog's own <c>COMPUTED BY</c> expression, with the <c>WHERE</c> condition of a partial index, the
/// comment after the create and — for an inactive one — the <c>ALTER INDEX … INACTIVE</c> last. The
/// strings here are the canonical output of the product (ADR-0002); the seed database's indices are the
/// data where they have them, so the round-trip of Task 24 meets exactly these.
/// </summary>
public class IndicesTests
{
    // -- inputs --

    static DdlContext Context(Func<string, bool>? isKeyword = null) => new([], isKeyword ?? Keywords.IsKeyword, "SYSDBA");

    static IndexRecord Index(string name = "IX_T", string table = "T", bool unique = false, bool descending = false,
        bool active = true, IReadOnlyList<string>? segments = null, string? expression = null,
        string? condition = null, string? description = null) =>
        new(name, table, unique, descending, active, segments ?? [], expression, condition, description, 0);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    const string Path = "08_INDICES/IX_T.sql";

    // ---- the create ----

    [Fact]
    public void A_column_index_is_one_artifact_in_the_indices_file()
    {
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T (A, B)", Phase.Index)],
            Indices.Index(Index(segments: ["A", "B"]), Context()));
    }

    [Fact]
    public void A_unique_index_says_unique()
    {
        Assert.Equal([In(Path, "CREATE UNIQUE INDEX IX_T ON T (CODE)", Phase.Index)],
            Indices.Index(Index(unique: true, segments: ["CODE"]), Context()));
    }

    [Fact]
    public void A_descending_index_says_descending_after_the_uniqueness()
    {
        // The record carries the whole index's direction (RDB$INDEX_TYPE); ASCENDING is the default and
        // says nothing. The grammar's order: UNIQUE first, then the direction.
        Assert.Equal([In(Path, "CREATE DESCENDING INDEX IX_T ON T (A)", Phase.Index)],
            Indices.Index(Index(descending: true, segments: ["A"]), Context()));
        Assert.Equal([In(Path, "CREATE UNIQUE DESCENDING INDEX IX_T ON T (A)", Phase.Index)],
            Indices.Index(Index(unique: true, descending: true, segments: ["A"]), Context()));
    }

    [Fact]
    public void An_expression_index_computes_the_catalogs_own_expression_verbatim()
    {
        // RDB$EXPRESSION_SOURCE is stored with its parentheses, as written — no parenthesis is added
        // around it, the same verbatim rule a computed column goes by.
        Assert.Equal([In("08_INDICES/LC_IX_EXPR.sql", "CREATE INDEX LC_IX_EXPR ON LC_PARENT COMPUTED BY (UPPER(NAME))", Phase.Index)],
            Indices.Index(Index("LC_IX_EXPR", "LC_PARENT", expression: "(UPPER(NAME))"), Context()));
        // As written includes the case and the blanks: nothing is re-spelled.
        Assert.Equal([In("08_INDICES/LC_IX_EXPR.sql", "CREATE INDEX LC_IX_EXPR ON LC_PARENT COMPUTED BY ( upper (NAME) )", Phase.Index)],
            Indices.Index(Index("LC_IX_EXPR", "LC_PARENT", expression: "( upper (NAME) )"), Context()));
    }

    [Fact]
    public void A_partial_index_carries_its_condition()
    {
        // Firebird 5's RDB$CONDITION_SOURCE, verbatim after our own WHERE.
        Assert.Equal([In("08_INDICES/LC_IX_PARTIAL.sql", "CREATE INDEX LC_IX_PARTIAL ON LC_PARENT (AMOUNT) WHERE AMOUNT > 100", Phase.Index)],
            Indices.Index(Index("LC_IX_PARTIAL", "LC_PARENT", segments: ["AMOUNT"], condition: "AMOUNT > 100"), Context()));
    }

    [Fact]
    public void Uniqueness_expression_and_condition_combine_in_the_grammars_order()
    {
        Assert.Equal([In("08_INDICES/LC_IX_UP.sql",
            "CREATE UNIQUE INDEX LC_IX_UP ON LC_PARENT COMPUTED BY (LOWER(CODE)) WHERE CODE IS NOT NULL", Phase.Index)],
            Indices.Index(Index("LC_IX_UP", "LC_PARENT", unique: true, expression: "(LOWER(CODE))",
                condition: "CODE IS NOT NULL"), Context()));
    }

    // ---- what cannot be spelled ----

    [Fact]
    public void An_index_over_no_columns_and_no_expression_fails_naming_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Indices.Index(Index(segments: []), Context()));
        Assert.Equal("index IX_T of table T is over no columns and no expression", error.Message);
    }

    [Fact]
    public void A_condition_that_carries_its_own_where_is_emitted_verbatim()
    {
        // Live (Firebird 5.0.3): RDB$CONDITION_SOURCE of a partial index is the whole WHERE clause —
        // it is written as it is, and no keyword is doubled. A source the engine kept without its
        // keyword still gets ours, and WHEREHOUSE is a column, not a clause.
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T (A) WHERE A > 0", Phase.Index)],
            Indices.Index(Index(segments: ["A"], condition: "WHERE A > 0"), Context()));
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T (A) where A IS NOT NULL", Phase.Index)],
            Indices.Index(Index(segments: ["A"], condition: "where A IS NOT NULL"), Context()));
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T (A) WHERE WHEREHOUSE > 0", Phase.Index)],
            Indices.Index(Index(segments: ["A"], condition: "WHEREHOUSE > 0"), Context()));
    }

    [Fact]
    public void An_expression_and_a_condition_that_carry_carriage_returns_are_written_with_line_feeds()
    {
        // Production keeps \r\n in RDB$EXPRESSION_SOURCE and RDB$CONDITION_SOURCE when the declaration
        // was written on Windows: the clause is the catalog's own text, but its line breaks are made
        // ours (Source.Verbatim) — the script's bytes carry \n only, or a dump would never equal its
        // re-dump. The WHERE the condition carries is told of the folded text, as of any stored one.
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T COMPUTED BY (UPPER\n(NAME))", Phase.Index)],
            Indices.Index(Index(expression: "(UPPER\r\n(NAME))"), Context()));
        Assert.Equal([In(Path, "CREATE INDEX IX_T ON T (A) WHERE A >\n  0", Phase.Index)],
            Indices.Index(Index(segments: ["A"], condition: "WHERE A >\r\n  0"), Context()));
    }

    // ---- the state and the comment ----

    [Fact]
    public void An_inactive_index_is_created_and_then_altered_inactive()
    {
        // Two artifacts: the create applies first, the alter then switches it off — the operational
        // point of an inactive index.
        Assert.Equal(
        [
            In(Path, "CREATE INDEX IX_T ON T (A)", Phase.Index),
            In(Path, "ALTER INDEX IX_T INACTIVE", Phase.IndexState),
        ], Indices.Index(Index(active: false, segments: ["A"]), Context()));
    }

    [Fact]
    public void A_comment_comes_after_the_create_and_before_the_inactive_alter()
    {
        // The index must exist before a comment names it, and the alter is the last word of the file.
        Assert.Equal(
        [
            In(Path, "CREATE INDEX IX_T ON T (A)", Phase.Index),
            In(Path, "COMMENT ON INDEX IX_T IS 'it''s a slow one'", Phase.Comment),
            In(Path, "ALTER INDEX IX_T INACTIVE", Phase.IndexState),
        ], Indices.Index(Index(active: false, segments: ["A"], description: "it's a slow one"), Context()));
        Assert.Equal(
        [
            In(Path, "CREATE INDEX IX_T ON T (A)", Phase.Index),
            In(Path, "COMMENT ON INDEX IX_T IS 'lookup by name'", Phase.Comment),
        ], Indices.Index(Index(segments: ["A"], description: "lookup by name"), Context()));
    }

    // ---- names ----

    [Fact]
    public void Names_are_quoted_where_firebird_needs_it()
    {
        Assert.Equal([In("08_INDICES/user.sql", "CREATE INDEX \"user\" ON \"MiXeD Case\" (\"select\")", Phase.Index)],
            Indices.Index(Index("user", "MiXeD Case", segments: ["select"]), Context()));
        Assert.Equal([In("08_INDICES/IX_P.sql",
            "CREATE UNIQUE INDEX IX_P ON P (\"Piggy.Bank\") WHERE \"user\" IS NOT NULL", Phase.Index)],
            Indices.Index(Index("IX_P", "P", unique: true, segments: ["Piggy.Bank"], condition: "\"user\" IS NOT NULL"), Context()));
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_index_is_one_unterminated_non_psql_statement_in_the_indices_file()
    {
        var ctx = Context();
        IReadOnlyList<Artifact> artifacts =
        [
            .. Indices.Index(Index("IX_A", segments: ["A"], description: "d"), ctx),
            .. Indices.Index(Index("IX_B", unique: true, descending: true, segments: ["B"]), ctx),
            .. Indices.Index(Index("IX_C", expression: "(UPPER(A))"), ctx),
            .. Indices.Index(Index("IX_D", segments: ["D"], condition: "D > 0"), ctx),
            .. Indices.Index(Index("IX_E", active: false, segments: ["E"]), ctx),
        ];
        Assert.All(artifacts, a =>
        {
            Assert.False(a.Psql);
            Assert.DoesNotContain(";", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.StartsWith("08_INDICES/", a.Path);
        });
        Assert.Equal(
        [
            "CREATE INDEX IX_A ON T (A)",
            "COMMENT ON INDEX IX_A IS 'd'",
            "CREATE UNIQUE DESCENDING INDEX IX_B ON T (B)",
            "CREATE INDEX IX_C ON T COMPUTED BY (UPPER(A))",
            "CREATE INDEX IX_D ON T (D) WHERE D > 0",
            "CREATE INDEX IX_E ON T (E)",
            "ALTER INDEX IX_E INACTIVE",
        ], artifacts.Select(a => a.Sql));
        Assert.Equal(
        [
            Phase.Index, Phase.Comment,
            Phase.Index,
            Phase.Index,
            Phase.Index,
            Phase.Index, Phase.IndexState,
        ], artifacts.Select(a => a.Phase));
    }
}
