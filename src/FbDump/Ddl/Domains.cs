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
/// <item>the <c>CHECK (…)</c> clause is the catalog's own text, <c>RDB$VALIDATION_SOURCE</c>, verbatim (<see
/// cref="Source.Verbatim"/> — its line breaks made ours, then trimmed): the
/// engine stores it from the <c>CHECK</c> keyword to the closing parenthesis, so no keyword is added here —
/// only the blanks around it, if any, are not written. A source that does not start with that keyword is a
/// broken catalog, and fails with the domain's name;</item>
/// <item><c>COLLATE coll</c> unless the domain's collation is its character set's default
/// (<see cref="TypeSpeller.Collation"/>): the default is whatever <c>RDB$DEFAULT_COLLATE_NAME</c> names when
/// the statement is applied, and the number alone cannot tell — <c>ALTER CHARACTER SET … SET DEFAULT
/// COLLATION</c> changes it.</item>
/// </list>
/// A domain has no privileges of its own to write: what <c>RDB$USER_PRIVILEGES</c> holds for the type is the
/// right to create domains, which belongs to the database. What cannot be spelled — a type no declaration
/// takes, an array without its bounds, a collation the snapshot does not have, a check source that is no
/// <c>CHECK</c> clause — fails with the domain's name rather than becoming a statement that would be wrong.
/// </summary>
public static class Domains
{
    const string CheckKeyword = "CHECK";

    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    /// <summary>The artifacts of one domain: its definition, then its comment where it has one.</summary>
    /// <exception cref="InvalidOperationException">The domain's type, its collation or its check cannot be spelled.</exception>
    public static IReadOnlyList<Artifact> Domain(DomainRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Domain, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var owner = $"domain {name}";
        var sb = new StringBuilder("CREATE DOMAIN ").Append(name).Append(" AS ").Append(TypeSpeller.Spell(r.Type, ctx, owner));
        if (Source.Verbatim(r.DefaultSource) is { } defaultSource)
        {
            sb.Append(" DEFAULT ").Append(defaultSource);
        }
        if (r.NotNull)
        {
            sb.Append(" NOT NULL");
        }
        if (Source.Verbatim(r.ValidationSource) is { } check)
        {
            if (!IsCheckClause(check))
            {
                throw new InvalidOperationException(
                    $"domain {name} has a check source that does not start with the {CheckKeyword} keyword: {Layout.Quote(check)}");
            }
            sb.Append(' ').Append(check);
        }
        if (TypeSpeller.TakesCollation(r.Type))
        {
            // The collation is the type's, within the character set Spell has already resolved — a text
            // BLOB's as well as a character type's.
            sb.Append(TypeSpeller.Collation(r.Type.CollationId, TypeSpeller.CharacterSet(r.Type, ctx, owner).Id, ctx, owner));
        }

        var artifacts = new List<Artifact> { new(path, sb.ToString(), Phase: Phase.Domain) };
        Comments.Append(artifacts, path, "DOMAIN", name, r.Description);
        return artifacts;
    }

    // Whether a stored check source is a CHECK clause: the keyword, whatever its case, and then not another
    // character of a name. The engine stores it so, for CREATE DOMAIN and for ALTER DOMAIN … ADD CONSTRAINT
    // CHECK alike.
    static bool IsCheckClause(string source) =>
        source.Length > CheckKeyword.Length
        && source.StartsWith(CheckKeyword, StringComparison.OrdinalIgnoreCase)
        && !char.IsLetterOrDigit(source[CheckKeyword.Length]) && source[CheckKeyword.Length] is not ('_' or '$');
}
