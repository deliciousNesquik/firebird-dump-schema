namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="ListCommand"/> — <c>--list</c>'s data before the CLI prints it (Phase 4): every object the
/// dump writes as its category's canonical snake_case key and its name, the categories in canonical order
/// and the names ordinal within one. The engine's roles and collations are no objects, and neither is
/// what no file of its own has — a constraint, a column.
/// </summary>
public class ListTests
{
    // One object of every category, the snapshot's lists deliberately not in canonical order, and the
    // names of one category deliberately out of order.
    static readonly CatalogSnapshot Snapshot = CatalogSnapshot.Empty with
    {
        DatabaseInfo = new DatabaseInfo(3, null, "UTF8", "SYSDBA"),
        Roles =
        [
            new RoleRecord("RDB$ADMIN", "SYSDBA", null, 1), // the engine's: not a listed object
            new RoleRecord("Z_ROLE", "SYSDBA", null, 0),
            new RoleRecord("A_ROLE", "SYSDBA", null, 0),
        ],
        Collations =
        [
            new CollationRecord("UNICODE", 1, 4, "UNICODE", 1, null, "SYSDBA", null, 1), // the engine's
            new CollationRecord("C2", 126, 4, null, 1, null, "SYSDBA", null, 0),
        ],
        ExternalFunctions = [new ExternalFunctionRecord("UDF_LOWER", "ib_udf", "lower", 0, [], "SYSDBA", null, 0)],
        Generators = [new GeneratorRecord("G1", 1, 1, "SYSDBA", null, 0)],
        Exceptions = [new ExceptionRecord("E1", 1, "gone wrong", "SYSDBA", null, 0)],
        Domains = [new DomainRecord("D1", new DataTypeInfo(8, 0, 4, 0, null, null, null, null, null, null, null),
            null, null, null, false, "SYSDBA", null, 0)],
        Tables =
        [
            new TableRecord("T2", TableRecord.Persistent, null, null, "SYSDBA", null, 0,
                [new ColumnRecord("T2", "ID", 0, "RDB$1", false,
                    new DataTypeInfo(8, 0, 4, 0, null, null, null, null, null, null, null), null, null, true, null, null, null, 0)]),
            new TableRecord("T10", TableRecord.Persistent, null, null, "SYSDBA", null, 0, []),
        ],
        Indices = [new IndexRecord("IX1", "T2", false, false, true, ["ID"], null, null, null, 0)],
        Functions = [new FunctionRecord("F1", "BEGIN END", null, null, false, null, 0, [], "SYSDBA", null, 0)],
        Views = [new ViewRecord("V1", "SELECT 1 FROM T2", null, "SYSDBA", null, 0, [])],
        Procedures = [new ProcedureRecord("P1", "BEGIN END", null, null, null, 1, [], [], "SYSDBA", null, 0)],
        Packages = [new PackageRecord("PKG1", "BEGIN END", null, null, true, "SYSDBA", null, 0)],
        Triggers = [new TriggerRecord("TRG1", "T2", 1, TriggerTypes.Decode(1), 0, true, "AS\nBEGIN END", null, null, null, null, 0)],
        Constraints =
        [
            // A constraint has no file of its own and no line in --list; a NOT NULL one least of all.
            new ConstraintRecord("T2", "PK_T2", ConstraintKind.PrimaryKey, ["ID"], null, null, null, null, null, null, null, null, false, false),
            new ConstraintRecord("T2", "ID", ConstraintKind.NotNull, [], null, null, null, null, null, null, null, null, false, false),
        ],
    };

    [Fact]
    public void The_objects_are_listed_by_category_then_ordinally_by_name()
    {
        Assert.Equal(
        [
            ("role", "A_ROLE"),
            ("role", "Z_ROLE"),
            ("collation", "C2"),
            ("external_function", "UDF_LOWER"),
            ("generator", "G1"),
            ("exception", "E1"),
            ("domain", "D1"),
            ("table", "T10"),
            ("table", "T2"),
            ("index", "IX1"),
            ("function", "F1"),
            ("view", "V1"),
            ("procedure", "P1"),
            ("package", "PKG1"),
            ("trigger", "TRG1"),
        ], ListCommand.Objects(Snapshot));
    }

    [Fact]
    public void An_empty_snapshot_lists_nothing()
    {
        Assert.Empty(ListCommand.Objects(CatalogSnapshot.Empty));
    }

    // --list --type udf: the alias parses to the category, and the listing narrows to it.
    [Fact]
    public void A_type_narrows_the_listing_to_its_category()
    {
        Assert.True(CategoryAliases.TryParse("udf", out var udf));
        Assert.Equal([("external_function", "UDF_LOWER")], ListCommand.Objects(Snapshot, udf));

        Assert.True(CategoryAliases.TryParse("trigger", out var trigger));
        Assert.Equal([("trigger", "TRG1")], ListCommand.Objects(Snapshot, trigger));
    }
}
