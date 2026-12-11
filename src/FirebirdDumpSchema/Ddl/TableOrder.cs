namespace FirebirdDumpSchema;

/// <summary>
/// The tables' apply order, and the warnings the computed columns earn. A computed column whose
/// expression reads another table needs that table to exist first at apply time, and the engine
/// refuses the <c>CREATE TABLE</c> otherwise; the catalog's own dependency rows
/// (<see cref="CatalogSnapshot.TableDependencies"/>, the engine's compiled record of what each
/// expression touches) say which tables read which. <see cref="Plan"/> orders the tables so a read
/// table stands before its readers wherever the name order does not already put it there: Kahn's
/// algorithm over the tables' dependency edges, always taking the first table in name order whose
/// reads are all placed. With no edges the plan is the name order itself — byte for byte what every
/// release before this one wrote — and a table is delayed only when a dependency blocks it. What the
/// algorithm cannot place is in a loop of computed columns (or reads one): those tables keep their
/// name order, and <see cref="Warnings"/> says so — no table order can apply a loop, which is what
/// the future restore tool defers.
/// </summary>
public static class TableOrder
{
    /// <summary>The tables in their apply order, and the ones the order could not place.</summary>
    /// <param name="Ordered">Every table, the dependencies' order where there is one, the name order otherwise.</param>
    /// <param name="Unplaced">
    /// The tables of a computed-columns loop, and the tables that read them: no apply order can take
    /// them, so they keep their name order.
    /// </param>
    public sealed record TablePlan(IReadOnlyList<TableRecord> Ordered, IReadOnlyList<TableRecord> Unplaced);

    /// <summary>Plans the apply order of the snapshot's tables — pure, and silent: the caller warns.</summary>
    public static TablePlan Plan(CatalogSnapshot snapshot)
    {
        // The name order first — the walk's own rule (CatalogMapping sorts the catalog's tables the
        // same way, but a hand-built snapshot in a test need not) — then the dependencies reorder it.
        var tables = snapshot.Tables.OrderBy(table => table.Name, StringComparer.Ordinal).ToList();
        var names = tables.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The edges: a dumped table reading another dumped table. Self-reads are the column's own
        // table, and duplicates are the same read twice — neither orders anything.
        var reads = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in snapshot.TableDependencies)
        {
            if (dependency.TargetType != 0
                || !names.Contains(dependency.Target)
                || !names.Contains(dependency.Table)
                || string.Equals(dependency.Table, dependency.Target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!reads.TryGetValue(dependency.Table, out var targets))
            {
                reads.Add(dependency.Table, targets = []);
            }            if (!targets.Contains(dependency.Target))
            {
                targets.Add(dependency.Target);
            }
        }

        // Kahn, by name order: every pass places the first table whose reads are all placed, and a
        // pass that places nothing means the rest is loops and what reads them. A loop is where the
        // ordering ends: no apply order can take it, so the whole plan falls back to the name order —
        // a partial reorder would move tables without fixing the refusal — and the leftovers are
        // named for the caller to warn about.
        var ordered = new List<TableRecord>(tables.Count);
        var pending = tables.ToList();
        var placedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var progress = true;
        while (progress)
        {
            progress = false;
            for (var i = 0; i < pending.Count; i++)
            {
                var table = pending[i];
                var targets = reads.TryGetValue(table.Name, out var list) ? list : [];
                if (targets.All(placedNames.Contains))
                {
                    ordered.Add(table);
                    placedNames.Add(table.Name);
                    pending.RemoveAt(i);
                    i--;
                    progress = true;
                }
            }
        }
        return pending.Count > 0 ? new TablePlan(tables, pending) : new TablePlan(ordered, []);
    }

    /// <summary>
    /// The warnings of the computed columns over the selection the run keeps: one line per reference
    /// that no apply order can take, and one line per loop. A reference from a table the selection
    /// left out says nothing — what was not dumped cannot be warned about in its name.
    /// </summary>
    /// <param name="keptTables">
    /// The names of the tables this run keeps — after the type narrowing and the filters. The names as
    /// the catalog spells them; the comparison folds the case.
    /// </param>
    public static IReadOnlyList<string> Warnings(CatalogSnapshot snapshot, IReadOnlySet<string> keptTables)
    {
        var plan = Plan(snapshot);
        var placed = plan.Ordered.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unplaced = plan.Unplaced.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var warnings = new List<string>();
        var loopPairs = new List<string>();
        foreach (var dependency in snapshot.TableDependencies)
        {
            // A reference is this run's business when its reader stays in the dump: what the selection
            // left out is left out on purpose, and the type filter narrows the same way.
            if (!keptTables.Contains(dependency.Table))
            {
                continue;
            }
            if (unplaced.Contains(dependency.Table))
            {
                // The reader is in (or behind) a loop: the loop's line names the pairs among the
                // unplaced tables and speaks for every refusal the loop causes.
                if (unplaced.Contains(dependency.Target))
                {
                    loopPairs.Add($"{dependency.Table}.{dependency.Column} reads {dependency.Target}");
                }
                continue;
            }
            if (dependency.TargetType == 1)
            {
                warnings.Add($"computed column {dependency.Table}.{dependency.Column} reads view {dependency.Target}; "
                    + "views are created after tables, so the CREATE TABLE of " + dependency.Table
                    + " is refused at apply; add the column by hand once the view exists");
                continue;
            }
            if (dependency.TargetType == 0)
            {
                if (unplaced.Contains(dependency.Target))
                {
                    // The reader is placed, the read is not: the loop's line speaks for the loop, and
                    // this release leaves a placed reader of a loop table to it.
                    continue;
                }
                if (!keptTables.Contains(dependency.Target))
                {
                    warnings.Add($"computed column {dependency.Table}.{dependency.Column} reads table {dependency.Target}, "
                        + "which the selection left out of the dump; the CREATE TABLE of " + dependency.Table
                        + " is refused at apply unless " + dependency.Target + " exists there");
                }
                // A kept table reading a kept table: the order placed the read first, and a reference
                // to a procedure or a function stays as quiet as it has always been — their phase is
                // this release's follow-up, not its feature.
                continue;
            }
            if (dependency.TargetType == 1)
            {
                warnings.Add($"computed column {dependency.Table}.{dependency.Column} reads view {dependency.Target}; "
                    + "views are created after tables, so the CREATE TABLE of " + dependency.Table
                    + " is refused at apply; add the column by hand once the view exists");
            }
        }
        if (loopPairs.Count > 0)
        {
            warnings.Add("computed columns read each other in a loop no table order can apply: "
                + string.Join(", ", loopPairs)
                + "; the tables keep their name order and the first CREATE TABLE is refused at apply; "
                + "add the columns by hand once the tables exist");
        }
        return warnings;
    }
}
