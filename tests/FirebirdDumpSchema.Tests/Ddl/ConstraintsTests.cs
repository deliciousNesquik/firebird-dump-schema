namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Constraints.Constraint"/> — a table constraint's <c>ALTER TABLE … ADD CONSTRAINT</c> from a
/// <see cref="ConstraintRecord"/> and a <see cref="DdlContext"/>: one artifact per constraint, in the
/// constraint's table's file, at the phase its kind applies at — keys, then checks, then foreign keys in
/// the single script's order. A check's clause is the catalog's own text and a foreign key's rules are
/// written canonically always; the strings here are the canonical output of the product (ADR-0002), so
/// the round-trip of Task 24 meets exactly these.
/// </summary>
public class ConstraintsTests
{
    // -- inputs --

    static DdlContext Context(Func<string, bool>? isKeyword = null) => new([], isKeyword ?? Keywords.IsKeyword, "SYSDBA");

    // A constraint as the catalog carries it, by the fields a statement is written from. NOT NULL is
    // made only by the mapping, and never reaches a generator — see the fail-loud test.
    static ConstraintRecord Constraint(string name = "PK_T", string table = "T", ConstraintKind kind = ConstraintKind.PrimaryKey,
        IReadOnlyList<string>? segments = null, string? partnerTable = null, string? partnerConstraint = null,
        IReadOnlyList<string>? partnerSegments = null, string? updateRule = null, string? deleteRule = null,
        string? checkSource = null) =>
        new(table, name, kind, segments ?? [], null, partnerTable, partnerConstraint, partnerSegments, null,
            updateRule, deleteRule, checkSource, false, false);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    // A constraint has no file of its own: it alters its table, and lands in the table's file.
    const string Path = "07_TABLES/T.sql";

    // ---- the keys ----

