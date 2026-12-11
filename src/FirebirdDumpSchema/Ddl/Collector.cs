namespace FirebirdDumpSchema;

/// <summary>
/// The one failure the tree view raises itself: two objects' files share a path but for the case of its
/// letters — on a file system that keeps no such files apart there is no tree to write (ADR-0002), and
/// a tree with one of the two is a false record either way. Nothing is written; the CLI maps it to the
/// incomplete-result exit (<see cref="ExitCode.Incomplete"/>), and <c>--allow-partial</c> does not
/// override it.
/// </summary>
public sealed class CollectorException(string message) : Exception(message);

/// <summary>
/// What each category of the snapshot holds and how its DDL is made — the one table of the DDL engine's
/// walk, in canonical category order: the user objects of the kind, the engine's roles and collations
/// among them left to the database file (<see cref="DatabasePreamble"/>), the names ordinal within the
/// category whatever order the catalog came in — one snapshot walks the same way every time — and each
/// object with its generator: the artifacts of its file from a <see cref="DdlContext"/>. A table's
/// constraints are the table's: spliced into its artifacts between its alters and its comments, kind
/// before name (a key, then a check, then a foreign key — the order the script applies them in, and the
/// file keeps). A NOT NULL constraint is the column's definition, and one that reaches this far is the
/// bug <see cref="Constraints"/> fails loudly on.
/// </summary>
public static class Categories
{
    /// <summary>One object of the walk: its category, its name, and the generator of its artifacts.</summary>
    /// <param name="Generate">The artifacts of the object's file — a pure function of the context.</param>
    public readonly record struct Entry(CategoryKey Key, string Name, Func<DdlContext, IReadOnlyList<Artifact>> Generate);

    /// <summary>
    /// The (grant namespace, name) pairs of the entries that own grants — the subjects to forget when
    /// the walk does not take an object: its privileges are then silently nobody's business, not a
    /// system-object report. The mapping is the buckets' own — the same namespaces the generators
    /// hand to <see cref="Grants.Append"/>.
    /// </summary>
    internal static IReadOnlyList<(string Namespace, string Name)> GrantSubjectsOf(IEnumerable<Entry> entries) =>
        entries.Select(entry => (Namespace: NamespaceOf(entry.Key), entry.Name))
            .Where(pair => pair.Namespace is not null)
            .Select(pair => (pair.Namespace!, pair.Name))
            .ToList();

    static string? NamespaceOf(CategoryKey key) => key switch
    {
        CategoryKey.Role => GrantNamespace.Role,
        CategoryKey.ExternalFunction or CategoryKey.Function => GrantNamespace.Function,
        CategoryKey.Generator => GrantNamespace.Generator,
        CategoryKey.Exception => GrantNamespace.Exception,
        CategoryKey.Table or CategoryKey.View => GrantNamespace.Relation,
        CategoryKey.Procedure => GrantNamespace.Procedure,
        CategoryKey.Package => GrantNamespace.Package,
        _ => null, // collations, domains, indices and triggers carry no grant namespace
    };

