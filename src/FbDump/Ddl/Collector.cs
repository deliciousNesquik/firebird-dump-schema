namespace FbDump;

/// <summary>
/// The one failure collecting raises itself: two objects' files share a path but for the case of its
/// letters — on a file system that keeps no such files apart there is no tree to write (ADR-0002). The
/// collection stops; nothing is written. Phase 4's CLI turns this into the incomplete-result exit.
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
internal static class Categories
{
    /// <summary>One object of the walk: its category, its name, and the generator of its artifacts.</summary>
    /// <param name="Generate">The artifacts of the object's file — a pure function of the context.</param>
    internal readonly record struct Entry(CategoryKey Key, string Name, Func<DdlContext, IReadOnlyList<Artifact>> Generate);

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
/// The snapshot as the engine's output, in walk order — the database's file first (<see
/// cref="DatabasePreamble"/>), then the walk (<see cref="Categories.Of"/>) bunch by bunch, one object's
/// artifacts after another's. Everything the run writes is one of two views over it: the single script is
/// this list sorted by phase (<see cref="All"/>), the tree is it grouped per file (<see cref="Collect"/>).
/// A bunch claims its paths before any of it is grouped, so two objects whose paths differ in case only
/// stop the collection with a <see cref="CollectorException"/> and nothing grouped; one object's bunch
/// claims its file once, however many of its statements share it — a table's and its constraints' do. A
/// file's content is its statements as <see cref="Renderer.Render"/> writes them — one document,
/// terminators and SET TERM blocks in, LF endings — in the file's own order: the tree keeps each object's
/// order; only the single script sorts by phase, and that is no file's.
/// </summary>
public static class Collector
{
    /// <summary>
    /// Every artifact of the run, in walk order: the whole engine's output, canonical, so the list
    /// compares equal as a whole between one dump and the re-dump of what it built.
    /// </summary>
    public static IReadOnlyList<Artifact> All(CatalogSnapshot snapshot, DdlContext ctx) =>
        Walk(snapshot, ctx).SelectMany(bunch => bunch.Artifacts).ToList();

    /// <summary>
    /// The run as the single script: the artifacts of one <see cref="All"/> walk sorted by phase —
    /// stable, so the objects keep the walk's order within a phase — and rendered as one document, in
    /// the apply order. The stubs are the caller's: the script's run makes them on, which breaks the
    /// routines' call cycles (<see cref="DdlContext.For"/> takes the switch).
    /// </summary>
    public static string Script(CatalogSnapshot snapshot, DdlContext ctx) => Script(All(snapshot, ctx));

    /// <summary>The same script over an artifact list already walked: one walk for every view of it.</summary>
    public static string Script(IReadOnlyList<Artifact> artifacts) =>
        Renderer.Render(artifacts.OrderBy(artifact => artifact.Phase)
            .Select(artifact => new Statement(artifact.Sql, artifact.Psql)));

    /// <summary>
    /// Every file of the tree, in walk order, as its path and its rendered content. The context is the
    /// tree's own: <c>Stubs</c> off (<see cref="DdlContext.For"/>'s default — the single script's run
    /// builds a second, stubs-on context for <see cref="Script"/>), for a tree keeps one definition
    /// per routine.
    /// </summary>
    /// <exception cref="CollectorException">Two objects' file paths differ in case only.</exception>
    public static IReadOnlyList<(string Path, string Content)> Collect(CatalogSnapshot snapshot, DdlContext ctx)
    {
        var files = new List<(string Path, List<Statement> Statements)>();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        var claims = new Dictionary<string, (string Path, string Owner)>(StringComparer.Ordinal);

        foreach (var (owner, artifacts) in Walk(snapshot, ctx))
        {
            var paths = artifacts.Select(a => a.Path).Distinct(StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                var key = path.ToLowerInvariant();
                if (claims.TryGetValue(key, out var claim))
                {
                    throw new CollectorException(
                        $"{claim.Owner} and {owner} both write \"{claim.Path}\" and \"{path}\": file paths compare case-insensitively (ADR-0002)");
                }
            }
            foreach (var path in paths)
            {
                claims[path.ToLowerInvariant()] = (path, owner);
            }
            foreach (var artifact in artifacts)
            {
                if (!at.TryGetValue(artifact.Path, out var index))
                {
                    files.Add((artifact.Path, []));
                    at[artifact.Path] = files.Count - 1;
                    index = files.Count - 1;
                }
                files[index].Statements.Add(new Statement(artifact.Sql, artifact.Psql));
            }
        }
        return files.Select(file => (file.Path, Renderer.Render(file.Statements))).ToList();
    }

    // The run's output, one object's artifacts at a time, each with the name it fails by: the database
    // file's first, then every category in canonical order.
    static IEnumerable<(string Owner, IReadOnlyList<Artifact> Artifacts)> Walk(CatalogSnapshot snapshot, DdlContext ctx)
    {
        yield return ("database", DatabasePreamble.Database(snapshot, ctx));
        foreach (var entry in Categories.Of(snapshot))
        {
            yield return ($"{Layout.CategoryKeys[(int)entry.Key]} {entry.Name}", entry.Generate(ctx));
        }
    }
}
