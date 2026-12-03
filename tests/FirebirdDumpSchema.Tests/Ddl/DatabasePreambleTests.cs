namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="DatabasePreamble"/> — the database's own file, the one every dump has: <c>SET SQL DIALECT</c>
/// and the default character set as a comment line, the database's comment, every character set's
/// default-collation alter and comment, the privileges of the database itself, and the memberships of the
/// engine's roles, which are dumped as no objects of their own. The strings here are the canonical output
/// of the product (ADR-0002); the list is ordered by phase — the one order a file of mixed phases applies
/// in — so the round-trip of Task 24 meets exactly these.
/// </summary>
public class DatabasePreambleTests : IDisposable
{
    // The preamble reaches the Log through the grants layer's skipped-privilege warning; the scope puts
    // the Log back, the writer captures.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public DatabasePreambleTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- inputs --

    // UTF8 is the database's default here (its default collation is the set's own name: nothing to
    // alter); WIN1251 keeps PXW_CYRL, the seed's declared one; NONE is a set of the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 51, "PXW_CYRL", 1, "SYSDBA", null, 1);
    static readonly CharacterSetRecord None = new("NONE", 1, "NONE", 1, "SYSDBA", null, 1);

    static DdlContext Context(CatalogSnapshot snapshot) => DdlContext.For(snapshot, Keywords.IsKeyword);

    static CatalogSnapshot Snapshot(DatabaseInfo? db = null, IReadOnlyList<CharacterSetRecord>? sets = null,
        IReadOnlyList<RoleRecord>? roles = null, IReadOnlyList<PrivilegeRow>? privileges = null) =>
        CatalogSnapshot.Empty with
        {
            DatabaseInfo = db ?? new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
            CharacterSets = sets ?? [Utf8],
            Roles = roles ?? [],
            Privileges = privileges ?? [],
        };

    // A DDL privilege of Firebird 3 and later: the verb on one object type, to a user, granted by the
    // database's owner — as GRANT CREATE TABLE stores it.
    static PrivilegeRow Ddl(char verb, int subjectType, string grantee) =>
        new(grantee, verb, "", subjectType, 8, null, false, "SYSDBA");

    // A privilege on the database itself — CREATE, ALTER or DROP DATABASE.
    static PrivilegeRow DatabasePrivilege(char verb, string grantee) =>
        new(grantee, verb, "", 21, 8, null, false, "SYSDBA");

    // A membership of a role, the engine's RDB$ADMIN included.
    static PrivilegeRow Member(string role, string grantee, string grantor = "SYSDBA") =>
        new(grantee, 'M', role, 13, 8, null, false, grantor);

    static RoleRecord SystemRole(string name = "RDB$ADMIN") => new(name, "SYSDBA", null, 1);

    static RoleRecord UserRole(string name) => new(name, "SYSDBA", null, 0);

    static Artifact In(string sql, Phase phase) => new("DATABASE.sql", sql, phase, Psql: false);

    // ---- the opening ----

    [Fact]
    public void The_file_opens_with_the_dialect_and_the_default_character_set()
    {
        Assert.Equal(
        [
            In("SET SQL DIALECT 3", Phase.Dialect),
            In("-- Default character set: UTF8", Phase.Dialect),
        ], DatabasePreamble.Database(Snapshot(), Context(Snapshot())));
    }

    [Fact]
    public void A_database_whose_character_set_was_not_read_says_nothing_of_one()
    {
        var snapshot = Snapshot(db: new DatabaseInfo(1, null, null, "SYSDBA"));
        Assert.Equal([In("SET SQL DIALECT 1", Phase.Dialect)], DatabasePreamble.Database(snapshot, Context(snapshot)));
    }

    // ---- the database's own comment ----

    [Fact]
    public void The_databases_comment_is_a_comment_artifact_of_its_own_with_its_quotes_doubled()
    {
        // A comment in front of a statement would leave it unterminated (Artifact.Sql), so the database's
        // description is an artifact of its own, like every object's.
        var snapshot = Snapshot(db: new DatabaseInfo(3, "it's ours", "UTF8", "SYSDBA"));
        Assert.Contains(In("COMMENT ON DATABASE IS 'it''s ours'", Phase.Comment),
            DatabasePreamble.Database(snapshot, Context(snapshot)));
    }

    // ---- the character sets ----

    [Fact]
    public void Only_a_changed_default_collation_is_altered_and_every_character_set_is_asked()
    {
        // The Task 18 rule over all of the snapshot's sets: an alter where a set's default collation is
        // not the set's own (WIN1251 keeps PXW_CYRL), a comment where the catalog keeps a description
        // (UTF8), and nothing where neither. The alters come before the comments: the phase order.
        var snapshot = Snapshot(sets: [Utf8 with { Description = "the default one" }, Win1251, None]);
        Assert.Equal(
        [
            In("SET SQL DIALECT 3", Phase.Dialect),
            In("-- Default character set: UTF8", Phase.Dialect),
            In("ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL", Phase.CharacterSet),
            In("COMMENT ON CHARACTER SET UTF8 IS 'the default one'", Phase.Comment),
        ], DatabasePreamble.Database(snapshot, Context(snapshot)));
    }

    [Fact]
    public void A_set_whose_default_collation_is_its_own_name_is_not_altered()
    {
        var snapshot = Snapshot(sets: [Utf8]);
        Assert.DoesNotContain(DatabasePreamble.Database(snapshot, Context(snapshot)), a => a.Phase == Phase.CharacterSet);
    }

