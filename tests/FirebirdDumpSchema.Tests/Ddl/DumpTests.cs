namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Collector.Walk"/> — the run's unit: one bunch's failure drops the bunch and nothing else,
/// a <see cref="Skip"/> records what the catalog has and the output lacks, and the script and the tree
/// are two pure views of the one walk (<see cref="Dump.Script"/>, <see cref="Dump.Files"/>) — the
/// wrappers <see cref="Collector.All"/>, <see cref="Collector.Collect"/> and <see cref="Collector.Script"/>
/// are one-line delegations to it, never a second walk.
/// </summary>
public class DumpTests : IDisposable
{
    // The walk reaches the Log through the skip warnings; the scope puts the Log back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public DumpTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- inputs --

    // UTF8 is the database's default here; the id is the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);

    static CatalogSnapshot Snapshot(DatabaseInfo? db = null, IReadOnlyList<CharacterSetRecord>? sets = null,
        IReadOnlyList<RoleRecord>? roles = null, IReadOnlyList<TableRecord>? tables = null,
        IReadOnlyList<PackageRecord>? packages = null, IReadOnlyList<PrivilegeRow>? privileges = null,
        IReadOnlyList<ConstraintRecord>? constraints = null) =>
        CatalogSnapshot.Empty with
        {
            DatabaseInfo = db ?? new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
            CharacterSets = sets ?? [Utf8],
            Roles = roles ?? [],
            Tables = tables ?? [],
            Packages = packages ?? [],
            Privileges = privileges ?? [],
            Constraints = constraints ?? [],
        };

    static DdlContext Ctx(CatalogSnapshot snapshot) => DdlContext.For(snapshot, Keywords.IsKeyword);

    // A type as RDB$FIELDS stores it, by the columns a declaration reads.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, null, null, null, null);

    static DataTypeInfo Integer() => Type(8, 0, 4);

    // BIGINT, as an identity column carries it.
    static DataTypeInfo Bigint() => Type(16, 0, 8);

    static IdentityInfo Identity(int type = 0, long? initial = null, int? increment = null, string generator = "T_ID_SEQ") =>
        new(type, generator, initial, increment);

    static ColumnRecord Col(string name, string table = "T", DataTypeInfo? type = null, int position = 0,
        string? @default = null, IdentityInfo? identity = null) =>
        new(table, name, position, "RDB$1", false, type ?? Integer(), @default, null, false, identity, null, null, 0);

    static TableRecord Table(string name = "T", params ColumnRecord[] columns) =>
        new(name, TableRecord.Persistent, null, null, "SYSDBA", null, 0, columns);

    static RoleRecord Role(string name) => new(name, "SYSDBA", null, 0);

    // A package whose body the catalog keeps; RDB$VALID_BODY_FLAG as the engine set it.
    static PackageRecord Package(string name = "PKG", bool? hasValidBody = true) =>
        new(name, "BEGIN END", "BEGIN END", null, hasValidBody, "SYSDBA", null, 0);

    // One row of RDB$USER_PRIVILEGES as the spec's FPriv builds it.
    static PrivilegeRow Priv(string user, char priv, string subject, int? subjectType = 0, int? userType = 8,
        string? field = null, bool grant = false, string? grantor = "SYSDBA") =>
        new(user, priv, subject, subjectType, userType, field, grant, grantor);

    // ---- the object skips ----

