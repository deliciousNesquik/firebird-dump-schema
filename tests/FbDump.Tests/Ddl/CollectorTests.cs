namespace FbDump.Tests;

/// <summary>
/// <see cref="Collector"/> — the snapshot as the tree of files: the database's file first, then the user
/// objects category by category in canonical order, one file's statements rendered as one document. A
/// table's constraints are spliced into its file between its alters and its comments; the engine's roles
/// and collations are no objects of the walk; and two objects whose file paths differ in case only stop
/// the collection — on a file system that keeps no such files apart there is no partial tree to write.
/// Every path comes from the run's own layout — numbered unless the run says otherwise.
/// </summary>
public class CollectorTests : IDisposable
{
    // The walk reaches the Log through the grants layer's warnings; the scope puts the Log back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();

    public CollectorTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose() => log.Dispose();

    // -- inputs --

    // UTF8 is the database's default here; the id is the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);

    // A set whose default collation is not its own, and with a description: an alter and a comment
    // both, written to the database's file.
    static readonly CharacterSetRecord Win1251 = new("WIN1251", 3, "PXW_CYRL", null, "SYSDBA", "the set", 0);

    static CatalogSnapshot Snapshot(DatabaseInfo? db = null, IReadOnlyList<CharacterSetRecord>? sets = null,
        IReadOnlyList<RoleRecord>? roles = null, IReadOnlyList<CollationRecord>? collations = null,
        IReadOnlyList<ExternalFunctionRecord>? udfs = null, IReadOnlyList<GeneratorRecord>? generators = null,
        IReadOnlyList<ExceptionRecord>? exceptions = null, IReadOnlyList<DomainRecord>? domains = null,
        IReadOnlyList<TableRecord>? tables = null, IReadOnlyList<IndexRecord>? indices = null,
        IReadOnlyList<FunctionRecord>? functions = null, IReadOnlyList<ViewRecord>? views = null,
        IReadOnlyList<ProcedureRecord>? procedures = null, IReadOnlyList<PackageRecord>? packages = null,
        IReadOnlyList<TriggerRecord>? triggers = null, IReadOnlyList<ConstraintRecord>? constraints = null,
        IReadOnlyList<PrivilegeRow>? privileges = null) =>
        CatalogSnapshot.Empty with
        {
            DatabaseInfo = db ?? new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
            CharacterSets = sets ?? [Utf8],
            Roles = roles ?? [],
            Collations = collations ?? [],
            ExternalFunctions = udfs ?? [],
            Generators = generators ?? [],
            Exceptions = exceptions ?? [],
            Domains = domains ?? [],
            Tables = tables ?? [],
            Indices = indices ?? [],
            Functions = functions ?? [],
            Views = views ?? [],
            Procedures = procedures ?? [],
            Packages = packages ?? [],
            Triggers = triggers ?? [],
            Constraints = constraints ?? [],
            Privileges = privileges ?? [],
        };

