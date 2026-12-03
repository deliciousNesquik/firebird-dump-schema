using System.Globalization;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="ViewsPackagesTriggers"/> — a view's, a package's and a trigger's DDL from its record and a
/// <see cref="DdlContext"/>: the header rebuilt from the metadata and the text only the catalog has behind
/// it; a comment per described object after the definitions; the grants of a view and of a package. These
/// strings are the canonical output of the product (ADR-0002); the seed database's views, packages and
/// triggers are the data where it has them, so the round-trip of Task 24 meets exactly these.
/// Grammar of reference: Firebird 5.0.3 <c>src/dsql/parse.y</c> — the same productions in 3.0 and 4.0.
/// </summary>
public class ViewsPackagesTriggersTests : IDisposable
{
    // A generator reaches the Log through the grants layer's warnings and the package-body warning; the
    // scope puts the Log back, the writer captures.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public ViewsPackagesTriggersTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- inputs --

    static DdlContext Context(IReadOnlyList<PrivilegeRow>? privileges = null, Func<string, bool>? isKeyword = null, bool stubs = false) =>
        new(privileges ?? [], isKeyword ?? Keywords.IsKeyword, "SYSDBA", stubs: stubs);

    static ViewColumnRecord Col(string name, int position = 0, string? description = null) => new(name, position, description);

    static ViewRecord View(string name = "V", string? source = "SELECT ID, TITLE FROM T", ViewColumnRecord[]? columns = null,
        string? description = null, bool? security = null, string owner = "SYSDBA") =>
        new(name, source, security, owner, description, 0, columns ?? []);

    // A package header and a package body as the engine stores them: from the BEGIN (package_clause,
    // package_body_clause — makeParseStr at the BEGIN), the routines' own AS inside the body untouched.
    const string Header = "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND";
    const string Body = "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n    END\nEND";

    static PackageRecord Package(string name = "PKG", string? header = Header, string? body = Body, bool? security = null,
        string? description = null, string owner = "SYSDBA", bool? hasValidBody = true) =>
        new(name, header, body, security, hasValidBody, owner, description, 0);

    // A trigger as the reader builds it: the stored RDB$TRIGGER_TYPE, decoded into its events (CatalogMapping.Trigger).
    static TriggerRecord Trigger(string name = "T", long type = BeforeInsert, string? relation = "TBL", string? source = "AS\nBEGIN END",
        bool active = true, int sequence = 0, string? engine = null, string? entrypoint = null, bool? security = null,
        string? description = null) =>
        new(name, relation, type, TriggerTypes.Decode(type), sequence, active, source, engine, entrypoint, security, description, 0);

    static Artifact Psql(string path, string sql, Phase phase) => new(path, sql, phase, Psql: true);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    const string ViewPath = "10_VIEWS/V.sql";
    const string PkgPath = "12_PACKAGES/PKG.sql";
    const string TrgPath = "13_TRIGGERS/T.sql";

    // RDB$TRIGGER_TYPE as the engine stores it (TriggerTypesTests has the decode; the values are the
    // Language Reference's, and what the engine wrote for the seed).
    const long BeforeInsert = 1, AfterUpdate = 4, BeforeDelete = 5;
    const long BeforeInsertOrUpdate = 17, AfterInsertOrUpdate = 18, AfterInsertOrUpdateOrDelete = 114;
    // The same events in another declared order are another stored value: the slots of RDB$TRIGGER_TYPE
    // keep the order the declaration had (TriggerTypesTests has the decode).
    const long BeforeUpdateOrInsert = 11, AfterUpdateOrInsert = 12, BeforeDeleteOrInsert = 13, BeforeDeleteOrUpdate = 21;
    const long BeforeDeleteOrUpdateOrInsert = 53, BeforeUpdateOrDeleteOrInsert = 59, BeforeDeleteOrInsertOrUpdate = 77,
        BeforeInsertOrDeleteOrUpdate = 89, BeforeUpdateOrInsertOrDelete = 107;
    const long OnConnect = 8192, OnDisconnect = 8193, OnTransactionStart = 8194, OnTransactionCommit = 8195, OnTransactionRollback = 8196;
    const long Ddl = 16384;

    // Every DDL event at once: the engine's own value for BEFORE ANY DDL STATEMENT (live, 5.0.3).
    const long AnyDdl = Ddl | 9223372036854767614;

    // A privilege of a user on an object, granted by the database's owner.
    static PrivilegeRow Granted(char code, string subject, int subjectType, string grantee = "U1", string grantor = "SYSDBA") =>
        new(grantee, code, subject, subjectType, 8, null, false, grantor);

    // ---- the view ----

