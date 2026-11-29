using System.Globalization;
using System.Text;

namespace FbDump;

/// <summary>
/// The categories whose object is one statement — a role, a sequence, an exception, a collation, a
/// character set's default collation, a legacy UDF. Each generator is a pure function of a record and a
/// <see cref="DdlContext"/>: the artifacts of one object, in the order its file keeps them whatever the
/// layout — the definition, then the comment, then the grants — each with the phase the single script
/// sorts it by. A statement is written without its terminator and is never PSQL here; the renderer adds
/// the rest.
/// <list type="bullet">
/// <item>Identifiers go through <see cref="Ident.Quote"/>; a string is a literal with its quotes doubled
/// and nothing else touched (<see cref="Literal.Quote"/>); a number is written with invariant digits.</item>
/// <item>The path is the numbered preset's — the default layout. A later layer gives the artifacts the
/// run's own layout; nothing here depends on which. A character set has no category of its own: its
/// statement and comment belong to the database file.</item>
/// <item>What the catalog cannot spell — an id the snapshot does not resolve, a type no declaration
/// takes, a UDF without a return — fails with the object's name rather than becoming a statement that
/// would be wrong.</item>
/// </list>
/// </summary>
public static class SimpleCategories
{
    // RDB$COLLATION_ATTRIBUTES: bit 0 PAD SPACE (set) or NO PAD, bit 1 CASE INSENSITIVE, bit 2 ACCENT INSENSITIVE.
    const int PadSpace = 1;
    const int CaseInsensitive = 2;
    const int AccentInsensitive = 4;

    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    // ---- role ----

