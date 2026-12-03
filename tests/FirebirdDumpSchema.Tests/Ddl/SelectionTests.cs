namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Selection"/> — the command line's names resolved against the walk, and
/// <see cref="CategoryAliases"/>, the <c>--type</c> table. Matching is ordinal-ignore-case over the
/// trimmed name: Firebird folds unquoted identifiers to upper case, so ACCOUNT, Account and account
/// are one name, and without a type a name that exists in several categories yields several matches
/// — by design. The matches come back in the walk's order, the categories canonical and the names
/// ordinal within one (<see cref="Categories.Of"/> sorted them already — no re-sort), one entry
/// however many spellings named it; what no entry answers comes back missing, spelled as it was
/// given. Ported from 1.x's test_selection.py.
/// </summary>
public class SelectionTests : IDisposable
{
    // The several-categories info line goes through the Log; the scope puts it back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public SelectionTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // The Python fake's schema: two tables spelled ACCOUNT and Account, a procedure spelled both
    // ways, an index. What 1.x's fake also held — the system table RDB$X and the enforcer index
    // RDB$PRIMARY1 — never reaches a C# snapshot: the reader's queries leave system objects and
    // enforcers out, so here they are simply names that answer nothing of the walk.
    static readonly CatalogSnapshot Snapshot = CatalogSnapshot.Empty with
    {
        DatabaseInfo = new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
        Tables =
        [
            new TableRecord("ACCOUNT", TableRecord.Persistent, null, null, "SYSDBA", null, 0, []),
            new TableRecord("Account", TableRecord.Persistent, null, null, "SYSDBA", null, 0, []),
        ],
        Indices = [new IndexRecord("IX_ACC", "ACCOUNT", false, false, true, ["ID"], null, null, null, 0)],
        Procedures =
        [
            new ProcedureRecord("ACCOUNT", "BEGIN END", null, null, null, 1, [], [], "SYSDBA", null, 0),
            new ProcedureRecord("CALC", "BEGIN END", null, null, null, 1, [], [], "SYSDBA", null, 0),
        ],
    };

    static Selection Resolve(IReadOnlyList<string> names, CategoryKey? type = null) =>
        Selection.Resolve(Snapshot, names, type);

    static List<(CategoryKey Key, string Name)> Pairs(Selection selection) =>
        selection.Matches.Select(entry => (entry.Key, entry.Name)).ToList();

    // ---- the resolution ----

    [Fact]
    public void A_name_matches_every_category_that_holds_it_in_the_walks_order()
    {
        var selection = Resolve(["account"]);

        Assert.Equal(
        [
            (CategoryKey.Table, "ACCOUNT"),
            (CategoryKey.Table, "Account"),
            (CategoryKey.Procedure, "ACCOUNT"),
        ], Pairs(selection));
        Assert.Empty(selection.Missing);
        Assert.Equal("[INFO] \"account\" matched several categories: procedure, table\n", stderr.ToString());
    }

    [Fact]
    public void A_type_narrows_the_matches_to_its_category()
    {
        var selection = Resolve(["ACCOUNT"], CategoryKey.Procedure);

        Assert.Equal([(CategoryKey.Procedure, "ACCOUNT")], Pairs(selection));
        Assert.Empty(selection.Missing);
        Assert.Equal("", stderr.ToString()); // one category — no several-categories line
    }

