namespace FirebirdDumpSchema;

/// <summary>
/// The grants of one object, appended to its artifacts after its comments: every GRANT the grants layer
/// writes for the object (<see cref="GrantRenderer.RenderGrants"/>), in its order, each a plain statement
/// of its own in the object's file (<see cref="Phase.Grant"/>). Every generator that owns grants — a role,
/// a sequence, an exception, a UDF, a table, a procedure, a function, a view, a package — goes through
/// here, so the file of an object is the same the category over: definition, comments, grants.
/// </summary>
internal static class Grants
{
    /// <summary>
    /// Appends the grants on <paramref name="name"/> in the namespace <paramref name="ns"/> — one of
    /// <see cref="GrantNamespace"/> — to the object's artifacts.
    /// <paramref name="owner"/> is the object's owner: the owner's own privileges are implicit and are left
    /// out by the grants layer, and null when the owner is not known writes them all.
    /// </summary>
    public static void Append(List<Artifact> artifacts, string path, DdlContext ctx, string ns, string name, string? owner)
    {
        var statements = GrantRenderer.RenderGrants(ctx.Grants().ForObject(ns, name), ns, Ident.Quote(name, ctx.IsKeyword), owner, ctx.IsKeyword, ctx.skips);
        foreach (var statement in statements)
        {
            artifacts.Add(new Artifact(path, statement, Phase: Phase.Grant));
        }
    }
}
