using System.Text;

namespace FbDump;

/// <summary>
/// A user-defined domain's DDL: <c>CREATE DOMAIN</c> — its type spelled by <see cref="TypeSpeller"/> — and its
/// comment, as artifacts in the order its file keeps them whatever the layout. The statement is written
/// without its terminator and is never PSQL; the renderer adds the rest. The clauses follow the 5.0.3 grammar
/// (<c>domain_clause</c> of <c>src/dsql/parse.y</c>: <c>name [AS] type [DEFAULT …] {NOT NULL | CHECK (…)}*
/// [COLLATE coll]</c>):
/// <list type="bullet">
/// <item><c>AS</c> is written although the grammar lets it go: one canonical shape;</item>
/// <item><c>DEFAULT</c> takes the record's source — the catalog's <c>RDB$DEFAULT_SOURCE</c> without its keyword
/// (<see cref="CatalogText.Default"/>): a literal, a number, a context variable, verbatim, nothing re-spelled;</item>
/// <item><c>NOT NULL</c> from <c>RDB$NULL_FLAG</c>;</item>
/// <item>the <c>CHECK (…)</c> clause is the catalog's own text, <c>RDB$VALIDATION_SOURCE</c>, verbatim: the
/// engine stores it from the <c>CHECK</c> keyword to the closing parenthesis, so no keyword is added here —
/// only the blanks around it, if any, are not written;</item>
/// <item><c>COLLATE coll</c> when the domain's <c>RDB$COLLATION_ID</c> names a collation of its character set
/// other than the default: 0 is the default and says nothing. The collation is found by its number within
/// its character set (<see cref="DdlContext.CollationById"/>) and written as an identifier.</item>
/// </list>
/// A domain has no privileges of its own to write: what <c>RDB$USER_PRIVILEGES</c> holds for the type is the
/// right to create domains, which belongs to the database. What cannot be spelled — a type no declaration
/// takes, an array without its bounds, a collation the snapshot does not have — fails with the domain's name
/// rather than becoming a statement that would be wrong.
/// </summary>
public static class Domains
{
    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    /// <summary>The artifacts of one domain: its definition, then its comment where it has one.</summary>
    /// <exception cref="InvalidOperationException">The domain's type or its collation cannot be spelled.</exception>
    public static IReadOnlyList<Artifact> Domain(DomainRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Domain, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var sb = new StringBuilder("CREATE DOMAIN ").Append(name).Append(" AS ")
            .Append(TypeSpeller.Spell(r.Type, ctx, $"domain {name}"));
        if (r.DefaultSource is { Length: > 0 } defaultSource)
        {
            sb.Append(" DEFAULT ").Append(defaultSource);
        }
        if (r.NotNull)
        {
            sb.Append(" NOT NULL");
        }
        if (r.ValidationSource?.Trim() is { Length: > 0 } check)
        {
            sb.Append(' ').Append(check);
        }
        if (CollationClause(r.Type, ctx, name) is { } collate)
        {
            sb.Append(collate);
        }

        var artifacts = new List<Artifact> { new(path, sb.ToString(), Phase: Phase.Domain) };
        Comments.Append(artifacts, path, "DOMAIN", name, r.Description);
        return artifacts;
    }

    // " COLLATE name" for a character type whose RDB$COLLATION_ID names a collation other than its set's
    // default — 0 is the default — and null for any other type, or without one.
    static string? CollationClause(DataTypeInfo type, DdlContext ctx, string name)
    {
        if (type.FieldType is not (TypeSpeller.Text or TypeSpeller.Varying) || type.CollationId is not int collationId || collationId <= 0)
        {
            return null;
        }
        var collation = ctx.CollationById(collationId, type.CharacterSetId ?? 0)
            ?? throw new InvalidOperationException(
                $"domain {name} names collation {TypeSpeller.Num(collationId)} of character set {TypeSpeller.Num(type.CharacterSetId)}, which the snapshot does not have");
        return " COLLATE " + Ident.Quote(collation.Name, ctx.IsKeyword);
    }
}
