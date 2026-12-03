using System.Globalization;

namespace FirebirdDumpSchema;

/// <summary>
/// The database's own file — named <c>DATABASE.sql</c> by default (<see cref="LayoutDefaults.DatabaseFile"/>),
/// the one file every dump has: <c>SET SQL DIALECT</c> and the default character set as a comment line, the database's
/// own comment, then every character set's default-collation alter and comment (<see
/// cref="SimpleCategories.CharacterSet"/> over all of the snapshot's sets — an alter is what makes a
/// column's <c>COLLATE</c> resolvable again on a fresh database), and last the privileges that belong to no
/// object: the DDL ones and the database's own, through <see cref="GrantRenderer.RenderDatabaseGrants"/>
/// (a privilege these tables cannot write costs one row in a single warning), and the memberships of the
/// engine's roles, which are dumped as no objects of their own — who holds them is configuration. The
/// artifacts come back sorted by phase, stably, so like stays with like in the order it was generated: the
/// one order a file of mixed phases applies in — the dialect first, a character set's default collation
/// before anything sorts by one, every comment after the definitions, the grants last.
/// </summary>
public static class DatabasePreamble
{
    /// <summary>The artifacts of the database's file.</summary>
    public static IReadOnlyList<Artifact> Database(CatalogSnapshot snapshot, DdlContext ctx)
    {
        var path = ctx.Layout.DatabaseFile;
        var db = snapshot.DatabaseInfo;
        var artifacts = new List<Artifact>
        {
            new(path, $"SET SQL DIALECT {db.Dialect.ToString(CultureInfo.InvariantCulture)}", Phase: Phase.Dialect),
        };
        if (db.DefaultCharsetName is { Length: > 0 } charset)
        {
            artifacts.Add(new Artifact(path, $"-- Default character set: {charset}", Phase: Phase.Dialect));
        }
        if (db.Description is not null)
        {
            // A comment in front of a statement would leave it unterminated: the description is an
            // artifact of its own, like every object's — the database's naming no object after COMMENT ON.
            Comments.Append(artifacts, path, "DATABASE", db.Description);
        }
        // The sets in the name's ordinal order, as the engine's roles below are: the catalog's row order
        // is storage, not a canonical one, and the alters sort by nothing of their own.
        foreach (var set in snapshot.CharacterSets.OrderBy(set => set.Name, StringComparer.Ordinal))
        {
            artifacts.AddRange(SimpleCategories.CharacterSet(set, ctx));
        }

        var (statements, skipped) = GrantRenderer.RenderDatabaseGrants(ctx.Grants().Database, ctx.DatabaseOwner, ctx.IsKeyword);
        foreach (var statement in statements)
        {
            artifacts.Add(new Artifact(path, statement, Phase: Phase.Grant));
        }
        if (skipped > 0)
        {
            // Invariant digits: the count is a number, and this line is written like any other. The
            // count is the run's skip: the rows the catalog has and the output lacks.
            var count = skipped.ToString(CultureInfo.InvariantCulture);
            Log.Warning($"{count} database-level privilege(s) of an unknown kind were not dumped");
            ctx.skips.Add(new Skip("database-level privileges", $"{count} of an unknown kind were not dumped"));
        }

        // Who holds an engine role is configuration, and the memberships are written the walk's way —
        // names ordinal — whatever order the catalog's rows came in.
        foreach (var role in snapshot.Roles.Where(role => role.IsSystem).OrderBy(role => role.Name, StringComparer.Ordinal))
        {
            Grants.Append(artifacts, path, ctx, GrantNamespace.Role, role.Name, role.OwnerName);
        }

        // OrderBy is stable: within a phase, the order the sections were generated in.
        return artifacts.OrderBy(artifact => artifact.Phase).ToList();
    }
}