    /// <summary>Every object of the snapshot the dump writes, category by category in canonical order.</summary>
    public static IReadOnlyList<Entry> Of(CatalogSnapshot snapshot)
    {
        var entries = new List<Entry>();
        foreach (var r in Ordered(snapshot.Roles, r => r.Name, user: true))
        {
            entries.Add(new Entry(CategoryKey.Role, r.Name, ctx => SimpleCategories.Role(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Collations, r => r.Name, user: true))
        {
            entries.Add(new Entry(CategoryKey.Collation, r.Name, ctx => SimpleCategories.Collation(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.ExternalFunctions, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.ExternalFunction, r.Name, ctx => SimpleCategories.Udf(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Generators, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Generator, r.Name, ctx => SimpleCategories.Generator(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Exceptions, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Exception, r.Name, ctx => SimpleCategories.Exception(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Domains, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Domain, r.Name, ctx => Domains.Domain(r, ctx)));
        }
        foreach (var t in Ordered(snapshot.Tables, t => t.Name))
        {
            var constraints = ConstraintsOf(t.Name, snapshot.Constraints);
            entries.Add(new Entry(CategoryKey.Table, t.Name, ctx => WithConstraints(t, constraints, ctx)));
        }
        foreach (var r in Ordered(snapshot.Indices, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Index, r.Name, ctx => Indices.Index(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Functions, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Function, r.Name, ctx => Routines.Function(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Views, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.View, r.Name, ctx => ViewsPackagesTriggers.View(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Procedures, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Procedure, r.Name, ctx => Routines.Procedure(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Packages, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Package, r.Name, ctx => ViewsPackagesTriggers.Package(r, ctx)));
        }
        foreach (var r in Ordered(snapshot.Triggers, r => r.Name))
        {
            entries.Add(new Entry(CategoryKey.Trigger, r.Name, ctx => ViewsPackagesTriggers.Trigger(r, ctx)));
        }
        return entries;
    }

    // The category's objects, names ordinal; the engine's own where the snapshot keeps them among the
    // user's — the roles and the collations — are the database file's business, not an object's.
    static IReadOnlyList<T> Ordered<T>(IEnumerable<T> items, Func<T, string> name, bool user = false) =>
        (user ? items.Where(IsUser) : items).OrderBy(name, StringComparer.Ordinal).ToList();

    static bool IsUser<T>(T item) => item is not null && !IsSystem(item);

    static bool IsSystem(object item) => item switch
    {
        RoleRecord r => r.IsSystem,
        CollationRecord c => c.IsSystem,
        _ => false,
    };

    // The table's constraints: a key, then a check, then a foreign key, the names ordinal within a kind —
    // the enum's own order is the kinds' canonical one, and NOT NULL is no constraint of the file.
    static IReadOnlyList<ConstraintRecord> ConstraintsOf(string table, IReadOnlyList<ConstraintRecord> constraints) =>
        constraints.Where(c => c.RelationName == table && c.Kind != ConstraintKind.NotNull)
            .OrderBy(c => c.Kind).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();

    // The table's artifacts with its constraints spliced in ahead of its comments and grants, which
    // Tables.Table put last — the file reads definition, alters, constraints, comments, grants.
    static IReadOnlyList<Artifact> WithConstraints(TableRecord t, IReadOnlyList<ConstraintRecord> constraints, DdlContext ctx)
    {
        var artifacts = Tables.Table(t, t.Columns, ctx).ToList();
        if (constraints.Count > 0)
        {
            var at = artifacts.FindIndex(a => a.Phase >= Phase.Comment);
            artifacts.InsertRange(at < 0 ? artifacts.Count : at, constraints.SelectMany(c => Constraints.Constraint(c, ctx)));
        }
        return artifacts;
    }
}

/// <summary>
/// The snapshot as the engine's output, walked once — the run's unit. The walk takes the database's file
/// first (<see cref="DatabasePreamble"/>) and then the objects (<see cref="Categories.Of"/>) bunch by
/// bunch, and one bunch's failure drops the bunch and nothing else: the walk catches, warns
/// <c>Skipping {owner}: …</c>, records a <see cref="Skip"/> and goes on (the Python 1.x rule — one
/// object must not sink the run; the exit code makes it visible). What it wrote and what it dropped is
/// one <see cref="Dump"/>, whose script and tree are two pure views of the one walk — the walk's
/// warnings are emitted once because nothing else walks. <see cref="All"/>, <see cref="Collect"/> and
/// <see cref="Script(CatalogSnapshot, DdlContext)"/> are the old shapes, one line over the walk each.
/// </summary>
public static class Collector
{
    /// <summary>
    /// One walk over the whole snapshot: the database's file first, then every category in canonical
    /// order. What the run wrote and what it dropped comes back as one <see cref="Dump"/>; the rows
    /// the grants layer could not write ride on the context and are copied into the dump at the
    /// walk's end. The context accumulates row skips across walks, so a context is built per walk —
    /// the CLI and the harness already do.
    /// </summary>
    public static Dump Walk(CatalogSnapshot snapshot, DdlContext ctx) =>
        Walk(snapshot, ctx, Categories.Of(snapshot), preamble: true);

    /// <summary>
    /// One walk over a subset of the objects — the targeted export's: the entries asked for, the
    /// database's file only when <paramref name="preamble"/> says so. The order is the caller's to keep:
    /// a targeted export walks the matches in the walk's own order.
    /// </summary>
    internal static Dump Walk(CatalogSnapshot snapshot, DdlContext ctx, IReadOnlyList<Categories.Entry> entries, bool preamble)
    {
        var bunches = new List<(string Owner, IReadOnlyList<Artifact> Artifacts)>();
        var objectsSkipped = new List<Skip>();

        // The database's bunch first, then every object: a bunch's generator runs under the catch, and
        // one object's failure drops the object and nothing else — the walk goes on, the skip is
        // recorded, and the exit code tells the run what the walk lived through.
        foreach (var (owner, generate) in Bunches(snapshot, ctx, entries, preamble))
        {
            try
            {
                bunches.Add((owner, generate()));
            }
            catch (Exception ex)
            {
                // One line per warning, whatever the provider joined into the message.
                var why = CatalogText.OneLine(ex.Message);
                Log.Warning($"Skipping {owner}: {why}");
                objectsSkipped.Add(new Skip(owner, why));
            }
        }
        return new Dump(bunches, objectsSkipped, ctx.Skips);
    }

    /// <summary>The whole engine's output, in walk order: the artifacts of one <see cref="Walk"/>.</summary>
    public static IReadOnlyList<Artifact> All(CatalogSnapshot snapshot, DdlContext ctx) => Walk(snapshot, ctx).Artifacts;

    /// <summary>
    /// The run as the single script: one <see cref="Walk"/>, its artifacts sorted by phase — stable, so
    /// the objects keep the walk's order within a phase — rendered as one document, in the apply order.
    /// The stubs are the caller's: the script's run makes them on, which breaks the routines' call
    /// cycles (<see cref="DdlContext.For"/> takes the switch).
    /// </summary>
    public static string Script(CatalogSnapshot snapshot, DdlContext ctx) => Walk(snapshot, ctx).Script();

    /// <summary>The same script over an artifact list already walked: one walk for every view of it.</summary>
    public static string Script(IReadOnlyList<Artifact> artifacts) =>
        Renderer.Render(artifacts.OrderBy(artifact => artifact.Phase)
            .Select(artifact => new Statement(artifact.Sql, artifact.Psql)));

    /// <summary>
    /// Every file of the tree, in walk order, as its path and its rendered content — one <see
    /// cref="Walk"/>'s tree view. The context is the tree's own: <c>Stubs</c> off (<see
    /// cref="DdlContext.For"/>'s default — the single script's run builds a second, stubs-on context for
    /// <see cref="Script(CatalogSnapshot, DdlContext)"/>), for a tree keeps one definition per routine.
    /// </summary>
    /// <exception cref="CollectorException">Two objects' file paths differ in case only.</exception>
    public static IReadOnlyList<(string Path, string Content)> Collect(CatalogSnapshot snapshot, DdlContext ctx) =>
        Walk(snapshot, ctx).Files();

    // The run's bunches, each with the name it fails by and its generator not yet run: the database
    // file's first when the walk takes it, then every entry in the order the caller gave.
    static IEnumerable<(string Owner, Func<IReadOnlyList<Artifact>> Generate)> Bunches(
        CatalogSnapshot snapshot, DdlContext ctx, IReadOnlyList<Categories.Entry> entries, bool preamble)
    {
        if (preamble)
        {
            yield return ("database", () => DatabasePreamble.Database(snapshot, ctx));
        }
        foreach (var entry in entries)
        {
            yield return ($"{Layout.CategoryKeys[(int)entry.Key]} {entry.Name}", () => entry.Generate(ctx));
        }
    }
}
