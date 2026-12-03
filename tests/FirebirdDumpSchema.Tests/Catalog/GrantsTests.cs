namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The grants layer over raw <see cref="PrivilegeRow"/>s: <see cref="GrantIndex"/> buckets them by
/// subject namespace and records what was handed out; <see cref="GrantRenderer"/> writes GRANT
/// statements grouped per grantee, in a fixed order, leaving out the owner's implicit rights and the
/// role memberships the engine wrote itself. The first eleven tests are the Python tool's
/// <c>test_grants.py</c>, case for case and statement for statement; the rest pin what it left
/// unreached — the tables it only samples, and the codes that could not be read.
/// </summary>
public class GrantsTests : IDisposable
{
    // Every warning a test provokes lands in this writer, never on the console; the scope puts the Log back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public GrantsTests()
    {
        Log.SetWriter(stderr);
        // The warnings of these tests pass at the normal level; a level another test left behind must not silence them.
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // One row of RDB$USER_PRIVILEGES as the spec's FPriv builds it: a user, on a relation, granted by SYSDBA.
    static PrivilegeRow Priv(string user, char priv, string subject, int? subjectType = 0, int? userType = 8,
        string? field = null, bool grant = false, string? grantor = "SYSDBA") =>
        new(user, priv, subject, subjectType, userType, field, grant, grantor);

    // -- the behavioral spec, case for case --

    [Fact]
    public void Table_grants_are_grouped_and_ordered()
    {
        var privs = new[]
        {
            Priv("U1", 'I', "T"), Priv("U1", 'S', "T"),
            Priv("R1", 'U', "T", userType: 13, field: "B"), Priv("R1", 'U', "T", userType: 13, field: "A"),
            Priv("PUBLIC", 'S', "T"),
            Priv("SYSDBA", 'S', "T"), Priv("SYSDBA", 'D', "T"), // the owner: implicit, dropped
        };
        Assert.Equal(
        [
            "GRANT SELECT ON T TO PUBLIC",
            "GRANT SELECT, INSERT ON T TO USER U1",
            "GRANT UPDATE (A, B) ON T TO ROLE R1",
        ], GrantRenderer.RenderGrants(privs, "relation", "T", owner: "SYSDBA"));
    }

    [Fact]
    public void Owner_filter_is_per_object_and_granted_by_names_a_foreign_grantor()
    {
        var privs = new[] { Priv("SYSDBA", 'S', "T") };
        Assert.Equal(["GRANT SELECT ON T TO USER SYSDBA GRANTED BY SYSDBA"],
            GrantRenderer.RenderGrants(privs, "relation", "T", owner: "OTHER"));
        Assert.Empty(GrantRenderer.RenderGrants(privs, "relation", "T", owner: "SYSDBA"));
        Assert.Equal(["GRANT SELECT ON T TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'S', "T", grantor: "APP")], "relation", "T", owner: "APP"));
        Assert.Equal(["GRANT SELECT ON T TO USER U GRANTED BY \"dba\""],
            GrantRenderer.RenderGrants([Priv("U", 'S', "T", grantor: "dba")], "relation", "T", owner: "APP"));
        // Different grantors never merge into one statement.
        Assert.Equal(["GRANT SELECT ON T TO USER U", "GRANT INSERT ON T TO USER U GRANTED BY B"],
            GrantRenderer.RenderGrants(
                [Priv("U", 'S', "T", grantor: "A"), Priv("U", 'I', "T", grantor: "B")], "relation", "T", owner: "A"));
    }

    [Fact]
    public void Column_and_table_level_update_collapse_to_table_level()
    {
        var privs = new[] { Priv("U", 'U', "T", field: "A"), Priv("U", 'U', "T") };
        Assert.Equal(["GRANT UPDATE ON T TO USER U"], GrantRenderer.RenderGrants(privs, "relation", "T"));
    }

    [Fact]
    public void Grant_option_splits_statements()
    {
        var privs = new[] { Priv("U", 'S', "T"), Priv("U", 'I', "T", grant: true) };
        Assert.Equal(
        [
            "GRANT SELECT ON T TO USER U",
            "GRANT INSERT ON T TO USER U WITH GRANT OPTION",
        ], GrantRenderer.RenderGrants(privs, "relation", "T"));
    }

    [Fact]
    public void Grantee_kinds_and_quoting()
    {
        var privs = new[]
        {
            Priv("P1", 'S', "T", userType: 5), Priv("TR", 'S', "T", userType: 2), Priv("V", 'S', "T", userType: 1),
            Priv("F", 'S', "T", userType: 15), Priv("PK", 'S', "T", userType: 18), Priv("bob", 'S', "T"),
            Priv("G", 'S', "T", userType: 12), Priv("X", 'S', "T", userType: 99),
        };
        Assert.Equal(
        [
            "GRANT SELECT ON T TO USER \"bob\"",
            "GRANT SELECT ON T TO GROUP G",
            "GRANT SELECT ON T TO VIEW V",
            "GRANT SELECT ON T TO TRIGGER TR",
            "GRANT SELECT ON T TO PROCEDURE P1",
            "GRANT SELECT ON T TO FUNCTION F",
            "GRANT SELECT ON T TO PACKAGE PK",
        ], GrantRenderer.RenderGrants(privs, "relation", "T"));
        Assert.Contains("unknown type 99", stderr.ToString());
        // The whole line, as a run prints it.
        Assert.Equal("[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n", stderr.ToString());
    }

    [Fact]
    public void Execute_and_usage_subjects()
    {
        Assert.Equal(["GRANT EXECUTE ON PROCEDURE P TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'X', "P", subjectType: 5)], "procedure", "P"));
        Assert.Equal(["GRANT EXECUTE ON FUNCTION F TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'X', "F", subjectType: 15)], "function", "F"));
        Assert.Equal(["GRANT EXECUTE ON PACKAGE K TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'X', "K", subjectType: 18)], "package", "K"));
        Assert.Equal(["GRANT USAGE ON SEQUENCE G1 TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'G', "G1", subjectType: 14)], "generator", "G1"));
        Assert.Equal(["GRANT USAGE ON EXCEPTION E1 TO USER U"],
            GrantRenderer.RenderGrants([Priv("U", 'G', "E1", subjectType: 7)], "exception", "E1"));
        // A privilege code that makes no sense for the namespace is ignored, not rendered wrongly.
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'S', "P", subjectType: 5)], "procedure", "P"));
    }

    [Fact]
    public void Role_membership_default_and_admin()
    {
        var privs = new[]
        {
            Priv("U1", 'M', "R", subjectType: 13),
            Priv("U2", 'M', "R", subjectType: 13, grant: true),
            Priv("U3", 'M', "R", subjectType: 13, field: "D"),
            Priv("R2", 'M', "R", subjectType: 13, userType: 13),
            Priv("SYSDBA", 'M', "R", subjectType: 13, grant: true), // the owner's implicit membership
            Priv("SYSDBA", 'M', "R", subjectType: 13, grant: true, field: "D"), // …but DEFAULT is configuration
        };
        Assert.Equal(
        [
            "GRANT DEFAULT R TO USER SYSDBA WITH ADMIN OPTION",
            "GRANT R TO USER U1",
            "GRANT R TO USER U2 WITH ADMIN OPTION",
            "GRANT DEFAULT R TO USER U3",
            "GRANT R TO ROLE R2",
        ], GrantRenderer.RenderGrants(privs, "role", "R", owner: "SYSDBA"));
    }

    [Fact]
    public void Membership_written_by_the_engine_is_not_dumped()
    {
        // A virgin database already holds RDB$ADMIN for SYSDBA and for its creator, with no grantor. Dumping
        // those made a dump of an empty database print two GRANT statements, and restoring them created
        // duplicates the next dump showed.
        var privs = new[]
        {
            Priv("SYSDBA", 'M', "RDB$ADMIN", subjectType: 13, grant: true, field: "D", grantor: null),
            Priv("BERDIN", 'M', "RDB$ADMIN", subjectType: 13, grant: true, field: "D", grantor: null),
            Priv("U1", 'M', "RDB$ADMIN", subjectType: 13, field: "D", grantor: "BERDIN"), // a real GRANT stays
        };
        Assert.Equal(["GRANT DEFAULT RDB$ADMIN TO USER U1"],
            GrantRenderer.RenderGrants(privs, "role", "RDB$ADMIN", owner: "BERDIN"));
    }

    [Fact]
    public void Grant_index_namespaces_and_consumption()
    {
        var idx = new GrantIndex(
        [
            Priv("U", 'S', "T", subjectType: 0), Priv("U", 'S', "V", subjectType: 1),
            Priv("U", 'X', "P", subjectType: 5), Priv("U", 'C', "SQL$TABLES", subjectType: 22),
            Priv("U", 'L', "DB", subjectType: 21), Priv("U", 'S', "WEIRD", subjectType: 9),
            Priv("U", 'S', "RDB$DATABASE", subjectType: 0),
        ]);
        Assert.Equal(["T"], idx.ForObject("relation", "T").Select(p => p.SubjectName));
        Assert.Equal(["V"], idx.ForObject("relation", "V").Select(p => p.SubjectName)); // views share the relation namespace
        Assert.Equal(["P"], idx.ForObject("procedure", "P").Select(p => p.SubjectName));
        Assert.Empty(idx.ForObject("relation", "NOPE"));
        Assert.Equal([22, 21], idx.Database.Select(p => p.SubjectType));
        Assert.Equal(["WEIRD"], idx.Unmapped.Select(p => p.SubjectName));
        Assert.Equal([("relation", "RDB$DATABASE")], idx.Unconsumed());
    }

    [Fact]
    public void Database_level_grants()
    {
        var (stmts, skipped) = GrantRenderer.RenderDatabaseGrants(
        [
            Priv("U", 'L', "X", subjectType: 22), Priv("U", 'C', "X", subjectType: 22),
            Priv("U", 'O', "X", subjectType: 24), Priv("U", 'L', "X", subjectType: 21),
            Priv("U", 'C', "X", subjectType: 31, grant: true), Priv("U", 'S', "X", subjectType: 22),
            Priv("U", 'C', "X", subjectType: 23, grantor: "ADMIN"), Priv("X", 'C', "X", subjectType: 22, userType: 77),
        ], owner: "SYSDBA");
        Assert.Equal(
        [
            "GRANT ALTER DATABASE TO USER U",
            "GRANT CREATE TABLE TO USER U",
            "GRANT ALTER ANY TABLE TO USER U",
            "GRANT CREATE VIEW TO USER U GRANTED BY ADMIN",
            "GRANT DROP ANY PROCEDURE TO USER U",
            "GRANT CREATE CHARACTER SET TO USER U WITH GRANT OPTION",
        ], stmts);
        Assert.Equal(2, skipped);
    }

    // -- what the spec only samples: the whole tables --

    [Theory]
    [InlineData(22, "TABLE")]
    [InlineData(23, "VIEW")]
    [InlineData(24, "PROCEDURE")]
    [InlineData(25, "FUNCTION")]
    [InlineData(26, "PACKAGE")]
    [InlineData(27, "SEQUENCE")]
    [InlineData(28, "DOMAIN")]
    [InlineData(29, "EXCEPTION")]
    [InlineData(30, "ROLE")]
    [InlineData(31, "CHARACTER SET")]
    [InlineData(32, "COLLATION")]
    [InlineData(33, "FILTER")]
    public void Every_DDL_privilege_renders_with_its_noun(int subjectType, string noun)
    {
        var (stmts, skipped) = GrantRenderer.RenderDatabaseGrants([Priv("U", 'C', "X", subjectType: subjectType)]);
        Assert.Equal([$"GRANT CREATE {noun} TO USER U"], stmts);
        Assert.Equal(0, skipped);
    }

    [Fact]
    public void DDL_verbs_and_database_verbs()
    {
        static string One(char code, int subjectType) =>
            GrantRenderer.RenderDatabaseGrants([Priv("U", code, "X", subjectType: subjectType)]).Stmts.Single();

        Assert.Equal("GRANT ALTER ANY TABLE TO USER U", One('L', 22));
        Assert.Equal("GRANT DROP ANY TABLE TO USER U", One('O', 22));
        Assert.Equal("GRANT CREATE DATABASE TO USER U", One('C', 21));
        Assert.Equal("GRANT ALTER DATABASE TO USER U", One('L', 21));
        Assert.Equal("GRANT DROP DATABASE TO USER U", One('O', 21));
    }

    [Theory]
    [InlineData(0, "relation")]
    [InlineData(1, "relation")]
    [InlineData(5, "procedure")]
    [InlineData(7, "exception")]
    [InlineData(13, "role")]
    [InlineData(14, "generator")]
    [InlineData(15, "function")]
    [InlineData(18, "package")]
    public void Every_subject_type_lands_in_the_namespace_of_its_category(int subjectType, string ns)
    {
        var idx = new GrantIndex([Priv("U", 'S', "X", subjectType: subjectType)]);
        Assert.Equal(["X"], idx.ForObject(ns, "X").Select(p => p.SubjectName));
        Assert.Empty(idx.Database);
        Assert.Empty(idx.Unmapped);
    }

    [Fact]
    public void The_DDL_subject_types_and_the_database_itself_belong_to_the_database()
    {
        var types = Enumerable.Range(21, 33 - 21 + 1); // the database and the twelve DDL types
        var idx = new GrantIndex(types.Select(t => Priv("U", 'C', "X", subjectType: t)));
        Assert.Equal(types, idx.Database.Select(p => p.SubjectType!.Value));
        Assert.Empty(idx.Unmapped);
        Assert.Empty(idx.Unconsumed());
    }

    [Fact]
    public void A_privilege_of_an_unknown_or_unreadable_subject_type_is_unmapped()
    {
        var idx = new GrantIndex(
        [
            Priv("U", 'S', "A", subjectType: 9), Priv("U", 'S', "B", subjectType: 34), Priv("U", 'S', "C", subjectType: null),
        ]);
        Assert.Equal(["A", "B", "C"], idx.Unmapped.Select(p => p.SubjectName));
        Assert.Empty(idx.Database);
        Assert.Empty(idx.Unconsumed());
    }

    // -- what the spec leaves open: order and the codes that could not be read --

    [Fact]
    public void Table_privileges_are_written_in_one_fixed_order()
    {
        var privs = new[]
        {
            Priv("U", 'R', "T"), Priv("U", 'D', "T"), Priv("U", 'U', "T"), Priv("U", 'I', "T"), Priv("U", 'S', "T"),
        };
        Assert.Equal(["GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON T TO USER U"],
            GrantRenderer.RenderGrants(privs, "relation", "T"));
    }

    [Fact]
    public void Column_privileges_list_their_columns_once_in_the_order_of_the_quoted_names()
    {
        var privs = new[]
        {
            Priv("U", 'S', "T", field: "C"), Priv("U", 'S', "T", field: "b"), Priv("U", 'S', "T", field: "A"), Priv("U", 'S', "T", field: "A"),
        };
        // The quote is part of what is sorted, ordinally: "b" starts with a quote character, which sorts first.
        Assert.Equal(["GRANT SELECT (\"b\", A, C) ON T TO USER U"], GrantRenderer.RenderGrants(privs, "relation", "T"));
    }

    [Fact]
    public void Grantees_of_one_kind_are_ordered_ordinally()
    {
        var privs = new[] { Priv("a", 'S', "T"), Priv("Z", 'S', "T"), Priv("B", 'S', "T") };
        // B before a: code point order, never the culture's letter order.
        Assert.Equal(
        [
            "GRANT SELECT ON T TO USER B",
            "GRANT SELECT ON T TO USER Z",
            "GRANT SELECT ON T TO USER \"a\"",
        ], GrantRenderer.RenderGrants(privs, "relation", "T"));
    }

    [Fact]
    public void Unconsumed_is_sorted_by_namespace_then_name_ordinally()
    {
        var idx = new GrantIndex([Priv("U", 'S', "a"), Priv("U", 'S', "B"), Priv("U", 'X', "P", subjectType: 5)]);
        var all = new[] { ("procedure", "P"), ("relation", "B"), ("relation", "a") };
        Assert.Equal(all, idx.Unconsumed());
        // Asking for an object that has no privileges consumes nothing that exists.
        Assert.Empty(idx.ForObject("relation", "NOPE"));
        Assert.Equal(all, idx.Unconsumed());
        Assert.Equal(["P"], idx.ForObject("procedure", "P").Select(p => p.SubjectName));
        Assert.Equal([("relation", "B"), ("relation", "a")], idx.Unconsumed());
    }

    [Fact]
    public void A_privilege_with_an_unreadable_grantee_type_is_not_dumped()
    {
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'S', "T", userType: null)], "relation", "T"));
        Assert.Equal("[WARNING] Privilege on T with an unreadable grantee type was not dumped\n", stderr.ToString());

        // Nothing to warn about here: the database-level grants count what they could not write.
        var (stmts, skipped) = GrantRenderer.RenderDatabaseGrants([Priv("U", 'C', "X", subjectType: 22, userType: null)]);
        Assert.Empty(stmts);
        Assert.Equal(1, skipped);
        Assert.Equal("[WARNING] Privilege on T with an unreadable grantee type was not dumped\n", stderr.ToString());
    }

    [Fact]
    public void A_privilege_code_that_makes_no_sense_for_the_namespace_is_ignored()
    {
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'S', "R", subjectType: 13)], "role", "R"));
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'G', "T")], "relation", "T"));
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'X', "G1", subjectType: 14)], "generator", "G1"));
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'X', "D", subjectType: 8)], "domain", "D"));
        Assert.Empty(GrantRenderer.RenderGrants([Priv("U", 'M', "R", subjectType: 13, grantor: "")], "role", "R")); // an empty grantor too
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public void A_database_privilege_whose_code_no_verb_knows_is_skipped()
    {
        var (stmts, skipped) = GrantRenderer.RenderDatabaseGrants(
        [
            Priv("U", 'S', "X", subjectType: 21), Priv("U", 'X', "X", subjectType: 22), Priv("U", 'M', "X", subjectType: 21),
        ]);
        Assert.Empty(stmts);
        Assert.Equal(3, skipped);
    }

    [Fact]
    public void A_skip_collector_records_one_entry_per_row_not_dumped()
    {
        // The run's skip channel: the rows the catalog has and the output lacks, one Skip each, the
        // warning's own text as the Why — the warnings keep their pinned texts above.
        var skips = new List<Skip>();
        Assert.Empty(GrantRenderer.RenderGrants(
            [Priv("U", 'S', "T", userType: null), Priv("X", 'S', "T", userType: 99)], "relation", "T", skips: skips));
        Assert.Equal(
        [
            new Skip("privilege on T", "the grantee type could not be read"),
            new Skip("privilege on T", "grantee \"X\" of unknown type 99"),
        ], skips);
    }

    [Fact]
    public void Without_a_collector_the_unwritable_rows_cost_only_their_warnings()
    {
        // The signature's default: a caller that asks for no record gets the old behavior, warnings and all.
        Assert.Empty(GrantRenderer.RenderGrants([Priv("X", 'S', "T", userType: 99)], "relation", "T"));
        Assert.Equal("[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n", stderr.ToString());
    }

    [Fact]
    public void Database_grants_name_no_grantor_without_an_owner()
    {
        var privs = new[] { Priv("U", 'C', "X", subjectType: 22, grantor: "ADMIN") };
        Assert.Equal(["GRANT CREATE TABLE TO USER U"], GrantRenderer.RenderDatabaseGrants(privs).Stmts);
        Assert.Equal(["GRANT CREATE TABLE TO USER U GRANTED BY ADMIN"],
            GrantRenderer.RenderDatabaseGrants(privs, owner: "SYSDBA").Stmts);
    }

    [Fact]
    public void Keywords_are_quoted_in_grantees_grantors_and_columns_and_the_subject_is_taken_as_given()
    {
        static bool IsKeyword(string name) => name == "USER";
        var privs = new[]
        {
            Priv("USER", 'U', "T", userType: 13, field: "USER", grantor: "USER"),
        };
        Assert.Equal(["GRANT UPDATE (\"USER\") ON \"My Table\" TO ROLE \"USER\" GRANTED BY \"USER\""],
            GrantRenderer.RenderGrants(privs, "relation", "\"My Table\"", owner: "SYSDBA", isKeyword: IsKeyword));
    }
}