    static IReadOnlyList<(string Path, string Content)> Collect(CatalogSnapshot snapshot, bool stubs = false) =>
        Collector.Collect(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs));

    // The same over the run's own layout — the tree such a run builds records the same one.
    static IReadOnlyList<(string Path, string Content)> Collect(CatalogSnapshot snapshot, Layout layout, bool stubs = false) =>
        Collector.Collect(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs, layout));

    // A type as RDB$FIELDS stores it, by the columns a declaration reads.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, null, null, null, null);

    static DataTypeInfo Integer() => Type(8, 0, 4);

    static DataTypeInfo Varchar(int characters = 10) => Type(37, 0, characters * 4, 0, characters: characters, charset: 4);

    static ColumnRecord Col(string name, DataTypeInfo? type = null, int position = 0, bool notNull = false) =>
        new("T", name, position, "RDB$1", false, type ?? Integer(), null, null, notNull, null, null, null, 0);

    static TableRecord Table(string name = "T", params ColumnRecord[] columns) =>
        new(name, TableRecord.Persistent, null, null, "SYSDBA", null, 0, columns);

    // A constraint as the catalog carries it, by the fields a statement is written from.
    static ConstraintRecord Constraint(string name = "PK_T", string table = "T", ConstraintKind kind = ConstraintKind.PrimaryKey,
        IReadOnlyList<string>? segments = null, string? partnerTable = null, string? partnerConstraint = null,
        IReadOnlyList<string>? partnerSegments = null, string? checkSource = null) =>
        new(table, name, kind, segments ?? [], null, partnerTable, partnerConstraint, partnerSegments, null,
            null, null, checkSource, false, false);

    static RoleRecord Role(string name) => new(name, "SYSDBA", null, 0);

    static CollationRecord Collation(string name = "C") => new(name, 126, 4, null, 1, null, "SYSDBA", null, 0);

    // A legacy UDF returning an INTEGER by value, typed directly (no domain) as the catalog keeps it.
    static ExternalFunctionRecord Udf(string name = "U") =>
        new(name, "ib_udf", "abs", 0, [Arg(0, 0, Integer())], "SYSDBA", null, 0);

    static FunctionArgumentRecord Arg(int position, int? mechanism, DataTypeInfo type) =>
        new("U", position, null, mechanism, type, null, false, null, null, null, null, false, null, null);

    static GeneratorRecord Generator(string name) => new(name, 1, 1, "SYSDBA", null, 0);

    static ExceptionRecord Exception(string name) => new(name, 1, "gone wrong", "SYSDBA", null, 0);

    static DomainRecord Domain(string name) => new(name, Integer(), null, null, null, false, "SYSDBA", null, 0);

    static IndexRecord Index(string name = "IX", string table = "T") =>
        new(name, table, false, false, true, ["ID"], null, null, null, 0);

    // A PSQL function returning an INTEGER: the unnamed argument at position 0, live Firebird 5's shape.
    static FunctionRecord Function(string name = "F") =>
        new(name, "BEGIN END", null, null, false, null, 0, [Arg(0, Integer())], "SYSDBA", null, 0);

    static FunctionArgumentRecord Arg(int position, DataTypeInfo type) =>
        new("F", position, null, null, type, "RDB$1", false, 0, null, null, null, false, null, null);

    static ViewRecord View(string name = "V") => new(name, "SELECT 1 FROM R", null, "SYSDBA", null, 0, []);

    static ProcedureRecord Procedure(string name = "P", string? source = "BEGIN END") =>
        new(name, source, null, null, null, 1, [], [], "SYSDBA", null, 0);

    static PackageRecord Package(string name = "PKG") => new(name, "BEGIN END", "BEGIN END", null, true, "SYSDBA", null, 0);

    // RDB$TRIGGER_TYPE of BEFORE INSERT, on table TBL, as the reader decodes it.
    static TriggerRecord Trigger(string name = "TR") => new(name, "TBL", 1, TriggerTypes.Decode(1), 0, true, "AS\nBEGIN END", null, null, null, null, 0);

    // ---- the walk ----

    // The single script: the run's other view — the artifacts sorted by phase, the stubs of the
    // script's own context on — rendered as one document. It is what the harness's --script writes
    // and what the writer of Phase 4 will.
    [Fact]
    public void The_script_is_the_walk_sorted_by_phase_as_one_document()
    {
        var snapshot = Snapshot(roles: [Role("R")]);
        Assert.Equal("SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n\nCREATE ROLE R;\n",
            Collector.Script(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs: true)));
        // The same string over the list walked once: the script is a view of the walk's artifacts,
        // and the harness --script --artifacts pair walks them a single time.
        var all = Collector.All(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs: true));
        Assert.Equal(Collector.Script(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs: true)), Collector.Script(all));
    }

    [Fact]
    public void The_snapshot_is_walked_in_canonical_category_order_and_the_preamble_leads()
    {
        // One object of every category, the snapshot's lists deliberately not in canonical order.
        var snapshot = Snapshot(
            triggers: [Trigger()],
            procedures: [Procedure()],
            tables: [Table("T", Col("ID"))],
            views: [View()],
            packages: [Package()],
            functions: [Function()],
            indices: [Index()],
            domains: [Domain("D")],
            exceptions: [Exception("E")],
            generators: [Generator("G")],
            udfs: [Udf()],
            collations: [Collation()],
            roles: [Role("R")]);
        Assert.Equal(
        [
            "DATABASE.sql",
            "01_ROLES/R.sql",
            "02_COLLATIONS/C.sql",
            "03_EXTERNAL_FUNCTIONS/U.sql",
            "04_GENERATORS/G.sql",
            "05_EXCEPTIONS/E.sql",
            "06_DOMAINS/D.sql",
            "07_TABLES/T.sql",
            "08_INDICES/IX.sql",
            "09_FUNCTIONS/F.sql",
            "10_VIEWS/V.sql",
            "11_PROCEDURES/P.sql",
            "12_PACKAGES/PKG.sql",
            "13_TRIGGERS/TR.sql",
        ], Collect(snapshot).Select(file => file.Path).ToList());
    }

    [Fact]
    public void The_objects_of_a_category_are_walked_in_ordinal_name_order()
    {
        // Whatever order the catalog came in, one snapshot collects the same bytes every time; the names
        // compare ordinally, so B comes before a whatever a culture puts first.
        var snapshot = Snapshot(roles: [Role("Z"), Role("a"), Role("B")], tables: [Table("B", Col("ID")), Table("A", Col("ID"))]);
        Assert.Equal(
        [
            "DATABASE.sql",
            "01_ROLES/B.sql",
            "01_ROLES/Z.sql",
            "01_ROLES/a.sql",
            "07_TABLES/A.sql",
            "07_TABLES/B.sql",
        ], Collect(snapshot).Select(file => file.Path).ToList());
    }

    [Fact]
    public void The_engine_s_roles_and_collations_are_no_objects_of_the_walk()
    {
        var snapshot = Snapshot(
            roles: [new RoleRecord("RDB$ADMIN", "SYSDBA", null, 1), Role("R")],
            collations: [new CollationRecord("UNICODE", 1, 4, "UNICODE", 1, null, "SYSDBA", null, 1), Collation()]);
        Assert.Equal(
        [
            "DATABASE.sql",
            "01_ROLES/R.sql",
            "02_COLLATIONS/C.sql",
        ], Collect(snapshot).Select(file => file.Path).ToList());
    }

    [Fact]
    public void An_empty_snapshot_is_still_the_databases_file()
    {
        Assert.Equal([("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n")], Collect(Snapshot()));
    }

    // ---- the files ----

    [Fact]
    public void A_files_content_is_its_statements_rendered_as_one_document()
    {
        // Definition, comment, grants — each statement terminated, the blanks between them, LF endings.
        var snapshot = Snapshot(roles: [Role("R") with { Description = "the only role" }],
            privileges: [new PrivilegeRow("U1", 'M', "R", 13, 8, null, false, "SYSDBA")]);
        Assert.Equal(
        [
            ("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n"),
            ("01_ROLES/R.sql", "CREATE ROLE R;\n\nCOMMENT ON ROLE R IS 'the only role';\n\nGRANT R TO USER U1;\n"),
        ], Collect(snapshot).ToList());
    }

    [Fact]
    public void A_psql_file_is_one_set_term_block_around_its_statements()
    {
        var snapshot = Snapshot(procedures: [Procedure("P", "BEGIN\n  B = 1;\nEND")]);
        Assert.Equal(
        [
            ("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n"),
            ("11_PROCEDURES/P.sql",
                "SET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE P\nAS\nBEGIN\n  B = 1;\nEND\n^\n\nSET TERM ; ^\n"),
        ], Collect(snapshot).ToList());
    }

    [Fact]
    public void A_tables_constraints_stand_between_its_alters_and_its_comments()
    {
        // The kind order the script applies in — keys, then checks, then foreign keys, the names ordinal
        // within a kind; NOT NULL is the column's definition, and the constraint made from it never
        // reaches the file.
        var snapshot = Snapshot(
            tables: [Table("T", Col("ID", notNull: true), Col("V", Varchar(), 1)) with { Description = "the table" }],
            constraints:
            [
                Constraint("Z_FK", kind: ConstraintKind.ForeignKey, segments: ["V"], partnerTable: "P",
                    partnerConstraint: "PK_P", partnerSegments: ["ID"]),
                Constraint("A_CK", kind: ConstraintKind.Check, checkSource: "CHECK (V <> '')"),
                Constraint("B_UQ", kind: ConstraintKind.Unique, segments: ["V"]),
                Constraint("ID", kind: ConstraintKind.NotNull),
                // Two constraints of one kind keep out of each other's way between dumps: the names ordinal.
                Constraint("A_UQ", kind: ConstraintKind.Unique, segments: ["ID"]),
                Constraint("PK_T", segments: ["ID"]),
            ]);
        Assert.Equal(
        [
            ("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n"),
            ("07_TABLES/T.sql",
                "CREATE TABLE T (\n  ID INTEGER NOT NULL,\n  V VARCHAR(10)\n);\n\n"
                + "ALTER TABLE T ADD CONSTRAINT PK_T PRIMARY KEY (ID);\n\n"
                + "ALTER TABLE T ADD CONSTRAINT A_UQ UNIQUE (ID);\n\n"
                + "ALTER TABLE T ADD CONSTRAINT B_UQ UNIQUE (V);\n\n"
                + "ALTER TABLE T ADD CONSTRAINT A_CK CHECK (V <> '');\n\n"
                + "ALTER TABLE T ADD CONSTRAINT Z_FK FOREIGN KEY (V) REFERENCES P (ID) ON DELETE NO ACTION ON UPDATE NO ACTION;\n\n"
                + "COMMENT ON TABLE T IS 'the table';\n"),
        ], Collect(snapshot).ToList());
    }

    [Fact]
    public void A_table_whose_constraints_are_only_not_null_ones_has_none_spliced()
    {
        var snapshot = Snapshot(tables: [Table("T", Col("ID", notNull: true))],
            constraints: [Constraint("ID", kind: ConstraintKind.NotNull)]);
        Assert.Equal(
        [
            ("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n"),
            ("07_TABLES/T.sql", "CREATE TABLE T (\n  ID INTEGER NOT NULL\n);\n"),
        ], Collect(snapshot).ToList());
    }

    [Fact]
    public void The_script_mode_stubs_a_psql_routine_before_its_body()
    {
        var snapshot = Snapshot(procedures: [Procedure("P", "BEGIN\n  B = 1;\nEND")]);
        Assert.Equal(
        [
            ("DATABASE.sql", "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n"),
            ("11_PROCEDURES/P.sql",
                "SET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE P\nAS\nBEGIN END\n^\n\n"
                + "CREATE OR ALTER PROCEDURE P\nAS\nBEGIN\n  B = 1;\nEND\n^\n\nSET TERM ; ^\n"),
        ], Collect(snapshot, stubs: true).ToList());
    }

    [Fact]
    public void The_artifacts_of_the_run_are_the_preambles_then_the_walks()
    {
        // The flat list the single script sorts by phase (and the tree groups per file): the database
        // file's artifacts first, then every category in canonical order.
        var snapshot = Snapshot(roles: [Role("R")], tables: [Table("T", Col("ID"))]);
        var artifacts = Collector.All(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword));
        Assert.Equal(
        [
            new Artifact("DATABASE.sql", "SET SQL DIALECT 3", Phase.Dialect),
            new Artifact("DATABASE.sql", "-- Default character set: UTF8", Phase.Dialect),
            new Artifact("01_ROLES/R.sql", "CREATE ROLE R", Phase.Role),
            new Artifact("07_TABLES/T.sql", "CREATE TABLE T (\n  ID INTEGER\n)", Phase.Table),
        ], artifacts.ToList());
    }

    // ---- the one failure ----

    [Fact]
    public void Two_objects_whose_paths_differ_in_case_only_stop_the_collection()
    {
        // Quoted identifiers make MY and my two tables; on a file system that keeps no such files apart
        // there is no tree to write — the collection fails naming both, and nothing is written.
        var snapshot = Snapshot(tables: [Table("my", Col("ID")), Table("MY", Col("ID"))]);
        var error = Assert.Throws<CollectorException>(() => Collect(snapshot));
        Assert.Equal("""table MY and table my both write "07_TABLES/MY.sql" and "07_TABLES/my.sql": file paths compare case-insensitively (ADR-0002)""",
            error.Message);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_paths_are_claimed_before_anything_is_grouped_so_a_collision_writes_nothing()
    {
        // A table bunch claims its file once for all its artifacts; the constraint statements share it
        // with the table's own and collide with no one.
        var snapshot = Snapshot(tables: [Table("T", Col("ID", notNull: true))],
            constraints: [Constraint("PK_T", segments: ["ID"]), Constraint("ID", kind: ConstraintKind.NotNull)]);
        Assert.Single(Collect(snapshot), file => file.Path == "07_TABLES/T.sql");
    }

    // ---- the run's layout ----

    [Fact]
    public void The_flat_layout_names_every_file_after_its_object()
    {
        // One object of every category, under the flat preset: no directories, "{name}.{type}.sql" —
        // and the canonical walk order keeps leading.
        var snapshot = Snapshot(
            triggers: [Trigger()],
            procedures: [Procedure()],
            tables: [Table("T", Col("ID"))],
            views: [View()],
            packages: [Package()],
            functions: [Function()],
            indices: [Index()],
            domains: [Domain("D")],
            exceptions: [Exception("E")],
            generators: [Generator("G")],
            udfs: [Udf()],
            collations: [Collation()],
            roles: [Role("R")]);
        Assert.Equal(
        [
            "DATABASE.sql",
            "R.role.sql",
            "C.collation.sql",
            "U.external_function.sql",
            "G.generator.sql",
            "E.exception.sql",
            "D.domain.sql",
            "T.table.sql",
            "IX.index.sql",
            "F.function.sql",
            "V.view.sql",
            "P.procedure.sql",
            "PKG.package.sql",
            "TR.trigger.sql",
        ], Collect(snapshot, Layout.Preset("flat")).Select(file => file.Path).ToList());
    }

    [Fact]
    public void A_custom_layout_moves_the_table_its_constraints_the_index_and_the_preamble()
    {
        // The run's own layout, over the plain base: the table and its constraints' artifacts stay one
        // file — the constraints read the run's layout through the same context — and the character
        // set's alter and comment follow the database file to its renamed name.
        var layout = LayoutLoader.FromToml(
            "base = \"plain\"\ndatabase = \"00_DATABASE.sql\"\n[dirs]\ntable = \"Таблицы\"\n[files]\nindex = \"{name}.index.sql\"",
            "t");
        var snapshot = Snapshot(
            sets: [Win1251],
            tables: [Table("T", Col("ID"))],
            indices: [Index()],
            constraints: [Constraint("PK_T", segments: ["ID"])]);
        Assert.Equal(
        [
            ("00_DATABASE.sql",
                "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n\n"
                + "ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL;\n\n"
                + "COMMENT ON CHARACTER SET WIN1251 IS 'the set';\n"),
            ("Таблицы/T.sql",
                "CREATE TABLE T (\n  ID INTEGER\n);\n\n"
                + "ALTER TABLE T ADD CONSTRAINT PK_T PRIMARY KEY (ID);\n"),
            ("INDICES/IX.index.sql", "CREATE INDEX IX ON T (ID);\n"),
        ], Collect(snapshot, layout).ToList());
    }

    [Fact]
    public void The_collision_message_carries_the_paths_of_the_run_s_own_layout()
    {
        // The same refusal under the plain preset: the paths it names are the run's own.
        var snapshot = Snapshot(tables: [Table("my", Col("ID")), Table("MY", Col("ID"))]);
        var error = Assert.Throws<CollectorException>(() => Collect(snapshot, Layout.Preset("plain")));
        Assert.Equal("""table MY and table my both write "TABLES/MY.sql" and "TABLES/my.sql": file paths compare case-insensitively (ADR-0002)""",
            error.Message);
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_run_without_a_layout_is_numbered()
    {
        Assert.Equal(Layout.Preset("numbered"), DdlContext.For(Snapshot(), null).Layout);
    }
}