    // ---- the grants ----

    [Fact]
    public void The_privileges_of_the_database_and_the_system_roles_memberships_come_last()
    {
        var snapshot = Snapshot(
            sets: [Utf8],
            roles: [SystemRole(), UserRole("LC_ROLE1")],
            privileges:
            [
                DatabasePrivilege('L', "LC_USER2"),
                Ddl('C', 22, "LC_USER1"),
                DatabasePrivilege('O', "LC_USER2"),
                Member("RDB$ADMIN", "LC_USER3"),
                // Granted by someone who is not the database's owner: written as GRANTED BY.
                new PrivilegeRow("LC_USER3", 'C', "", 22, 8, null, false, "LC_USER2"),
            ]);
        var artifacts = DatabasePreamble.Database(snapshot, Context(snapshot));
        Assert.Equal(
        [
            In("GRANT ALTER DATABASE TO USER LC_USER2", Phase.Grant),
            In("GRANT DROP DATABASE TO USER LC_USER2", Phase.Grant),
            In("GRANT CREATE TABLE TO USER LC_USER1", Phase.Grant),
            In("GRANT CREATE TABLE TO USER LC_USER3 GRANTED BY LC_USER2", Phase.Grant),
            In("GRANT RDB$ADMIN TO USER LC_USER3", Phase.Grant),
        ], artifacts.Skip(artifacts.Count - 5).ToList());
    }

    [Fact]
    public void A_user_roles_membership_belongs_to_the_roles_own_file_not_the_preambles()
    {
        var snapshot = Snapshot(roles: [UserRole("LC_ROLE1")], privileges: [Member("LC_ROLE1", "LC_USER1")]);
        Assert.Equal(
        [
            In("SET SQL DIALECT 3", Phase.Dialect),
            In("-- Default character set: UTF8", Phase.Dialect),
        ], DatabasePreamble.Database(snapshot, Context(snapshot)));
    }

    [Fact]
    public void The_system_roles_memberships_are_sorted_ordinal_like_every_walk()
    {
        // The engine's roles are walked as no objects of their own, and their memberships are written
        // in the walk's own order: names ordinal, whatever order the catalog came in — the order the
        // snapshot's rows are read in is not the script's to keep.
        var snapshot = Snapshot(roles: [SystemRole("RDB$BACKUP"), SystemRole()],
            privileges: [Member("RDB$BACKUP", "LC_USER1"), Member("RDB$ADMIN", "LC_USER3")]);
        Assert.Equal(
        [
            In("GRANT RDB$ADMIN TO USER LC_USER3", Phase.Grant),
            In("GRANT RDB$BACKUP TO USER LC_USER1", Phase.Grant),
        ], DatabasePreamble.Database(snapshot, Context(snapshot)).Where(a => a.Phase == Phase.Grant && a.Sql.StartsWith("GRANT RDB$", StringComparison.Ordinal)).ToList());
    }

    [Fact]
    public void Unreadable_database_privileges_are_counted_in_one_warning()
    {
        // A SELECT stored on a DDL subject is no grant these tables can write: counted, warned of once,
        // never made into a statement that would be wrong.
        var snapshot = Snapshot(privileges: [new PrivilegeRow("U1", 'S', "T", 22, 8, null, false, "SYSDBA")]);
        var artifacts = DatabasePreamble.Database(snapshot, Context(snapshot));
        Assert.DoesNotContain(artifacts, a => a.Phase == Phase.Grant);
        Assert.Equal("[WARNING] 1 database-level privilege(s) of an unknown kind were not dumped\n", stderr.ToString());
    }

    [Fact]
    public void The_unreadable_privileges_are_one_recorded_row_skip_of_the_context()
    {
        // The warning keeps its pinned text; the count becomes the context's Skip, which the walk
        // copies into RowsSkipped.
        var snapshot = Snapshot(privileges: [new PrivilegeRow("U1", 'S', "T", 22, 8, null, false, "SYSDBA")]);
        var ctx = Context(snapshot);
        DatabasePreamble.Database(snapshot, ctx);
        Assert.Equal([new Skip("database-level privileges", "1 of an unknown kind were not dumped")], ctx.Skips.ToList());
    }

    // ---- the whole list ----

    [Fact]
    public void The_whole_file_is_the_artifacts_in_phase_order()
    {
        // Everything at once, in the order the file carries them: the dialect first, the character sets'
        // alter before anything sorts by it, the comments after the definitions, the grants last.
        var snapshot = Snapshot(
            db: new DatabaseInfo(3, "the seed", "UTF8", "SYSDBA"),
            sets: [Utf8 with { Description = "the default one" }, Win1251],
            roles: [SystemRole()],
            privileges: [Ddl('C', 22, "LC_USER1"), Member("RDB$ADMIN", "LC_USER3")]);
        Assert.Equal(
        [
            In("SET SQL DIALECT 3", Phase.Dialect),
            In("-- Default character set: UTF8", Phase.Dialect),
            In("ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL", Phase.CharacterSet),
            In("COMMENT ON DATABASE IS 'the seed'", Phase.Comment),
            In("COMMENT ON CHARACTER SET UTF8 IS 'the default one'", Phase.Comment),
            In("GRANT CREATE TABLE TO USER LC_USER1", Phase.Grant),
            In("GRANT RDB$ADMIN TO USER LC_USER3", Phase.Grant),
        ], DatabasePreamble.Database(snapshot, Context(snapshot)));
        Assert.Equal("", stderr.ToString());
    }
}