    [Fact]
    public void Names_no_object_answers_come_back_missing_as_they_were_given()
    {
        var selection = Resolve(["NOPE", "RDB$X", "RDB$PRIMARY1", "calc"]);

        Assert.Equal(["NOPE", "RDB$X", "RDB$PRIMARY1"], selection.Missing); // the spellings given
        Assert.Equal([(CategoryKey.Procedure, "CALC")], Pairs(selection));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Repeats_collapse_and_the_matches_keep_the_walks_order()
    {
        var selection = Resolve(["CALC", "IX_ACC", "calc"]);

        // The walk's order — index before procedure — whatever order the names came in, and one
        // entry for CALC however it was spelled.
        Assert.Equal([(CategoryKey.Index, "IX_ACC"), (CategoryKey.Procedure, "CALC")], Pairs(selection));
        Assert.Empty(selection.Missing);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_several_categories_line_logs_once_per_name()
    {
        var selection = Resolve(["ACCOUNT", "account", " ACCOUNT "]);

        Assert.Equal(
        [
            (CategoryKey.Table, "ACCOUNT"),
            (CategoryKey.Table, "Account"),
            (CategoryKey.Procedure, "ACCOUNT"),
        ], Pairs(selection));
        Assert.Empty(selection.Missing);
        // Once, over the first spelling, trimmed — the repeats resolve to entries already collected.
        Assert.Equal("[INFO] \"ACCOUNT\" matched several categories: procedure, table\n", stderr.ToString());
    }

    [Fact]
    public void The_several_categories_lines_come_in_the_order_the_names_were_given()
    {
        // Several distinct names, each of several categories: the lines follow the command line's
        // order, not the walk's (procedure ACCOUNT precedes table DETAIL there).
        var snapshot = CatalogSnapshot.Empty with
        {
            Tables =
            [
                new TableRecord("ACCOUNT", TableRecord.Persistent, null, null, "SYSDBA", null, 0, []),
                new TableRecord("DETAIL", TableRecord.Persistent, null, null, "SYSDBA", null, 0, []),
            ],
            Procedures =
            [
                new ProcedureRecord("ACCOUNT", "BEGIN END", null, null, null, 1, [], [], "SYSDBA", null, 0),
                new ProcedureRecord("DETAIL", "BEGIN END", null, null, null, 1, [], [], "SYSDBA", null, 0),
            ],
        };

        var selection = Selection.Resolve(snapshot, ["ACCOUNT", "DETAIL"], null);

        Assert.Equal(
        [
            (CategoryKey.Table, "ACCOUNT"),
            (CategoryKey.Table, "DETAIL"),
            (CategoryKey.Procedure, "ACCOUNT"),
            (CategoryKey.Procedure, "DETAIL"),
        ], Pairs(selection));
        Assert.Empty(selection.Missing);
        Assert.Equal(
            "[INFO] \"ACCOUNT\" matched several categories: procedure, table\n"
            + "[INFO] \"DETAIL\" matched several categories: procedure, table\n",
            stderr.ToString());
    }

    [Fact]
    public void A_name_is_trimmed_before_it_is_matched()
    {
        var selection = Resolve(["  calc  "]);

        Assert.Equal([(CategoryKey.Procedure, "CALC")], Pairs(selection));
        Assert.Empty(selection.Missing);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_blank_name_matches_nothing_and_is_missing_as_given()
    {
        var selection = Resolve(["", "   "]);

        Assert.Empty(selection.Matches);
        Assert.Equal(["", "   "], selection.Missing);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_missing_name_keeps_the_case_it_was_given_in()
    {
        // Matched case-insensitively, reported as given: the spelling is the command line's.
        var selection = Resolve(["nope"]);

        Assert.Empty(selection.Matches);
        Assert.Equal(["nope"], selection.Missing);
        Assert.Equal("", stderr.ToString());
    }

    // ---- the --type table ----

    [Theory]
    [InlineData("role", CategoryKey.Role)]
    [InlineData("collation", CategoryKey.Collation)]
    [InlineData("external-function", CategoryKey.ExternalFunction)]
    [InlineData("external_function", CategoryKey.ExternalFunction)]
    [InlineData("udf", CategoryKey.ExternalFunction)]
    [InlineData("generator", CategoryKey.Generator)]
    [InlineData("sequence", CategoryKey.Generator)]
    [InlineData("exception", CategoryKey.Exception)]
    [InlineData("domain", CategoryKey.Domain)]
    [InlineData("table", CategoryKey.Table)]
    [InlineData("index", CategoryKey.Index)]
    [InlineData("function", CategoryKey.Function)]
    [InlineData("view", CategoryKey.View)]
    [InlineData("procedure", CategoryKey.Procedure)]
    [InlineData("proc", CategoryKey.Procedure)]
    [InlineData("package", CategoryKey.Package)]
    [InlineData("trigger", CategoryKey.Trigger)]
    public void An_alias_parses_to_its_category(string alias, CategoryKey key)
    {
        Assert.True(CategoryAliases.TryParse(alias, out var parsed));
        Assert.Equal(key, parsed);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("PROC")] // the table is exact: a case-changed alias is no alias, the parser refuses it first
    [InlineData("TABLE")]
    [InlineData("")]
    public void No_other_spelling_parses(string alias) =>
        Assert.False(CategoryAliases.TryParse(alias, out _));

    [Fact]
    public void Names_are_every_accepted_string_sorted_ordinally()
    {
        // Ordinal, not a culture's: external-function stands before external_function, proc before
        // procedure — the order the usage and a refusal list them in.
        Assert.Equal(
        [
            "collation", "domain", "exception", "external-function", "external_function", "function", "generator",
            "index", "package", "proc", "procedure", "role", "sequence", "table", "trigger", "udf", "view",
        ], CategoryAliases.Names);
        Assert.Equal(CategoryAliases.Names.OrderBy(name => name, StringComparer.Ordinal).ToArray(), CategoryAliases.Names);
    }
}
