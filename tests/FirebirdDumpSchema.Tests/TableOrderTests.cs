namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The apply order of the tables, and what no order can take. The plan is the name order wherever no
/// computed-column dependency forces a change — byte for byte what every release wrote — and moves a
/// table only when a dependency blocks it: the read table stands before its readers. What the order
/// cannot place is a computed-columns loop (or a table that reads one), and it keeps its name order.
/// The snapshots are hand-built: the plan is pure, and reads only the tables and the dependency rows.
/// </summary>
public class TableOrderTests
{
    private static TableRecord Table(string name) => new(name, 0, null, null, null, null, null, []);

    private static IReadOnlySet<string> Kept(params string[] names) =>
        names.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static DependencyRecord Reads(string table, string column, string target, int targetType = 0) =>
        new(table, column, target, targetType);

    private static CatalogSnapshot Snapshot(TableRecord[] tables, DependencyRecord[] dependencies)
    {
        var info = new DatabaseInfo(3, null, null, null);
        return new CatalogSnapshot(info, [], [], [], [], [], [], tables, dependencies, [], [], [], [], [], [], [], [], []);
    }

    private static TableOrder.TablePlan Plan(params string[] names)
    {
        var snapshot = Snapshot([.. names.Select(Table)], []);
        var plan = TableOrder.Plan(snapshot);
        Assert.Empty(snapshot.TableDependencies);
        return plan;
    }

    [Fact]
    public void Without_dependencies_the_plan_is_the_name_order()
    {
        var plan = Plan("C", "A", "B");
        Assert.Equal(["A", "B", "C"], plan.Ordered.Select(table => table.Name));
        Assert.Equal([], plan.Unplaced.Select(table => table.Name));
    }

    [Fact]
    public void A_dependency_moves_the_reader_behind_its_read()
    {
        var snapshot = Snapshot([Table("A"), Table("Z")], [Reads("A", "X", "Z")]);
        Assert.Equal(["Z", "A"], TableOrder.Plan(snapshot).Ordered.Select(table => table.Name));
    }

    [Fact]
    public void A_table_between_the_pair_stays_where_it_was()
    {
        // A reads Z; M sits between them in the name order and has no dependencies: it stays first,
        // the read table moves to its reader, and nothing else shifts.
        var snapshot = Snapshot([Table("M"), Table("Z"), Table("A")], [Reads("A", "X", "Z")]);
        Assert.Equal(["M", "Z", "A"], TableOrder.Plan(snapshot).Ordered.Select(table => table.Name));
    }

    [Fact]
    public void A_chain_orders_its_links()
    {
        var snapshot = Snapshot([Table("A"), Table("B"), Table("C")], [Reads("B", "X", "A"), Reads("C", "X", "B")]);
        Assert.Equal(["A", "B", "C"], TableOrder.Plan(snapshot).Ordered.Select(table => table.Name));

        // The same chain, spelled backwards: the order comes out the same, link by link.
        var backwards = Snapshot([Table("A"), Table("B"), Table("C")], [Reads("A", "X", "C"), Reads("C", "X", "B")]);
        Assert.Equal(["B", "C", "A"], TableOrder.Plan(backwards).Ordered.Select(table => table.Name));
    }

    [Fact]
    public void A_self_read_is_no_dependency()
    {
        var snapshot = Snapshot([Table("A"), Table("B")], [Reads("A", "X", "A")]);
        Assert.Equal(["A", "B"], TableOrder.Plan(snapshot).Ordered.Select(table => table.Name));
    }

    [Fact]
    public void A_loop_keeps_its_tables_in_name_order_and_names_them_unplaced()
    {
        var snapshot = Snapshot([Table("A"), Table("B"), Table("C")], [Reads("A", "X", "B"), Reads("B", "Y", "A")]);
        var plan = TableOrder.Plan(snapshot);
        // The loop ends the ordering: the whole plan is the name order, and the loop's tables are named.
        Assert.Equal(["A", "B", "C"], plan.Ordered.Select(table => table.Name));
        Assert.Equal(["A", "B"], plan.Unplaced.Select(table => table.Name));
    }

    [Fact]
    public void A_table_reading_a_loop_is_unplaced_with_it()
    {
        var snapshot = Snapshot([Table("A"), Table("B"), Table("D")], [Reads("A", "X", "B"), Reads("B", "Y", "A"), Reads("D", "X", "A")]);
        var plan = TableOrder.Plan(snapshot);
        Assert.Equal(["A", "B", "D"], plan.Unplaced.Select(table => table.Name));
    }

    // ---- the warnings ----

    [Fact]
    public void A_reference_to_a_table_the_selection_left_out_warns_with_the_pair()
    {
        var snapshot = Snapshot([Table("A"), Table("Z")], [Reads("A", "TOTAL", "Z")]);
        var warnings = TableOrder.Warnings(snapshot, Kept("A"));

        var warning = Assert.Single(warnings);
        Assert.Contains("computed column A.TOTAL reads table Z", warning);
        Assert.Contains("which the selection left out of the dump", warning);
        Assert.Contains("unless Z exists there", warning);
    }

    [Fact]
    public void A_reference_to_a_kept_table_warns_of_nothing()
    {
        var snapshot = Snapshot([Table("A"), Table("Z")], [Reads("A", "TOTAL", "Z")]);
        Assert.Equal([], TableOrder.Warnings(snapshot, Kept("A", "Z")));
    }

    [Fact]
    public void A_reference_to_a_view_warns_that_views_come_after_tables()
    {
        var snapshot = Snapshot([Table("A")], [Reads("A", "TOTAL", "V", targetType: 1)]);
        var warning = Assert.Single(TableOrder.Warnings(snapshot, Kept("A")));
        Assert.Contains("reads view V", warning);
        Assert.Contains("views are created after tables", warning);
        Assert.DoesNotContain("left out", warning);
    }

    [Fact]
    public void The_loop_warns_once_with_its_pairs_and_nothing_else()
    {
        var snapshot = Snapshot([Table("A"), Table("B"), Table("C")], [Reads("A", "X", "B"), Reads("B", "Y", "A")]);
        var warnings = TableOrder.Warnings(snapshot, Kept("A", "B", "C"));

        var warning = Assert.Single(warnings);
        Assert.Contains("no table order can apply", warning);
        Assert.Contains("A.X reads B, B.Y reads A", warning);
        Assert.Contains("add the columns by hand once the tables exist", warning);
    }

    [Fact]
    public void A_reference_from_a_table_the_selection_left_out_is_silent()
    {
        var snapshot = Snapshot([Table("A"), Table("Z")], [Reads("A", "TOTAL", "Z")]);
        Assert.Equal([], TableOrder.Warnings(snapshot, Kept("Z")));
    }
}