    [Fact]
    public void A_primary_key_is_one_alter_of_its_table_at_the_key_phase()
    {
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT PK_T PRIMARY KEY (A, B)", Phase.Key)],
            Constraints.Constraint(Constraint(segments: ["A", "B"]), Context()));
    }

    [Fact]
    public void An_engine_named_constraint_is_written_unnamed()
    {
        // A constraint the declaration left unnamed carries the engine's INTEG_<n> — the numbering the
        // fresh database's own generated rows (a NOT NULL column's among them) will take first, so
        // writing the name collides on apply. No declaration named it, and the alter writes none: the
        // engine names the applied constraint as it likes, which the next dump spells the same way.
        Assert.Equal([In(Path, "ALTER TABLE T ADD PRIMARY KEY (ID)", Phase.Key)],
            Constraints.Constraint(Constraint("INTEG_1", segments: ["ID"]), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD UNIQUE (CODE)", Phase.Key)],
            Constraints.Constraint(Constraint("INTEG_17", kind: ConstraintKind.Unique, segments: ["CODE"]), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD CHECK (VALUE > 0)", Phase.Check)],
            Constraints.Constraint(Constraint("INTEG_4", kind: ConstraintKind.Check, checkSource: "CHECK (VALUE > 0)"), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD FOREIGN KEY (V) REFERENCES P (ID) ON DELETE CASCADE ON UPDATE NO ACTION", Phase.ForeignKey)],
            Constraints.Constraint(Constraint("INTEG_9", kind: ConstraintKind.ForeignKey, segments: ["V"], partnerTable: "P",
                partnerConstraint: "PK_P", partnerSegments: ["ID"], deleteRule: "CASCADE"), Context()));
    }

    [Fact]
    public void A_declared_name_the_engine_s_pattern_shares_is_still_written()
    {
        // A name that does not match the engine's INTEG_<n> is a declaration's, whatever else it says.
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT INTEGRAL PRIMARY KEY (ID)", Phase.Key)],
            Constraints.Constraint(Constraint("INTEGRAL", segments: ["ID"]), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT INTEG_ PRIMARY KEY (ID)", Phase.Key)],
            Constraints.Constraint(Constraint("INTEG_", segments: ["ID"]), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT INTEG_X1 PRIMARY KEY (ID)", Phase.Key)],
            Constraints.Constraint(Constraint("INTEG_X1", segments: ["ID"]), Context()));
        // The comparison is Ordinal: the engine's prefix spelled in another case — a declared
        // "integ_17", quoted for its small letters — is no engine naming, where an IgnoreCase test
        // would take it for the numbering and drop the name.
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT \"integ_17\" PRIMARY KEY (ID)", Phase.Key)],
            Constraints.Constraint(Constraint("integ_17", segments: ["ID"]), Context()));
    }

    [Fact]
    public void A_unique_constraint_is_one_alter_at_the_key_phase_too()
    {
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT UQ_T UNIQUE (CODE, PARENT_NAME)", Phase.Key)],
            Constraints.Constraint(Constraint("UQ_T", kind: ConstraintKind.Unique, segments: ["CODE", "PARENT_NAME"]), Context()));
    }

    // ---- the check ----

    [Fact]
    public void The_check_is_the_catalogs_own_clause_keyword_and_all_verbatim()
    {
        // RDB$CHECK_CONSTRAINTS's trigger source is stored from the CHECK keyword to the closing
        // parenthesis (Task 15's live read): the clause is written as it is, no keyword or parenthesis
        // added, the quotes inside exactly as the engine kept them.
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT CK_T CHECK (VALUE IN ('it''s', 'a,b'))", Phase.Check)],
            Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check, checkSource: "CHECK (VALUE IN ('it''s', 'a,b'))"), Context()));
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT CK_T check (VALUE > 0)", Phase.Check)],
            Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check, checkSource: "check (VALUE > 0)"), Context()));
    }

    [Fact]
    public void A_check_that_carries_carriage_returns_is_written_with_line_feeds()
    {
        // Production keeps \r\n in the check's trigger source when the declaration was written on
        // Windows: the clause is the catalog's own text, but its line breaks are made ours
        // (Source.Verbatim) — the script's bytes carry \n only, or a dump would never equal its re-dump.
        Assert.Equal([In(Path, "ALTER TABLE T ADD CONSTRAINT CK_T CHECK (VALUE >\n  0)", Phase.Check)],
            Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check, checkSource: "CHECK (VALUE >\r\n  0)"), Context()));
    }

    [Theory]
    [InlineData("VALUE > 0")]
    [InlineData("CHECKED (VALUE > 0)")]
    [InlineData("CONSTRAINT C CHECK (VALUE > 0)")]
    public void A_check_source_that_does_not_start_with_the_check_keyword_fails_naming_the_constraint(string source)
    {
        // As for a domain: the engine stores a check from its keyword, so anything else is a broken
        // catalog — never a fragment to write and never one to mend with a keyword of our own.
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check, checkSource: source), Context()));
        Assert.Equal($"constraint CK_T of table T has a check source that does not start with the CHECK keyword: \"{source}\"", error.Message);
    }

    [Fact]
    public void A_check_without_a_source_fails_naming_the_constraint()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check), Context()));
        Assert.Equal("constraint CK_T of table T has no check source, and no CHECK is spelled from nothing", error.Message);
    }

    // ---- the foreign key ----

    [Fact]
    public void A_foreign_key_carries_its_partner_and_both_rules_in_canonical_form()
    {
        Assert.Equal([In("07_TABLES/CHILD.sql",
            "ALTER TABLE CHILD ADD CONSTRAINT FK_CHILD FOREIGN KEY (PARENT_CODE, PARENT_NAME) REFERENCES PARENT (ID, CODE)"
            + " ON DELETE CASCADE ON UPDATE SET NULL", Phase.ForeignKey)],
            Constraints.Constraint(Constraint("FK_CHILD", "CHILD", ConstraintKind.ForeignKey,
                ["PARENT_CODE", "PARENT_NAME"], "PARENT", "PK_PARENT", ["ID", "CODE"],
                updateRule: "SET NULL", deleteRule: "CASCADE"), Context()));
    }

    [Fact]
    public void A_foreign_key_without_rules_says_no_action_for_both()
    {
        // The rules are written always, in canonical form: a rule the declaration left out is NO ACTION,
        // and saying so is what the statement applies.
        Assert.Equal([In("07_TABLES/CHILD.sql",
            "ALTER TABLE CHILD ADD CONSTRAINT FK_CHILD FOREIGN KEY (ID) REFERENCES PARENT (ID)"
            + " ON DELETE NO ACTION ON UPDATE NO ACTION", Phase.ForeignKey)],
            Constraints.Constraint(Constraint("FK_CHILD", "CHILD", ConstraintKind.ForeignKey,
                ["ID"], "PARENT", "PK_PARENT", ["ID"]), Context()));
    }

    [Fact]
    public void A_restrict_rule_is_no_action()
    {
        // Live (Firebird 5): the engine stores RESTRICT where a declaration named no rule. RESTRICT and
        // NO ACTION are the same thing to the engine; the canonical spelling is NO ACTION, so the
        // round-trip applies what a fresh catalog will read back either way.
        Assert.Equal([In("07_TABLES/CHILD.sql",
            "ALTER TABLE CHILD ADD CONSTRAINT FK_CHILD FOREIGN KEY (ID) REFERENCES PARENT (ID)"
            + " ON DELETE NO ACTION ON UPDATE CASCADE", Phase.ForeignKey)],
            Constraints.Constraint(Constraint("FK_CHILD", "CHILD", ConstraintKind.ForeignKey,
                ["ID"], "PARENT", "PK_PARENT", ["ID"], updateRule: "CASCADE", deleteRule: "RESTRICT"), Context()));
    }

    [Theory]
    [InlineData("NO ACTION", "NO ACTION")]
    [InlineData("cascade", "CASCADE")]
    [InlineData("set null", "SET NULL")]
    [InlineData("SET DEFAULT", "SET DEFAULT")]
    [InlineData(" CASCADE ", "CASCADE")]
    public void A_rule_is_written_in_its_canonical_spelling_whatever_the_catalog_kept(string kept, string sql)
    {
        Assert.Equal([In("07_TABLES/CHILD.sql",
            $"ALTER TABLE CHILD ADD CONSTRAINT FK_CHILD FOREIGN KEY (ID) REFERENCES PARENT (ID) ON DELETE {sql} ON UPDATE NO ACTION",
            Phase.ForeignKey)],
            Constraints.Constraint(Constraint("FK_CHILD", "CHILD", ConstraintKind.ForeignKey,
                ["ID"], "PARENT", "PK_PARENT", ["ID"], deleteRule: kept), Context()));
    }

    [Theory]
    [InlineData("delete", "NO WAY")]
    [InlineData("update", "MAYBE")]
    public void A_rule_no_referential_action_spells_fails_naming_the_constraint_and_the_clause(string clause, string rule)
    {
        var constraint = Constraint("FK_CHILD", "CHILD", ConstraintKind.ForeignKey,
            ["ID"], "PARENT", "PK_PARENT", ["ID"], deleteRule: clause == "delete" ? rule : null, updateRule: clause == "update" ? rule : null);
        var error = Assert.Throws<InvalidOperationException>(() => Constraints.Constraint(constraint, Context()));
        Assert.Equal($"constraint FK_CHILD of table CHILD has a {clause} rule \"{rule}\" that no referential action spells", error.Message);
    }

    [Fact]
    public void A_foreign_key_without_a_partner_the_snapshot_has_fails_naming_the_constraint()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("FK_X", "T", ConstraintKind.ForeignKey, ["A"]), Context()));
        Assert.Equal("constraint FK_X of table T has no partner constraint the snapshot has, and no REFERENCES names nothing", error.Message);
    }

    [Fact]
    public void A_foreign_key_over_no_columns_of_either_side_fails_naming_the_constraint()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("FK_X", "T", ConstraintKind.ForeignKey, [], "P", "PK_P", ["A"]), Context()));
        Assert.Equal("constraint FK_X of table T is over no columns", error.Message);

        var partner = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("FK_X", "T", ConstraintKind.ForeignKey, ["A"], "P", "PK_P", []), Context()));
        Assert.Equal("constraint FK_X of table T references P over no columns", partner.Message);
    }

    // ---- what is never a statement ----

    [Fact]
    public void A_not_null_constraint_fails_loud_for_it_is_the_columns_definition()
    {
        // The mapping makes one NOT NULL row per column that has the flag; the column carries NOT NULL
        // in its definition (Tables). A row here means a piece got wired twice: a bug, named.
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("X", "T", ConstraintKind.NotNull, ["X"]), Context()));
        Assert.Equal("constraint X of table T is a NOT NULL constraint, which is the column's definition and no alter of its own", error.Message);
    }

    [Fact]
    public void A_key_over_no_columns_fails_naming_the_constraint()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("PK_T", segments: []), Context()));
        Assert.Equal("constraint PK_T of table T is over no columns", error.Message);

        var unique = Assert.Throws<InvalidOperationException>(() =>
            Constraints.Constraint(Constraint("UQ_T", kind: ConstraintKind.Unique, segments: []), Context()));
        Assert.Equal("constraint UQ_T of table T is over no columns", unique.Message);
    }

    // ---- names ----

    [Fact]
    public void Names_are_quoted_where_firebird_needs_it()
    {
        // A keyword of a name and a column no plain declaration spells: quoted like any identifier.
        Assert.Equal([In("07_TABLES/MiXeD Case.sql",
            "ALTER TABLE \"MiXeD Case\" ADD CONSTRAINT \"USER\" PRIMARY KEY (\"select\")", Phase.Key)],
            Constraints.Constraint(Constraint("USER", "MiXeD Case", ConstraintKind.PrimaryKey, ["select"]), Context()));
        Assert.Equal([In("07_TABLES/ORDERS.sql",
            "ALTER TABLE ORDERS ADD CONSTRAINT FK_O FOREIGN KEY (\"Piggy.Bank\") REFERENCES P (\"user\")"
            + " ON DELETE NO ACTION ON UPDATE NO ACTION", Phase.ForeignKey)],
            Constraints.Constraint(Constraint("FK_O", "ORDERS", ConstraintKind.ForeignKey,
                ["Piggy.Bank"], "P", "PK_P", ["user"]), Context()));
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_constraint_is_one_unterminated_non_psql_statement_in_its_tables_file()
    {
        var ctx = Context();
        IReadOnlyList<Artifact> artifacts =
        [
            .. Constraints.Constraint(Constraint(segments: ["A"]), ctx),
            .. Constraints.Constraint(Constraint("UQ_T", kind: ConstraintKind.Unique, segments: ["B"]), ctx),
            .. Constraints.Constraint(Constraint("CK_T", kind: ConstraintKind.Check, checkSource: "CHECK (A > 0)"), ctx),
            .. Constraints.Constraint(Constraint("FK_T", "T", ConstraintKind.ForeignKey, ["A"], "P", "PK_P", ["B"],
                updateRule: "CASCADE", deleteRule: "SET NULL"), ctx),
        ];
        Assert.All(artifacts, a =>
        {
            Assert.False(a.Psql);
            Assert.DoesNotContain(";", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.StartsWith("07_TABLES/", a.Path);
        });
        Assert.Equal(
        [
            "ALTER TABLE T ADD CONSTRAINT PK_T PRIMARY KEY (A)",
            "ALTER TABLE T ADD CONSTRAINT UQ_T UNIQUE (B)",
            "ALTER TABLE T ADD CONSTRAINT CK_T CHECK (A > 0)",
            "ALTER TABLE T ADD CONSTRAINT FK_T FOREIGN KEY (A) REFERENCES P (B) ON DELETE SET NULL ON UPDATE CASCADE",
        ], artifacts.Select(a => a.Sql));
        Assert.Equal([Phase.Key, Phase.Key, Phase.Check, Phase.ForeignKey], artifacts.Select(a => a.Phase));
    }
}