    [Fact]
    public void A_view_is_its_name_its_column_list_and_the_stored_select_in_one_artifact()
    {
        // view_clause: simple_table_name column_parens_opt AS select_expr check_opt (parse.y 5.0.3). The
        // list is the view's columns as the catalog names them — an expression of the select must be
        // named there (live: "must specify column name for view select expression"), so the names are
        // always legal in the list — and the source is RDB$VIEW_SOURCE as stored, the AS in front of it
        // being the statement's. A view is not PSQL: the renderer ends it with a semicolon.
        var view = View(columns: [Col("ID"), Col("TITLE", 1)]);
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V (ID, TITLE) AS\nSELECT ID, TITLE FROM T", Phase.View)],
            ViewsPackagesTriggers.View(view, Context()));
    }

    [Fact]
    public void A_view_whose_record_carries_no_columns_has_no_parentheses()
    {
        // Nothing between the name and AS for an empty list — never an empty pair of parentheses.
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V AS\nSELECT ID FROM T", Phase.View)],
            ViewsPackagesTriggers.View(View(source: "SELECT ID FROM T", columns: []), Context()));
    }

    [Fact]
    public void A_single_column_is_a_list_of_one()
    {
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V (ID) AS\nSELECT ID FROM T", Phase.View)],
            ViewsPackagesTriggers.View(View(source: "SELECT ID FROM T", columns: [Col("ID")]), Context()));
    }

    [Fact]
    public void The_columns_are_written_in_the_order_the_record_carries_them()
    {
        // The reader hands them by position; the generator does not sort — the caller's order is the list's.
        var view = View(columns: [Col("B", 1), Col("A")]);
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V (B, A) AS\nSELECT ID, TITLE FROM T", Phase.View)],
            ViewsPackagesTriggers.View(view, Context()));
    }

    [Fact]
    public void A_view_source_is_the_stored_select_verbatim_with_its_check_option_and_without_its_blanks()
    {
        // The source is from the select to the end of the statement, WITH CHECK OPTION included
        // (makeParseStr of view_clause); the blanks around the stored text are not the select's.
        var view = View(columns: [], source: " \nSELECT ID FROM T\nWHERE ID > 0 WITH CHECK OPTION\n ");
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V AS\nSELECT ID FROM T\nWHERE ID > 0 WITH CHECK OPTION", Phase.View)],
            ViewsPackagesTriggers.View(view, Context()));
    }

    [Fact]
    public void A_view_source_s_carriage_returns_are_written_as_line_feeds()
    {
        // No \r in anything fb-dump writes (AGENTS.md): a CRLF and a lone CR in the stored select are
        // the author's platform's line break, as a routine body's are (Routines), and come out as LF.
        const string expected = "CREATE OR ALTER VIEW V AS\nSELECT ID,\n       TITLE\nFROM T";
        Assert.Equal([In(ViewPath, expected, Phase.View)],
            ViewsPackagesTriggers.View(View(columns: [], source: "SELECT ID,\r\n       TITLE\r\nFROM T"), Context()));
        Assert.Equal([In(ViewPath, expected, Phase.View)],
            ViewsPackagesTriggers.View(View(columns: [], source: "SELECT ID,\r       TITLE\rFROM T"), Context()));
    }

    [Fact]
    public void A_view_takes_no_sql_security_whatever_its_record_carries()
    {
        // A view has no SQL SECURITY on Firebird 3 to 5: view_clause has no sql_security_clause_opt, and
        // the seed says so itself ("SQL SECURITY is a table's and a routine's clause in 5.0, not a view's").
        // The record's field is the relation row's — read for a table — and on a view writes nothing.
        const string expected = "CREATE OR ALTER VIEW V AS\nSELECT ID FROM T";
        Assert.Equal([In(ViewPath, expected, Phase.View)],
            ViewsPackagesTriggers.View(View(source: "SELECT ID FROM T", columns: [], security: true), Context()));
        Assert.Equal([In(ViewPath, expected, Phase.View)],
            ViewsPackagesTriggers.View(View(source: "SELECT ID FROM T", columns: [], security: false), Context()));
    }

    [Fact]
    public void A_view_s_comment_and_its_described_columns_come_after_it_in_column_order()
    {
        // The view's own comment first, then one per described column in the list's order, as COMMENT ON
        // COLUMN view.column. A comment is an artifact of its own, after every definition.
        var view = View(columns: [Col("ID"), Col("TITLE", 1, description: "the title, as the view shows it"), Col("AMOUNT", 2)],
            description: "the parents with an amount");
        Assert.Equal(
        [
            In(ViewPath, "CREATE OR ALTER VIEW V (ID, TITLE, AMOUNT) AS\nSELECT ID, TITLE FROM T", Phase.View),
            In(ViewPath, "COMMENT ON VIEW V IS 'the parents with an amount'", Phase.Comment),
            In(ViewPath, "COMMENT ON COLUMN V.TITLE IS 'the title, as the view shows it'", Phase.Comment),
        ], ViewsPackagesTriggers.View(view, Context()));
    }

    [Fact]
    public void A_view_without_a_description_has_no_comment()
    {
        Assert.Equal([In(ViewPath, "CREATE OR ALTER VIEW V (ID) AS\nSELECT ID, TITLE FROM T", Phase.View)],
            ViewsPackagesTriggers.View(View(columns: [Col("ID")]), Context()));
    }

    [Fact]
    public void A_view_s_grants_follow_its_comments_and_its_owner_s_own_are_left_out()
    {
        // A view's privileges are kept with the relations' (RDB$OBJECT_TYPE 1, the namespace of 0): the
        // same GRANT shape as a table's, written after the comments. The owner's implicit row is dropped
        // by the grants layer because the view's owner is handed to it; whoever else granted is GRANTED BY,
        // the grantor's name quoted as every keyword is (ADMIN is one of the lexicon).
        var view = View(columns: [Col("ID", description: "d")], description: "v");
        var ctx = Context(
        [
            Granted('S', "V", 1),
            Granted('S', "V", 1, grantee: "SYSDBA"),
            Granted('U', "V", 0, grantee: "U2", grantor: "ADMIN"),
        ]);
        Assert.Equal(
        [
            In(ViewPath, "CREATE OR ALTER VIEW V (ID) AS\nSELECT ID, TITLE FROM T", Phase.View),
            In(ViewPath, "COMMENT ON VIEW V IS 'v'", Phase.Comment),
            In(ViewPath, "COMMENT ON COLUMN V.ID IS 'd'", Phase.Comment),
            In(ViewPath, "GRANT SELECT ON V TO USER U1", Phase.Grant),
            In(ViewPath, "GRANT UPDATE ON V TO USER U2 GRANTED BY \"ADMIN\"", Phase.Grant),
        ], ViewsPackagesTriggers.View(view, ctx));
    }

    [Fact]
    public void A_keyword_view_or_column_name_is_quoted_in_the_list_the_comments_and_the_grant()
    {
        // SESSION and ORDER are reserved words, and are quoted wherever the names are written: the list,
        // the comments, and the grant's subject.
        var view = View(name: "SESSION", columns: [Col("ORDER", description: "the order")], description: "a keyword for both");
        Assert.Equal(
        [
            In("10_VIEWS/SESSION.sql", "CREATE OR ALTER VIEW \"SESSION\" (\"ORDER\") AS\nSELECT ID, TITLE FROM T", Phase.View),
            In("10_VIEWS/SESSION.sql", "COMMENT ON VIEW \"SESSION\" IS 'a keyword for both'", Phase.Comment),
            In("10_VIEWS/SESSION.sql", "COMMENT ON COLUMN \"SESSION\".\"ORDER\" IS 'the order'", Phase.Comment),
            In("10_VIEWS/SESSION.sql", "GRANT SELECT ON \"SESSION\" TO USER U1", Phase.Grant),
        ], ViewsPackagesTriggers.View(view, Context([Granted('S', "SESSION", 1)])));
    }

    [Fact]
    public void A_view_without_a_source_fails_naming_it()
    {
        // The select is the one thing only the catalog has: a view with none has no statement that would
        // be it, so it fails rather than being written as a bare header.
        const string expected = "view V has no source in the catalog";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.View(View(source: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.View(View(source: " \n"), Context())).Message);
    }

    // ---- the package ----

    [Fact]
    public void A_package_is_its_header_in_the_stubs_phase_and_its_body_after_it()
    {
        // package_clause: symbol_package_name sql_security_clause_opt AS BEGIN … END — the stored header
        // is the BEGIN…END, the AS in front of it is the statement's. A package header is a stub for its
        // body: the routines of other objects may call into the package, so it is written where the stubs
        // are (Phase.RoutineStub). The body is RECREATEd — there is no CREATE OR ALTER PACKAGE BODY
        // (replace_clause of the grammar has PACKAGE and not PACKAGE BODY; recreate_clause has both).
        // Both are PSQL: semicolons inside.
        var package = Package();
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql(PkgPath, "RECREATE PACKAGE BODY PKG AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n    END\nEND", Phase.Routine),
        ], ViewsPackagesTriggers.Package(package, Context()));
    }

    [Fact]
    public void A_declared_sql_security_is_written_on_the_header_s_line_and_the_body_takes_none()
    {
        // sql_security_clause_opt stands between the name and AS of the header (package_clause), on the
        // name's line; the body takes no clause of its own — "CREATE PACKAGE BODY … SQL SECURITY DEFINER"
        // is refused (live: "Token unknown — SQL") — and RDB$PACKAGES keeps the one the header declared.
        // True DEFINER, false INVOKER.
        var definer = Package(security: true);
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG SQL SECURITY DEFINER\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql(PkgPath, "RECREATE PACKAGE BODY PKG AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n    END\nEND", Phase.Routine),
        ], ViewsPackagesTriggers.Package(definer, Context()));
        Assert.Equal(
            [Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG SQL SECURITY INVOKER\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub)],
            ViewsPackagesTriggers.Package(Package(security: false, body: null), Context()));
    }

    [Fact]
    public void A_package_that_declared_no_sql_security_and_a_firebird_3_one_write_nothing_for_it()
    {
        // Null is a header declared without the clause, and what a Firebird 3 server keeps: nothing written.
        Assert.Equal(
            [Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub)],
            ViewsPackagesTriggers.Package(Package(body: null), Context()));
    }

    [Fact]
    public void A_package_without_a_body_has_no_body_artifact()
    {
        // RDB$PACKAGE_BODY_SOURCE is NULL for a package that has no body (live: the seed's
        // LC_PKG_HEADER_ONLY); a text of blanks is no body either.
        const string header = "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND";
        Assert.Equal([Psql(PkgPath, header, Phase.RoutineStub)],
            ViewsPackagesTriggers.Package(Package(body: null), Context()));
        Assert.Equal([Psql(PkgPath, header, Phase.RoutineStub)],
            ViewsPackagesTriggers.Package(Package(body: " \n"), Context()));
    }

    [Fact]
    public void A_package_whose_header_was_altered_after_its_body_was_written_dumps_the_body_with_a_warning()
    {
        // RDB$VALID_BODY_FLAG is false on every header ALTER: it means the header was altered since the
        // body was written, not that the body no longer matches — the engine refuses a RECREATE PACKAGE
        // BODY only where the header changed a routine's signature or added one (PackageNodes.epp:848).
        // The flag exists on Firebird 3 too. The body is user data whose absence the round-trip cannot
        // catch — both dumps would lack it — so it is dumped as stored and one warning names the apply
        // that may refuse it, like the computed expression dumped as stored (CatalogText).
        stderr.GetStringBuilder().Clear();
        var package = Package(hasValidBody: false);
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql(PkgPath, $"RECREATE PACKAGE BODY PKG AS\n{Body}", Phase.Routine),
        ], ViewsPackagesTriggers.Package(package, Context()));
        Assert.Equal("[WARNING] package \"PKG\"'s header was altered after its body was written; the RECREATE PACKAGE BODY may be refused at apply\n",
            stderr.ToString());
        // A null flag means no body: DROP PACKAGE BODY nulls RDB$PACKAGE_BODY_SOURCE, so there is
        // nothing to recreate and nothing to warn of (the seed's LC_PKG_HEADER_ONLY, RDB$VALID_BODY_FLAG
        // NULL). No artifact, no warning.
        stderr.GetStringBuilder().Clear();
        Assert.Equal([Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub)],
            ViewsPackagesTriggers.Package(Package(body: null, hasValidBody: null), Context()));
        Assert.Equal("", stderr.ToString());
        // A true flag — a header not altered since the body was written — keeps the body, silently.
        stderr.GetStringBuilder().Clear();
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql(PkgPath, $"RECREATE PACKAGE BODY PKG AS\n{Body}", Phase.Routine),
        ], ViewsPackagesTriggers.Package(Package(hasValidBody: true), Context()));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_package_s_sources_are_the_stored_text_and_a_body_keeps_the_as_of_its_own_routines()
    {
        // The body's routines carry their AS (package_body_item), and nothing is taken off a package's
        // text: the engine stores it from the BEGIN, so the only AS the statement gets is the one in
        // front. The seed's LC_PKG, as the catalog keeps it (tools/live-check, sources byte-exact).
        var package = Package(
            header: "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\n    FUNCTION F1(A INTEGER) RETURNS INTEGER;\nEND",
            body: "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n        SUSPEND;\n    END\n\n    FUNCTION F1(A INTEGER) RETURNS INTEGER\n    AS\n    BEGIN\n        RETURN A;\n    END\nEND");
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\n    FUNCTION F1(A INTEGER) RETURNS INTEGER;\nEND", Phase.RoutineStub),
            Psql(PkgPath, "RECREATE PACKAGE BODY PKG AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n        SUSPEND;\n    END\n\n    FUNCTION F1(A INTEGER) RETURNS INTEGER\n    AS\n    BEGIN\n        RETURN A;\n    END\nEND", Phase.Routine),
        ], ViewsPackagesTriggers.Package(package, Context()));
    }

    [Fact]
    public void A_package_s_sources_carriage_returns_are_written_as_line_feeds()
    {
        var package = Package(header: "BEGIN\r\n    PROCEDURE P1();\rEND", body: "BEGIN\r\n    PROCEDURE P1 AS BEGIN END\rEND");
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1();\nEND", Phase.RoutineStub),
            Psql(PkgPath, "RECREATE PACKAGE BODY PKG AS\nBEGIN\n    PROCEDURE P1 AS BEGIN END\nEND", Phase.Routine),
        ], ViewsPackagesTriggers.Package(package, Context()));
    }

    [Fact]
    public void A_package_s_comment_and_its_execute_grants_follow_the_body()
    {
        // The definitions, then the comment (a body takes no COMMENT ON of its own — the seed's note),
        // then GRANT EXECUTE ON PACKAGE — the package's namespace of its own (RDB$OBJECT_TYPE 18) — the
        // owner's implicit row left out by the grants layer, which is handed the package's owner.
        var package = Package(description: "a package with a body");
        var ctx = Context([Granted('X', "PKG", 18), Granted('X', "PKG", 18, grantee: "SYSDBA")]);
        Assert.Equal(
        [
            Psql(PkgPath, "CREATE OR ALTER PACKAGE PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql(PkgPath, "RECREATE PACKAGE BODY PKG AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n    END\nEND", Phase.Routine),
            In(PkgPath, "COMMENT ON PACKAGE PKG IS 'a package with a body'", Phase.Comment),
            In(PkgPath, "GRANT EXECUTE ON PACKAGE PKG TO USER U1", Phase.Grant),
        ], ViewsPackagesTriggers.Package(package, ctx));
    }

    [Fact]
    public void A_keyword_package_name_is_quoted_in_both_statements_the_comment_and_the_grant()
    {
        var package = Package(name: "ORDER", description: "a keyword");
        Assert.Equal(
        [
            Psql("12_PACKAGES/ORDER.sql", "CREATE OR ALTER PACKAGE \"ORDER\"\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND", Phase.RoutineStub),
            Psql("12_PACKAGES/ORDER.sql", "RECREATE PACKAGE BODY \"ORDER\" AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n    END\nEND", Phase.Routine),
            In("12_PACKAGES/ORDER.sql", "COMMENT ON PACKAGE \"ORDER\" IS 'a keyword'", Phase.Comment),
            In("12_PACKAGES/ORDER.sql", "GRANT EXECUTE ON PACKAGE \"ORDER\" TO USER U1", Phase.Grant),
        ], ViewsPackagesTriggers.Package(package, Context([Granted('X', "ORDER", 18)])));
    }

    [Fact]
    public void A_package_without_a_header_source_fails_naming_it()
    {
        // A package is its header; a body with no header above it is no package that could be written.
        const string expected = "package PKG has no header source in the catalog";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Package(Package(header: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Package(Package(header: "\n "), Context())).Message);
    }

    // ---- the table trigger ----

    [Fact]
    public void A_table_trigger_is_its_rebuilt_header_and_the_stored_body_less_its_as_in_one_psql_artifact()
    {
        // The header is rebuilt from the record: the name, ACTIVE or INACTIVE, the decoded events
        // (TriggerEvents.Text), POSITION where it is not 0, the relation behind ON. The stored source
        // begins with the engine's own AS (trigger_clause keeps it from the AS); that one is taken off
        // and ours is written in front of the body — so the statement is what the engine stored, whole.
        // The seed's LC_TRG_BI (live).
        var trigger = Trigger(name: "LC_TRG_BI", relation: "LC_PARENT",
            source: "AS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND");
        Assert.Equal(
            [Psql("13_TRIGGERS/LC_TRG_BI.sql",
                "CREATE OR ALTER TRIGGER LC_TRG_BI ACTIVE BEFORE INSERT ON LC_PARENT\nAS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void The_relation_is_written_behind_on_in_the_engine_s_own_order_of_the_clauses()
    {
        // create_trigger_common: trigger_active trigger_type trigger_position, with trigger_type being
        // `table_trigger_type trigger_position ON symbol_table_name` (parse.y, 3.0 to 5.0 alike) — the
        // one order the three kinds of trigger share, a database trigger's being `ON CONNECT`. The
        // classic `FOR table ACTIVE …` is the grammar's other production; `… POSITION n FOR table` —
        // FOR behind the events — is none: the engine refuses it (live, 5.0.3: "Token unknown — FOR").
        var trigger = Trigger(sequence: 3);
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT POSITION 3 ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Theory]
    [InlineData(BeforeInsert, "BEFORE INSERT")]
    [InlineData(AfterUpdate, "AFTER UPDATE")]
    [InlineData(BeforeDelete, "BEFORE DELETE")]
    [InlineData(BeforeInsertOrUpdate, "BEFORE INSERT OR UPDATE")]
    [InlineData(AfterInsertOrUpdate, "AFTER INSERT OR UPDATE")]
    [InlineData(BeforeUpdateOrInsert, "BEFORE UPDATE OR INSERT")]                    // the seed's LC_TRG_UIOU
    [InlineData(AfterUpdateOrInsert, "AFTER UPDATE OR INSERT")]
    [InlineData(BeforeDeleteOrInsert, "BEFORE DELETE OR INSERT")]
    [InlineData(BeforeDeleteOrUpdate, "BEFORE DELETE OR UPDATE")]
    [InlineData(BeforeDeleteOrUpdateOrInsert, "BEFORE DELETE OR UPDATE OR INSERT")]
    [InlineData(BeforeUpdateOrDeleteOrInsert, "BEFORE UPDATE OR DELETE OR INSERT")]
    [InlineData(BeforeDeleteOrInsertOrUpdate, "BEFORE DELETE OR INSERT OR UPDATE")]
    [InlineData(BeforeInsertOrDeleteOrUpdate, "BEFORE INSERT OR DELETE OR UPDATE")]
    [InlineData(BeforeUpdateOrInsertOrDelete, "BEFORE UPDATE OR INSERT OR DELETE")]
    [InlineData(AfterInsertOrUpdateOrDelete, "AFTER INSERT OR UPDATE OR DELETE")]
    public void A_table_trigger_s_events_are_written_in_the_order_they_were_declared(long type, string events)
    {
        // RDB$TRIGGER_TYPE keeps the order the events were declared in — three two-bit slots — and the
        // engine stores that same value again for a header written in it (live, 5.0.3: each of these
        // declarations stored exactly the number above). trigger_type_suffix takes every order alike, so
        // the order is the catalog's to keep: written INSERT, UPDATE, DELETE whatever the slots hold, an
        // UPDATE OR INSERT trigger (11) would come back an INSERT OR UPDATE one (17) — the same events,
        // another stored type. The decode's text has the one fixed order; the header is spelled from the
        // stored type's slots (TriggerTypes.DeclaredPhrase, carried as the decode's Declared and
        // taken by ViewsPackagesTriggers.Events).
        var trigger = Trigger(type: type);
        Assert.Equal([Psql(TrgPath, $"CREATE OR ALTER TRIGGER T ACTIVE {events} ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void An_inactive_trigger_says_inactive()
    {
        // RDB$TRIGGER_INACTIVE is 1: the trigger is created as it is kept, and is not fired on the way in.
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T INACTIVE BEFORE INSERT ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(active: false), Context()));
    }

    [Fact]
    public void A_position_is_written_only_when_it_is_not_zero()
    {
        // RDB$TRIGGER_SEQUENCE is 0 for a trigger declared without POSITION — the engine's default, which
        // says nothing — and the declared number otherwise, right after the events.
        const string bare = "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nAS\nBEGIN END";
        Assert.Equal([Psql(TrgPath, bare, Phase.Trigger)], ViewsPackagesTriggers.Trigger(Trigger(sequence: 0), Context()));
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT POSITION 1 ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(sequence: 1), Context()));
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT POSITION 32767 ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(sequence: 32767), Context()));
    }

    [Fact]
    public void A_declared_sql_security_follows_the_position_and_the_relation_and_precedes_the_as()
    {
        // trigger_clause: create_trigger_start trg_sql_security_clause AS … — the clause is the last of
        // the header, and the position and the relation are part of create_trigger_start. True DEFINER,
        // false INVOKER; null writes nothing. The seed's LC_TRG_AIOUD (live).
        var invoker = Trigger(type: AfterInsertOrUpdateOrDelete, security: false);
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE AFTER INSERT OR UPDATE OR DELETE ON TBL SQL SECURITY INVOKER\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(invoker, Context()));
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T INACTIVE AFTER INSERT OR UPDATE OR DELETE POSITION 3 ON TBL SQL SECURITY DEFINER\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(type: AfterInsertOrUpdateOrDelete, active: false, sequence: 3, security: true), Context()));
    }

    [Fact]
    public void A_table_trigger_is_written_in_the_trigger_phase()
    {
        // After every real body (Phase.Routine): a trigger's body may call a routine, and nothing calls a
        // trigger, so it has the trigger phase — not the stubs'.
        Assert.Equal([Phase.Trigger], ViewsPackagesTriggers.Trigger(Trigger(), Context()).Select(a => a.Phase));
    }

    [Fact]
    public void A_trigger_is_never_stubbed()
    {
        // The stubs are for what a CHECK, a view or a routine's body may call before it is there; a
        // trigger is called by nothing, and is created after every body. Script mode changes nothing.
        var trigger = Trigger(description: "d");
        Assert.Equal(ViewsPackagesTriggers.Trigger(trigger, Context(stubs: false)),
            ViewsPackagesTriggers.Trigger(trigger, Context(stubs: true)));
        Assert.Equal([Phase.Trigger, Phase.Comment], ViewsPackagesTriggers.Trigger(trigger, Context(stubs: true)).Select(a => a.Phase));
    }

    // ---- the external-engine trigger ----

    [Fact]
    public void An_external_engine_trigger_is_its_header_and_the_external_clause_and_no_body()
    {
        // trigger_clause: create_trigger_start external_clause external_body_clause_opt — no AS and no
        // body (the seed's LC_TRG_UDR, whose RDB$TRIGGER_SOURCE is NULL, live). The entry point is a
        // literal and the engine a bare name, as for an external routine (Routines).
        var trigger = Trigger(engine: "UDR", entrypoint: "udrcpp_example!replicate_persons", source: null);
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nEXTERNAL NAME 'udrcpp_example!replicate_persons'\nENGINE UDR", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void An_external_trigger_without_an_entry_point_names_its_engine_alone()
    {
        // external_clause: `EXTERNAL NAME string ENGINE name`, or `EXTERNAL ENGINE name` where nothing
        // names an entry point — an empty name would be another declaration.
        const string expected = "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nEXTERNAL ENGINE UDR";
        Assert.Equal([Psql(TrgPath, expected, Phase.Trigger)], ViewsPackagesTriggers.Trigger(Trigger(engine: "UDR", source: null), Context()));
        Assert.Equal([Psql(TrgPath, expected, Phase.Trigger)], ViewsPackagesTriggers.Trigger(Trigger(engine: "UDR", entrypoint: "  ", source: null), Context()));
    }

    [Fact]
    public void The_body_string_of_an_external_trigger_follows_the_engine_as_a_literal()
    {
        // external_body_clause_opt: AS string — what an engine that needs a body text is given; a UDR
        // trigger's is NULL, and nothing is written for it.
        var trigger = Trigger(engine: "JAVA", entrypoint: "m!e", source: "it's the source");
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nEXTERNAL NAME 'm!e'\nENGINE JAVA AS 'it''s the source'", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
        // It is the same catalog column as a PSQL body: trimmed, and its line breaks — a CRLF and a lone
        // CR alike — made ours the same way.
        var breaks = Trigger(engine: "JAVA", entrypoint: "m!e", source: " line 1;\r\nline 2;\rline 3;\r");
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nEXTERNAL NAME 'm!e'\nENGINE JAVA AS 'line 1;\nline 2;\nline 3;'", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(breaks, Context()));
    }

    [Fact]
    public void An_external_trigger_s_comment_follows_its_create()
    {
        var trigger = Trigger(engine: "UDR", entrypoint: "m!e", source: null, description: "replicates");
        Assert.Equal(
        [
            Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.Trigger),
            In(TrgPath, "COMMENT ON TRIGGER T IS 'replicates'", Phase.Comment),
        ], ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    // ---- the DDL trigger ----

    [Theory]
    [InlineData(Ddl | (1L << 3), "BEFORE DROP TABLE")]
    [InlineData(Ddl | 1 | (1L << 4), "AFTER CREATE PROCEDURE")]
    [InlineData(Ddl | (1L << 1) | (1L << 2), "BEFORE CREATE TABLE OR ALTER TABLE")]
    [InlineData(Ddl | 1 | (1L << 43), "AFTER CREATE PACKAGE BODY")]
    public void A_ddl_trigger_is_its_decoded_events_with_no_relation_in_the_last_phase(long type, string events)
    {
        // trigger_type: trigger_type_prefix trigger_ddl_type — no relation, the events as the decode
        // spells them. Once created it fires on the statements that follow, so it is dead last among
        // the definitions (Phase.TriggerDdl).
        var trigger = Trigger(type: type, relation: null);
        Assert.Equal([Psql(TrgPath, $"CREATE OR ALTER TRIGGER T ACTIVE {events}\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void A_ddl_trigger_on_any_statement_says_so()
    {
        // trigger_ddl_type: trigger_ddl_type_items | ANY DDL STATEMENT — every event bit at once is one
        // phrase, the STATEMENT being the DDL trigger's and no database trigger's. The seed's
        // LC_TRG_DDL and LC_TRG_ANY_DDL (live).
        var any = Trigger(name: "LC_TRG_ANY_DDL", type: AnyDdl, relation: null, source: "AS\nBEGIN\n    /* nothing */\nEND");
        Assert.Equal(
            [Psql("13_TRIGGERS/LC_TRG_ANY_DDL.sql", "CREATE OR ALTER TRIGGER LC_TRG_ANY_DDL ACTIVE BEFORE ANY DDL STATEMENT\nAS\nBEGIN\n    /* nothing */\nEND", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(any, Context()));
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T INACTIVE AFTER ANY DDL STATEMENT POSITION 1\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: AnyDdl | 1, relation: null, active: false, sequence: 1), Context()));
    }

    [Fact]
    public void A_ddl_trigger_keeps_its_position_state_and_security_and_may_be_external()
    {
        // The same clauses as a table trigger's, minus the relation: trg_sql_security_clause stands for
        // a DDL trigger too, and so does the external clause.
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T INACTIVE AFTER CREATE TABLE POSITION 1 SQL SECURITY DEFINER\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: Ddl | 1 | (1L << 1), relation: null, active: false, sequence: 1, security: true), Context()));
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE AFTER DROP VIEW\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: Ddl | 1 | (1L << 21), relation: null, engine: "UDR", entrypoint: "m!e", source: null), Context()));
    }

    // ---- the database trigger ----

    [Theory]
    [InlineData(OnConnect, "ON CONNECT")]
    [InlineData(OnDisconnect, "ON DISCONNECT")]
    [InlineData(OnTransactionStart, "ON TRANSACTION START")]
    [InlineData(OnTransactionCommit, "ON TRANSACTION COMMIT")]
    [InlineData(OnTransactionRollback, "ON TRANSACTION ROLLBACK")]
    public void A_database_trigger_is_on_its_event_in_the_last_phase_and_takes_no_statement(long type, string events)
    {
        // trigger_type: ON trigger_db_type — the phrase is ON and the event, and nothing else: STATEMENT
        // belongs to ANY DDL STATEMENT alone, and `ON CONNECT STATEMENT` is refused by the engine (live,
        // 5.0.3: "Token unknown — STATEMENT"). A database trigger has no time. The seed's three (live).
        var trigger = Trigger(type: type, relation: null, source: "AS BEGIN END");
        Assert.Equal([Psql(TrgPath, $"CREATE OR ALTER TRIGGER T ACTIVE {events}\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void A_database_trigger_keeps_its_state_position_and_security()
    {
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T INACTIVE ON TRANSACTION START POSITION 2\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: OnTransactionStart, relation: null, active: false, sequence: 2), Context()));
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE ON CONNECT SQL SECURITY INVOKER\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: OnConnect, relation: null, security: false), Context()));
    }

    [Fact]
    public void A_database_trigger_may_be_external()
    {
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE ON CONNECT\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: OnConnect, relation: null, engine: "UDR", entrypoint: "m!e", source: null), Context()));
    }

    [Fact]
    public void A_database_or_ddl_trigger_with_a_relation_in_its_record_is_written_without_it()
    {
        // The kind is the stored type's, and no production puts a relation behind a database or a DDL
        // event: a name in RDB$RELATION_NAME of such a row is not the trigger's to write.
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE ON CONNECT\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: OnConnect, relation: "TBL"), Context()));
        Assert.Equal(
            [Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE DROP TABLE\nAS\nBEGIN END", Phase.TriggerDdl)],
            ViewsPackagesTriggers.Trigger(Trigger(type: Ddl | (1L << 3), relation: "TBL"), Context()));
    }

    // ---- the source ----

    [Theory]
    [InlineData("AS\nBEGIN\n    /* nothing */\nEND", "BEGIN\n    /* nothing */\nEND")]   // the live shape: the engine's AS, a CRLF-free body
    [InlineData("AS BEGIN END", "BEGIN END")]                                        // live: the seed's database triggers
    [InlineData("as\nBEGIN END", "BEGIN END")]                                       // the keyword, whatever its case
    [InlineData("AS\r\nBEGIN END", "BEGIN END")]                                     // the keyword, a CRLF, the body
    [InlineData("AS\rBEGIN END", "BEGIN END")]                                       // … and with a lone CR
    [InlineData("  AS\nBEGIN END\n", "BEGIN END")]                                   // the blanks around the source are not the body's
    [InlineData("AS /* ASsemble */ BEGIN END", "/* ASsemble */ BEGIN END")]          // one AS: the keyword ends at a word boundary
    [InlineData("ASSEMBLE BEGIN END", "ASSEMBLE BEGIN END")]                          // … so a word that begins with its letters is not the keyword
    [InlineData("AS\nBEGIN\r\n  X = 1;\r\nEND", "BEGIN\n  X = 1;\nEND")]              // the body's line breaks are made ours
    public void A_trigger_s_source_loses_the_engine_s_as_and_keeps_the_body(string source, string body)
    {
        // Live (tools/live-check/phase2-live-facts.md §6.1): RDB$TRIGGER_SOURCE begins with its own AS —
        // trigger_clause keeps the stored text from the AS — while a procedure's begins at its first
        // token. The one leading AS is taken off, ours is written in front: the statement is what the
        // engine stored, and no \r is in it (AGENTS.md).
        Assert.Equal([Psql(TrgPath, $"CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nAS\n{body}", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(source: source), Context()));
    }

    [Fact]
    public void A_source_that_begins_with_the_as_of_its_own_gets_ours_in_front_and_nothing_is_lost()
    {
        // A record built without the engine's AS — nothing is taken off a body that carries none, and
        // the statement still has the one AS the grammar asks for.
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nAS\nBEGIN END", Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(source: "BEGIN END"), Context()));
    }

    [Fact]
    public void A_body_goes_in_raw_with_its_quotes_and_its_line_comments()
    {
        // PSQL text, not a literal: a doubled quote in it is what its author wrote, a double hyphen is
        // the author's comment, and nothing in it is spelled or escaped again.
        const string body = "BEGIN\n  X = 'it''s -- not a comment'; -- a comment\n  Y = 'a;b';\nEND";
        Assert.Equal([Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nAS\n" + body, Phase.Trigger)],
            ViewsPackagesTriggers.Trigger(Trigger(source: "AS\n" + body), Context()));
    }

    [Fact]
    public void A_trigger_without_a_source_fails_naming_it()
    {
        // The body is the one thing only the catalog has: a PSQL trigger with none has no statement that
        // would be it — a bare AS would be refused — so it fails rather than being written.
        const string expected = "trigger T has no source in the catalog";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(source: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(source: " \n"), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(source: "AS"), Context())).Message);
    }

    // ---- names, comments ----

    [Fact]
    public void A_keyword_trigger_or_relation_name_is_quoted_and_the_comment_with_it()
    {
        var trigger = Trigger(name: "SESSION", relation: "ORDER", description: "a keyword for both");
        Assert.Equal(
        [
            Psql("13_TRIGGERS/SESSION.sql", "CREATE OR ALTER TRIGGER \"SESSION\" ACTIVE BEFORE INSERT ON \"ORDER\"\nAS\nBEGIN END", Phase.Trigger),
            In("13_TRIGGERS/SESSION.sql", "COMMENT ON TRIGGER \"SESSION\" IS 'a keyword for both'", Phase.Comment),
        ], ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    [Fact]
    public void A_trigger_s_comment_follows_its_create_with_its_quotes_doubled()
    {
        // The seed's COMMENT ON TRIGGER LC_TRG_BI IS 'names the unnamed' (live).
        var trigger = Trigger(description: "names the 'unnamed'");
        Assert.Equal(
        [
            Psql(TrgPath, "CREATE OR ALTER TRIGGER T ACTIVE BEFORE INSERT ON TBL\nAS\nBEGIN END", Phase.Trigger),
            In(TrgPath, "COMMENT ON TRIGGER T IS 'names the ''unnamed'''", Phase.Comment),
        ], ViewsPackagesTriggers.Trigger(trigger, Context()));
    }

    // ---- failures ----

    [Fact]
    public void A_table_trigger_whose_relation_the_catalog_does_not_name_fails_naming_it()
    {
        // trigger_type of a table trigger ends in ON symbol_table_name: without a relation there is no
        // header that would be this trigger and not a DDL one.
        const string expected = "trigger T fires on table events but the catalog names no relation";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(relation: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(relation: "  "), Context())).Message);
    }

    [Fact]
    public void A_trigger_on_an_event_this_tool_does_not_know_fails_naming_it()
    {
        // The decode carries an event of a newer engine and names it "<unknown … event N>", never
        // dropping it (TriggerTypes); no statement spells such a header, so the trigger fails by name
        // with what was found rather than being written for the engine to refuse.
        var database = Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(type: OnConnect | 7, relation: null), Context()));
        Assert.Equal("trigger T fires on an event no declaration spells: ON <unknown database event 7>", database.Message);
        var ddl = Assert.Throws<InvalidOperationException>(() =>
            ViewsPackagesTriggers.Trigger(Trigger(type: Ddl | (1L << 15) | (1L << 2), relation: null), Context()));
        Assert.Equal("trigger T fires on an event no declaration spells: BEFORE ALTER TABLE OR <unknown DDL event 15>", ddl.Message);
    }

    [Fact]
    public void An_external_trigger_with_a_sql_security_choice_fails_naming_it()
    {
        // trigger_clause is either the security clause and AS, or the external clause: sql_security_clause
        // is the PSQL clause's alone (live: "Token unknown — EXTERNAL" after it), and no declaration of an
        // external trigger makes the choice.
        var trigger = Trigger(engine: "UDR", entrypoint: "e!p", source: null, security: true);
        var error = Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(trigger, Context()));
        Assert.Equal("trigger T is an external trigger with a SQL SECURITY choice, which no declaration makes", error.Message);
    }

    [Fact]
    public void An_external_trigger_whose_engine_name_is_blank_fails_naming_it()
    {
        // A trigger is external when its engine name is not empty — blanks included — and the engine is
        // a bare symbol (valid_symbol_name): a name of blanks would end the clause with nothing after it.
        const string expected = "trigger T is an external trigger whose engine the catalog does not name";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(engine: "  ", entrypoint: "e!p", source: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(engine: "\t", source: null), Context())).Message);
    }

    [Fact]
    public void A_negative_position_fails_naming_it()
    {
        // trigger_position takes a nonneg_short_integer: no declaration makes a negative RDB$TRIGGER_SEQUENCE.
        var error = Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(sequence: -1), Context()));
        Assert.Equal("trigger T has position -1, which no declaration spells", error.Message);
    }

    [Fact]
    public void The_negative_position_s_message_does_not_depend_on_the_culture()
    {
        // The position in the failure is TypeSpeller.Num's, invariant digits: under a culture whose
        // negative numbers carry another sign — sv-SE spells -1 with U+2212 — a bare ToString() would
        // spell the message differently, and this is the test that kills that spelling.
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            Assert.NotEqual("-1", (-1).ToString(CultureInfo.CurrentCulture));
            var error = Assert.Throws<InvalidOperationException>(() => ViewsPackagesTriggers.Trigger(Trigger(sequence: -1), Context()));
            Assert.Equal("trigger T has position -1, which no declaration spells", error.Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    // ---- the seed database, as its catalog keeps it ----

    [Fact]
    public void The_seed_database_s_triggers_are_written_as_these_artifacts()
    {
        // Every trigger of tools/live-check/seed.sql, LC_TRG_VIEW (a trigger on a view) among them: the
        // types are what the engine wrote for them — LC_TRG_UIOU was declared BEFORE UPDATE OR INSERT,
        // stored 11 — the sources are the catalog's bytes (sources-cs), and the engine took this very
        // list back and stored what the seed's own statements stored, trigger for trigger (a catalog
        // built from the seed beside one built from this output, compared in the engine, 5.0.3).
        const string nothing = "AS\nBEGIN\n    /* nothing */\nEND";
        TriggerRecord[] triggers =
        [
            Trigger("LC_TRG_BI", relation: "LC_PARENT", source: "AS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND", description: "names the unnamed"),
            Trigger("LC_TRG_AU", AfterUpdate, "LC_PARENT", nothing, sequence: 1),
            Trigger("LC_TRG_UIOU", BeforeUpdateOrInsert, "LC_PARENT", nothing),
            Trigger("LC_TRG_AIOUD", AfterInsertOrUpdateOrDelete, "LC_PARENT", nothing, security: false),
            Trigger("LC_TRG_INACTIVE", BeforeDelete, "LC_CHILD", nothing, active: false),
            Trigger("LC_TRG_VIEW", BeforeInsert, "LC_V_PARENT", nothing),
            Trigger("LC_TRG_UDR", BeforeInsert, "LC_UDR_TABLE", null, engine: "UDR", entrypoint: "udrcpp_example!replicate_persons"),
            Trigger("LC_TRG_CONN", OnConnect, null, "AS BEGIN END"),
            Trigger("LC_TRG_DISC", OnDisconnect, null, "AS BEGIN END"),
            Trigger("LC_TRG_TSTART", OnTransactionStart, null, "AS BEGIN END"),
            Trigger("LC_TRG_DDL", Ddl | 1 | (1L << 1) | (1L << 2), null, nothing, description: "fires after a table is created or altered"),
            Trigger("LC_TRG_ANY_DDL", AnyDdl, null, nothing),
        ];
        string PathOf(string trigger) => $"13_TRIGGERS/{trigger}.sql";
        Assert.Equal(
        [
            Psql(PathOf("LC_TRG_BI"), "CREATE OR ALTER TRIGGER LC_TRG_BI ACTIVE BEFORE INSERT ON LC_PARENT\nAS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND", Phase.Trigger),
            In(PathOf("LC_TRG_BI"), "COMMENT ON TRIGGER LC_TRG_BI IS 'names the unnamed'", Phase.Comment),
            Psql(PathOf("LC_TRG_AU"), "CREATE OR ALTER TRIGGER LC_TRG_AU ACTIVE AFTER UPDATE POSITION 1 ON LC_PARENT\nAS\nBEGIN\n    /* nothing */\nEND", Phase.Trigger),
            Psql(PathOf("LC_TRG_UIOU"), "CREATE OR ALTER TRIGGER LC_TRG_UIOU ACTIVE BEFORE UPDATE OR INSERT ON LC_PARENT\nAS\nBEGIN\n    /* nothing */\nEND", Phase.Trigger),
            Psql(PathOf("LC_TRG_AIOUD"), "CREATE OR ALTER TRIGGER LC_TRG_AIOUD ACTIVE AFTER INSERT OR UPDATE OR DELETE ON LC_PARENT SQL SECURITY INVOKER\nAS\nBEGIN\n    /* nothing */\nEND", Phase.Trigger),
            Psql(PathOf("LC_TRG_INACTIVE"), "CREATE OR ALTER TRIGGER LC_TRG_INACTIVE INACTIVE BEFORE DELETE ON LC_CHILD\nAS\nBEGIN\n    /* nothing */\nEND", Phase.Trigger),
            Psql(PathOf("LC_TRG_VIEW"), "CREATE OR ALTER TRIGGER LC_TRG_VIEW ACTIVE BEFORE INSERT ON LC_V_PARENT\nAS\nBEGIN\n    /* nothing */\nEND", Phase.Trigger),
            Psql(PathOf("LC_TRG_UDR"), "CREATE OR ALTER TRIGGER LC_TRG_UDR ACTIVE BEFORE INSERT ON LC_UDR_TABLE\nEXTERNAL NAME 'udrcpp_example!replicate_persons'\nENGINE UDR", Phase.Trigger),
            Psql(PathOf("LC_TRG_CONN"), "CREATE OR ALTER TRIGGER LC_TRG_CONN ACTIVE ON CONNECT\nAS\nBEGIN END", Phase.TriggerDdl),
            Psql(PathOf("LC_TRG_DISC"), "CREATE OR ALTER TRIGGER LC_TRG_DISC ACTIVE ON DISCONNECT\nAS\nBEGIN END", Phase.TriggerDdl),
            Psql(PathOf("LC_TRG_TSTART"), "CREATE OR ALTER TRIGGER LC_TRG_TSTART ACTIVE ON TRANSACTION START\nAS\nBEGIN END", Phase.TriggerDdl),
            Psql(PathOf("LC_TRG_DDL"), "CREATE OR ALTER TRIGGER LC_TRG_DDL ACTIVE AFTER CREATE TABLE OR ALTER TABLE\nAS\nBEGIN\n    /* nothing */\nEND", Phase.TriggerDdl),
            In(PathOf("LC_TRG_DDL"), "COMMENT ON TRIGGER LC_TRG_DDL IS 'fires after a table is created or altered'", Phase.Comment),
            Psql(PathOf("LC_TRG_ANY_DDL"), "CREATE OR ALTER TRIGGER LC_TRG_ANY_DDL ACTIVE BEFORE ANY DDL STATEMENT\nAS\nBEGIN\n    /* nothing */\nEND", Phase.TriggerDdl),
        ], triggers.SelectMany(trigger => ViewsPackagesTriggers.Trigger(trigger, Context())));
    }

    [Fact]
    public void The_seed_database_s_views_are_written_as_these_artifacts()
    {
        // LC_V_PARENT, LC_V_INV and LC_V_ARR of the seed: the first with a comment on itself and on a
        // column and a SELECT granted, the second declared with its column list, the third over array
        // columns. The list is always the catalog's names, declared or derived.
        ViewRecord[] views =
        [
            View("LC_V_PARENT", "SELECT ID, NAME, AMOUNT, TOTAL FROM LC_PARENT WHERE AMOUNT > 0",
                [Col("ID"), Col("NAME", 1, "the name, as the view shows it"), Col("AMOUNT", 2), Col("TOTAL", 3)], "the parents with an amount"),
            View("LC_V_INV", "SELECT ID, TOTAL2 FROM LC_PARENT WHERE ID > 0 WITH CHECK OPTION", [Col("ID"), Col("TOTAL", 1)]),
            View("LC_V_ARR", "SELECT ID, A FROM LC_ARR", [Col("ID"), Col("A", 1)]),
        ];
        var ctx = Context([Granted('S', "LC_V_PARENT", 1, grantee: "LC_USER1")]);
        Assert.Equal(
        [
            In("10_VIEWS/LC_V_PARENT.sql", "CREATE OR ALTER VIEW LC_V_PARENT (ID, \"NAME\", AMOUNT, TOTAL) AS\nSELECT ID, NAME, AMOUNT, TOTAL FROM LC_PARENT WHERE AMOUNT > 0", Phase.View),
            In("10_VIEWS/LC_V_PARENT.sql", "COMMENT ON VIEW LC_V_PARENT IS 'the parents with an amount'", Phase.Comment),
            In("10_VIEWS/LC_V_PARENT.sql", "COMMENT ON COLUMN LC_V_PARENT.\"NAME\" IS 'the name, as the view shows it'", Phase.Comment),
            In("10_VIEWS/LC_V_PARENT.sql", "GRANT SELECT ON LC_V_PARENT TO USER LC_USER1", Phase.Grant),
            In("10_VIEWS/LC_V_INV.sql", "CREATE OR ALTER VIEW LC_V_INV (ID, TOTAL) AS\nSELECT ID, TOTAL2 FROM LC_PARENT WHERE ID > 0 WITH CHECK OPTION", Phase.View),
            In("10_VIEWS/LC_V_ARR.sql", "CREATE OR ALTER VIEW LC_V_ARR (ID, A) AS\nSELECT ID, A FROM LC_ARR", Phase.View),
        ], views.SelectMany(view => ViewsPackagesTriggers.View(view, ctx)));
    }

    [Fact]
    public void The_seed_database_s_packages_are_written_as_these_artifacts()
    {
        // LC_PKG (a body, a comment, EXECUTE granted), LC_PKG_HEADER_ONLY (no body), LC_PKG_DEF (DEFINER)
        // and LC_PKG_INV (INVOKER) of the seed; the texts are the catalog's (sources-cs, byte-exact).
        PackageRecord[] packages =
        [
            Package("LC_PKG",
                "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\n    FUNCTION F1(A INTEGER) RETURNS INTEGER;\nEND",
                "BEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n        SUSPEND;\n    END\n\n    FUNCTION F1(A INTEGER) RETURNS INTEGER\n    AS\n    BEGIN\n        RETURN A;\n    END\nEND",
                description: "a package with a body"),
            Package("LC_PKG_HEADER_ONLY", "BEGIN\n    PROCEDURE P2();\nEND", null),
            Package("LC_PKG_DEF", "BEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END",
                "BEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER) AS BEGIN B = A; SUSPEND; END END", security: true),
            Package("LC_PKG_INV", "BEGIN FUNCTION F1() RETURNS INTEGER; END", "BEGIN FUNCTION F1() RETURNS INTEGER AS BEGIN RETURN 1; END END", security: false),
        ];
        var ctx = Context([Granted('X', "LC_PKG", 18, grantee: "LC_USER1")]);
        Assert.Equal(
        [
            Psql("12_PACKAGES/LC_PKG.sql", "CREATE OR ALTER PACKAGE LC_PKG\nAS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\n    FUNCTION F1(A INTEGER) RETURNS INTEGER;\nEND", Phase.RoutineStub),
            Psql("12_PACKAGES/LC_PKG.sql", "RECREATE PACKAGE BODY LC_PKG AS\nBEGIN\n    PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n    AS\n    BEGIN\n        B = A;\n        SUSPEND;\n    END\n\n    FUNCTION F1(A INTEGER) RETURNS INTEGER\n    AS\n    BEGIN\n        RETURN A;\n    END\nEND", Phase.Routine),
            In("12_PACKAGES/LC_PKG.sql", "COMMENT ON PACKAGE LC_PKG IS 'a package with a body'", Phase.Comment),
            In("12_PACKAGES/LC_PKG.sql", "GRANT EXECUTE ON PACKAGE LC_PKG TO USER LC_USER1", Phase.Grant),
            Psql("12_PACKAGES/LC_PKG_HEADER_ONLY.sql", "CREATE OR ALTER PACKAGE LC_PKG_HEADER_ONLY\nAS\nBEGIN\n    PROCEDURE P2();\nEND", Phase.RoutineStub),
            Psql("12_PACKAGES/LC_PKG_DEF.sql", "CREATE OR ALTER PACKAGE LC_PKG_DEF SQL SECURITY DEFINER\nAS\nBEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END", Phase.RoutineStub),
            Psql("12_PACKAGES/LC_PKG_DEF.sql", "RECREATE PACKAGE BODY LC_PKG_DEF AS\nBEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER) AS BEGIN B = A; SUSPEND; END END", Phase.Routine),
            Psql("12_PACKAGES/LC_PKG_INV.sql", "CREATE OR ALTER PACKAGE LC_PKG_INV SQL SECURITY INVOKER\nAS\nBEGIN FUNCTION F1() RETURNS INTEGER; END", Phase.RoutineStub),
            Psql("12_PACKAGES/LC_PKG_INV.sql", "RECREATE PACKAGE BODY LC_PKG_INV AS\nBEGIN FUNCTION F1() RETURNS INTEGER AS BEGIN RETURN 1; END END", Phase.Routine),
        ], packages.SelectMany(package => ViewsPackagesTriggers.Package(package, ctx)));
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_artifact_is_one_unterminated_statement_in_its_category_s_file_and_only_the_creates_are_psql()
    {
        // No terminator: the renderer adds the semicolon or the SET TERM one. The comments and the
        // grants are plain; every create of a package or a trigger is PSQL, a view's is not.
        Artifact[] artifacts =
        [
            .. ViewsPackagesTriggers.View(View(columns: [Col("ID", description: "d")], description: "v"),
                Context([Granted('S', "V", 1)])),
            .. ViewsPackagesTriggers.Package(Package(description: "p"), Context([Granted('X', "PKG", 18)])),
            .. ViewsPackagesTriggers.Trigger(Trigger(description: "t"), Context()),
            .. ViewsPackagesTriggers.Trigger(Trigger(type: OnConnect, relation: null, engine: "UDR", entrypoint: "e!p", source: null), Context()),
        ];
        Assert.Equal(
        [
            Phase.View, Phase.Comment, Phase.Comment, Phase.Grant,
            Phase.RoutineStub, Phase.Routine, Phase.Comment, Phase.Grant,
            Phase.Trigger, Phase.Comment,
            Phase.TriggerDdl,
        ], artifacts.Select(a => a.Phase));
        Assert.Equal(
        [
            "10_VIEWS/V.sql", "10_VIEWS/V.sql", "10_VIEWS/V.sql", "10_VIEWS/V.sql",
            "12_PACKAGES/PKG.sql", "12_PACKAGES/PKG.sql", "12_PACKAGES/PKG.sql", "12_PACKAGES/PKG.sql",
            "13_TRIGGERS/T.sql", "13_TRIGGERS/T.sql",
            "13_TRIGGERS/T.sql",
        ], artifacts.Select(a => a.Path));
        Assert.All(artifacts, a =>
        {
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.DoesNotContain("\r", a.Sql);
            Assert.False(a.Sql.StartsWith("--", StringComparison.Ordinal));
        });
        var creates = new[] { artifacts[0], artifacts[4], artifacts[5], artifacts[8], artifacts[10] };
        Assert.All(creates, a => Assert.False(a.Sql.EndsWith(";") || a.Sql.EndsWith("^")));
        Assert.Equal([false, true, true, true, true], creates.Select(a => a.Psql));
        Assert.All(artifacts.Except(creates), a => Assert.False(a.Psql));
    }
}