    [Fact]
    public void A_bunch_that_throws_is_skipped_and_the_walk_goes_on()
    {
        // The identity column with a default is Tables' fail-loud input: the walk records the skip —
        // the object's file is absent — and the other table comes out whole.
        var snapshot = Snapshot(
            tables:
            [
                Table("BROKEN", Col("ID", table: "BROKEN", type: Bigint(), identity: Identity(), @default: "0")),
                Table("GOOD", Col("ID", table: "GOOD")),
            ]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.Equal(["DATABASE.sql", "07_TABLES/GOOD.sql"], dump.Artifacts.Select(a => a.Path).Distinct().ToList());
        Assert.Equal(
            [new Skip("table BROKEN", "table BROKEN column ID is an identity column with a default, which no declaration makes")],
            dump.ObjectsSkipped.ToList());
        Assert.Empty(dump.RowsSkipped);
        Assert.Equal(
            "[WARNING] Skipping table BROKEN: table BROKEN column ID is an identity column with a default, which no declaration makes\n",
            stderr.ToString());
        Assert.False(dump.Complete);
        Assert.Equal("1 object(s) skipped", dump.Describe());
    }

    // ---- the row skips ----

    [Fact]
    public void A_privilege_row_the_grants_layer_cannot_write_is_recorded()
    {
        // A grantee of an unknown kind costs its statement and a skip — the row the catalog has and the
        // output lacks. The Why is the warning's own text; the object itself comes out whole.
        var snapshot = Snapshot(tables: [Table("T", Col("ID"))], privileges: [Priv("X", 'S', "T", userType: 99)]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.Contains(dump.Artifacts, a => a.Path == "07_TABLES/T.sql");
        Assert.Equal([new Skip("privilege on T", "grantee \"X\" of unknown type 99")], dump.RowsSkipped.ToList());
        Assert.Empty(dump.ObjectsSkipped);
        Assert.Equal("[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n", stderr.ToString());
        Assert.False(dump.Complete);
        Assert.Equal("1 privilege skip(s) not dumped", dump.Describe());
    }

    [Fact]
    public void Database_privileges_of_an_unknown_kind_are_one_recorded_row_skip()
    {
        var snapshot = Snapshot(privileges:
        [
            Priv("U", 'S', "X", subjectType: 21),
            Priv("U", 'C', "X", subjectType: 22, userType: null),
        ]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.Equal([new Skip("database-level privileges", "2 of an unknown kind were not dumped")], dump.RowsSkipped.ToList());
        Assert.Equal("[WARNING] 2 database-level privilege(s) of an unknown kind were not dumped\n", stderr.ToString());
        // One record per aggregate, not per row: two unknown rows are one skip.
        Assert.Equal("1 privilege skip(s) not dumped", dump.Describe());
    }

    [Fact]
    public void Both_kinds_of_skip_share_one_summary_line()
    {
        var snapshot = Snapshot(
            tables:
            [
                Table("BROKEN", Col("ID", table: "BROKEN", type: Bigint(), identity: Identity(), @default: "0")),
                Table("T", Col("ID")),
            ],
            privileges: [Priv("X", 'S', "T", userType: 99)]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.Single(dump.ObjectsSkipped);
        Assert.Single(dump.RowsSkipped);
        Assert.False(dump.Complete);
        Assert.Equal("1 object(s) skipped; 1 privilege skip(s) not dumped", dump.Describe());
    }

    [Fact]
    public void A_row_skip_recorded_before_its_object_throws_is_counted_in_both_lists()
    {
        // Review Focus 5's window: the table's grants are appended before its constraint throws, so
        // the walk drops the object and still keeps the row its grants layer could not write — the
        // context's skips ride into the dump whatever happened to the bunch, and the summary reads
        // true either way.
        var snapshot = Snapshot(
            tables: [Table("T", Col("ID"))],
            privileges: [Priv("X", 'S', "T", userType: 99)],
            constraints:
            [
                new ConstraintRecord("T", "CK_T", ConstraintKind.Check, [], null, null, null, null, null, null, null, null, false, false),
            ]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.Equal([new Skip("table T", "constraint CK_T of table T has no check source, and no CHECK is spelled from nothing")],
            dump.ObjectsSkipped.ToList());
        Assert.Equal([new Skip("privilege on T", "grantee \"X\" of unknown type 99")], dump.RowsSkipped.ToList());
        Assert.Equal(
            "[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n"
            + "[WARNING] Skipping table T: constraint CK_T of table T has no check source, and no CHECK is spelled from nothing\n",
            stderr.ToString());
        Assert.False(dump.Complete);
        Assert.Equal("1 object(s) skipped; 1 privilege skip(s) not dumped", dump.Describe());
    }

    // ---- what is no skip ----

    [Fact]
    public void A_package_body_dumped_as_stored_is_a_warning_never_a_skip()
    {
        // RDB$VALID_BODY_FLAG false says the header was altered after the body was written — the body
        // is dumped as stored and nothing is missing, so the run stays complete. R3: the warning is
        // there once after the walk and both of its views — the views re-walk nothing.
        var snapshot = Snapshot(packages: [Package("PKG", hasValidBody: false)]);
        var dump = Collector.Walk(snapshot, Ctx(snapshot));
        Assert.True(dump.Complete);
        Assert.Contains("RECREATE PACKAGE BODY PKG", dump.Script());
        _ = dump.Files();
        Assert.Equal(
            "[WARNING] package \"PKG\"'s header was altered after its body was written; the RECREATE PACKAGE BODY may be refused at apply\n",
            stderr.ToString());
    }

    // ---- the subset walk ----

    [Fact]
    public void A_subset_walk_walks_only_the_entries_it_was_given()
    {
        // The targeted export's walk: the objects asked for, no database file.
        var snapshot = Snapshot(tables: [Table("T", Col("ID"))], roles: [Role("R")]);
        var entries = Categories.Of(snapshot).Where(entry => entry.Key == CategoryKey.Table).ToList();
        var dump = Collector.Walk(snapshot, Ctx(snapshot), entries, preamble: false);
        Assert.Equal(["07_TABLES/T.sql"], dump.Artifacts.Select(a => a.Path).Distinct().ToList());
        Assert.Equal(["07_TABLES/T.sql"], dump.Files().Select(file => file.Path).ToList());
    }

    // ---- the wrappers are the views of one walk ----

    [Fact]
    public void The_wrappers_return_what_the_walk_returned()
    {
        var snapshot = Snapshot(tables: [Table("T", Col("ID"))], roles: [Role("R")],
            privileges: [new PrivilegeRow("U1", 'M', "R", 13, 8, null, false, "SYSDBA")]);
        var ctx = Ctx(snapshot);
        var dump = Collector.Walk(snapshot, ctx);
        Assert.Equal(dump.Artifacts.ToList(), Collector.All(snapshot, ctx).ToList());
        Assert.Equal(dump.Files().ToList(), Collector.Collect(snapshot, ctx).ToList());
        Assert.Equal(dump.Script(), Collector.Script(snapshot, ctx));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Collect_still_refuses_the_case_collision_the_tree_cannot_write()
    {
        // The walk survives it — the refusal is the tree view's, over the claims, naming both owners
        // (R4: --allow-partial does not override it either).
        var snapshot = Snapshot(tables: [Table("my", Col("ID", table: "my")), Table("MY", Col("ID", table: "MY"))]);
        var error = Assert.Throws<CollectorException>(() => Collector.Collect(snapshot, Ctx(snapshot)));
        Assert.Equal("""table MY and table my both write "07_TABLES/MY.sql" and "07_TABLES/my.sql": file paths compare case-insensitively (ADR-0002)""",
            error.Message);
    }
}