    /// <summary>
    /// <c>CREATE ROLE</c>, its comment, and the memberships written through the grants layer as
    /// <c>GRANT role TO …</c> — the engine's own memberships and the owner's implicit one left out there.
    /// </summary>
    public static IReadOnlyList<Artifact> Role(RoleRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Role, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var artifacts = new List<Artifact> { new(path, $"CREATE ROLE {name}", Phase: Phase.Role) };
        AppendComment(artifacts, path, "ROLE", name, r.Description);
        AppendGrants(artifacts, path, ctx, GrantNamespace.Role, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- sequence ----

    /// <summary>
    /// <c>CREATE SEQUENCE</c> with <c>START WITH</c> and <c>INCREMENT BY</c> where they are not the
    /// engine's defaults — 1 and 1, which is also what a server that keeps neither (Firebird 3) has. Its
    /// comment, and <c>GRANT USAGE ON SEQUENCE</c>.
    /// </summary>
    public static IReadOnlyList<Artifact> Generator(GeneratorRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Generator, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var sb = new StringBuilder($"CREATE SEQUENCE {name}");
        if (r.InitialValue is long start && start != 1)
        {
            sb.Append(" START WITH ").Append(start.ToString(CultureInfo.InvariantCulture));
        }
        if (r.Increment is int increment && increment != 1)
        {
            sb.Append(" INCREMENT BY ").Append(increment.ToString(CultureInfo.InvariantCulture));
        }
        var artifacts = new List<Artifact> { new(path, sb.ToString(), Phase: Phase.Generator) };
        AppendComment(artifacts, path, "SEQUENCE", name, r.Description);
        AppendGrants(artifacts, path, ctx, GrantNamespace.Generator, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- exception ----

    /// <summary>
    /// <c>CREATE OR ALTER EXCEPTION</c> — the message a literal, its quotes doubled and its line breaks
    /// kept. Its comment, and <c>GRANT USAGE ON EXCEPTION</c>.
    /// </summary>
    public static IReadOnlyList<Artifact> Exception(ExceptionRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Exception, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var artifacts = new List<Artifact>
        {
            new(path, $"CREATE OR ALTER EXCEPTION {name} {Literal.Quote(r.Message)}", Phase: Phase.Exception),
        };
        AppendComment(artifacts, path, "EXCEPTION", name, r.Description);
        AppendGrants(artifacts, path, ctx, GrantNamespace.Exception, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- collation ----

    /// <summary>
    /// <c>CREATE COLLATION … FOR charset</c>, with the base and the attributes that differ from it:
    /// <list type="bullet">
    /// <item><c>FROM base</c> when the stored base is a collation of the character set, <c>FROM EXTERNAL ('name')</c>
    /// when it is not — that is where the engine keeps an external name — and no <c>FROM</c> at all when there
    /// is none or it is the collation's own name: the engine then looks the collation up by its own name,
    /// which is the same thing (LangRef 5.16.1);</item>
    /// <item>of the three attributes, <c>PAD SPACE</c>/<c>NO PAD</c>, <c>CASE INSENSITIVE</c>/<c>CASE SENSITIVE</c>
    /// and <c>ACCENT INSENSITIVE</c>/<c>ACCENT SENSITIVE</c>, each one that the collation has differently from its
    /// base — the others are inherited. A base the database does not know brings what its implementation
    /// brings, taken here to be the usual ones: PAD SPACE, case- and accent-sensitive;</item>
    /// <item>the specific attributes, a literal, when the catalog has them.</item>
    /// </list>
    /// Its comment follows.
    /// </summary>
    /// <exception cref="InvalidOperationException">The character set the collation is of is not in the context.</exception>
    public static IReadOnlyList<Artifact> Collation(CollationRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Collation, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var charset = ctx.CharacterSet(r.CharacterSetId)
            ?? throw new InvalidOperationException(
                $"collation {name} is of character set {Num(r.CharacterSetId)}, which the snapshot does not have");
        var sb = new StringBuilder($"CREATE COLLATION {name} FOR {Ident.Quote(charset.Name, ctx.IsKeyword)}");

        var inherited = PadSpace;
        if (r.BaseCollationName is { Length: > 0 } baseName && !string.Equals(baseName, r.Name, StringComparison.Ordinal))
        {
            sb.Append(" FROM ");
            if (ctx.Collation(baseName, r.CharacterSetId) is { } known)
            {
                sb.Append(Ident.Quote(baseName, ctx.IsKeyword));
                inherited = known.Attributes;
            }
            else
            {
                sb.Append("EXTERNAL (").Append(Literal.Quote(baseName)).Append(')');
            }
        }

        AppendAttribute(sb, r.Attributes, inherited, PadSpace, "PAD SPACE", "NO PAD");
        AppendAttribute(sb, r.Attributes, inherited, CaseInsensitive, "CASE INSENSITIVE", "CASE SENSITIVE");
        AppendAttribute(sb, r.Attributes, inherited, AccentInsensitive, "ACCENT INSENSITIVE", "ACCENT SENSITIVE");
        if (r.SpecificAttributes is { Length: > 0 } specific)
        {
            sb.Append(' ').Append(Literal.Quote(specific));
        }

        var artifacts = new List<Artifact> { new(path, sb.ToString(), Phase: Phase.Collation) };
        AppendComment(artifacts, path, "COLLATION", name, r.Description);
        return artifacts;
    }

    // ---- character set ----

    /// <summary>
    /// <c>ALTER CHARACTER SET … SET DEFAULT COLLATION</c>, only when the default collation is not the
    /// character set's own — the usual state, which says nothing; and the comment, which is the
    /// character set's own and does not depend on the alter. Both go to the database file.
    /// </summary>
    public static IReadOnlyList<Artifact> CharacterSet(CharacterSetRecord r, DdlContext ctx)
    {
        var path = Numbered.DatabaseFile;
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var artifacts = new List<Artifact>();
        if (r.DefaultCollationName is { Length: > 0 } collation && !string.Equals(collation, r.Name, StringComparison.Ordinal))
        {
            artifacts.Add(new(path, $"ALTER CHARACTER SET {name} SET DEFAULT COLLATION {Ident.Quote(collation, ctx.IsKeyword)}",
                Phase: Phase.CharacterSet));
        }
        AppendComment(artifacts, path, "CHARACTER SET", name, r.Description);
        return artifacts;
    }

    // ---- external function ----

    /// <summary>
    /// <c>DECLARE EXTERNAL FUNCTION</c> in one line: the name, the arguments in position order — each its
    /// type (<see cref="UdfTypes.Spell"/>) and the way it is passed (<see cref="UdfTypes.Mechanism"/>) —
    /// then <c>RETURNS</c>, <c>ENTRY_POINT</c> and <c>MODULE_NAME</c>, the last two literals. The return is
    /// the argument at position 0; <c>RETURNS PARAMETER n</c> when <c>RDB$RETURN_ARGUMENT</c> names a
    /// parameter; and a returned BLOB, which the engine stores as the argument after the last parameter
    /// and points <c>RDB$RETURN_ARGUMENT</c> at. Its comment — <c>COMMENT ON FUNCTION</c>, the form
    /// <c>COMMENT ON</c> takes for a UDF — and <c>GRANT EXECUTE ON FUNCTION</c> follow.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The function has no return argument, or its return names a parameter it does not have, or an argument cannot be spelled.
    /// </exception>
    public static IReadOnlyList<Artifact> Udf(ExternalFunctionRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.ExternalFunction, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var inputs = r.Arguments.Where(argument => argument.Position >= 1).OrderBy(argument => argument.Position).ToList();

        string returns;
        switch (r.ReturnArgument ?? 0)
        {
            case 0:
            {
                // A value of its own: the argument at position 0. DECLARE requires a RETURNS.
                var value = r.Arguments.FirstOrDefault(argument => argument.Position == 0)
                    ?? throw new InvalidOperationException($"external function {name} has no return argument in the catalog");
                returns = "RETURNS " + Spelled(r, value, ctx);
                break;
            }
            case int position when position == inputs.Count && IsBlobStructure(inputs[^1]):
            {
                // The returned BLOB — the row after the last parameter. It reads like the last parameter
                // returned (BLOB RETURNS PARAMETER n), which the catalog keeps the same way and the engine
                // treats the same way.
                var value = inputs[^1];
                inputs.RemoveAt(inputs.Count - 1);
                returns = "RETURNS " + Spelled(r, value, ctx);
                break;
            }
            case int position when position >= 1 && position <= inputs.Count:
                returns = "RETURNS PARAMETER " + position.ToString(CultureInfo.InvariantCulture);
                break;
            case int position:
                throw new InvalidOperationException($"external function {name} returns parameter {Num(position)}, which it does not have");
        }

        var parts = new List<string> { $"DECLARE EXTERNAL FUNCTION {name}" };
        if (inputs.Count > 0)
        {
            parts.Add(string.Join(", ", inputs.Select(argument => Spelled(r, argument, ctx))));
        }
        parts.Add(returns);
        parts.Add($"ENTRY_POINT {Literal.Quote(r.Entrypoint)}");
        parts.Add($"MODULE_NAME {Literal.Quote(r.ModuleName)}");

        var artifacts = new List<Artifact> { new(path, string.Join(" ", parts), Phase: Phase.Udf) };
        AppendComment(artifacts, path, "FUNCTION", name, r.Description);
        AppendGrants(artifacts, path, ctx, GrantNamespace.Function, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- what the generators share ----

    // "COMMENT ON kind name IS 'text'" — an artifact of its own: a comment in front of a definition in
    // the same artifact would leave the definition unterminated.
    static void AppendComment(List<Artifact> artifacts, string path, string kind, string name, string? description)
    {
        if (description is not null)
        {
            artifacts.Add(new Artifact(path, $"COMMENT ON {kind} {name} IS {Literal.Quote(description)}", Phase: Phase.Comment));
        }
    }

    // Every GRANT the grants layer writes for the object, in its order.
    static void AppendGrants(List<Artifact> artifacts, string path, DdlContext ctx, string ns, string name, string? owner)
    {
        var statements = GrantRenderer.RenderGrants(ctx.Grants().ForObject(ns, name), ns, Ident.Quote(name, ctx.IsKeyword), owner, ctx.IsKeyword);
        foreach (var statement in statements)
        {
            artifacts.Add(new Artifact(path, statement, Phase: Phase.Grant));
        }
    }

    // One collation attribute: the keyword for the value the collation has, when the base has the other.
    static void AppendAttribute(StringBuilder sb, int attributes, int inherited, int bit, string set, string cleared)
    {
        if ((attributes & bit) != (inherited & bit))
        {
            sb.Append(' ').Append((attributes & bit) != 0 ? set : cleared);
        }
    }

    // An argument or the return value: its type and the way it is passed.
    static string Spelled(ExternalFunctionRecord r, FunctionArgumentRecord argument, DdlContext ctx)
    {
        var what = argument.Position == 0 ? $"the return value of {r.Name}" : $"argument {Num(argument.Position)} of {r.Name}";
        return UdfTypes.Spell(argument.Type, ctx, what) + UdfTypes.Mechanism(argument.Mechanism);
    }

    // RDB$MECHANISM 3 — the engine's blob structure, positive or with FREE_IT — is what a BLOB is passed as.
    static bool IsBlobStructure(FunctionArgumentRecord argument) =>
        argument.Type.FieldType == 261 && argument.Mechanism is 3 or -3;

    // Invariant digits: a number is written the same under every culture.
    static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);
}
