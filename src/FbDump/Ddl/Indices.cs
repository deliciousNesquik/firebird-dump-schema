using System.Text;

namespace FbDump;

/// <summary>
/// A user index's DDL: <c>CREATE [UNIQUE ][DESCENDING ]INDEX</c>, its comment, and — for an inactive one —
/// the <c>ALTER INDEX … INACTIVE</c> that switches it off, as artifacts in that order (the comment after
/// the create, for the index must exist before a comment names it; the alter last, for the state is the
/// operational point of an inactive index). The create is written from the record:
/// <list type="bullet">
/// <item>a column index over its segments — quoted, comma-space apart, in segment order;</item>
/// <item>an expression index as <c>COMPUTED BY</c> the catalog's own expression, verbatim (<see
/// cref="Source.Verbatim"/>: its line breaks made ours, then trimmed) — the engine
/// stores it with its parentheses, the same rule a computed column's source goes by (<see cref="Tables"/>);
/// </item>
/// <item>a partial index's (Firebird 5) condition, the catalog's own text verbatim (<see
/// cref="Source.Verbatim"/>): the engine stores
/// the whole <c>WHERE …</c> clause (live), and a source that lost its keyword gets ours — either way,
/// exactly one <c>WHERE</c> is written, and <c>WHEREHOUSE</c> is a column, not a clause;</item>
/// <item>UNIQUE and DESCENDING when the record says so — <c>ASCENDING</c> is the default and says
/// nothing — in the grammar's order, after UNIQUE.</item>
/// </list>
/// An index over no columns and no expression cannot be spelled, and fails with the index's and the
/// table's name, as every generator's does.
/// </summary>
public static class Indices
{
    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    /// <summary>The artifacts of one index: its create, its comment where it has one, its INACTIVE alter when inactive.</summary>
    /// <exception cref="InvalidOperationException">The index has neither columns nor an expression, or its condition is no condition.</exception>
    public static IReadOnlyList<Artifact> Index(IndexRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Index, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var table = Ident.Quote(r.RelationName, ctx.IsKeyword);
        var owner = $"index {name} of table {table}";
        var sb = new StringBuilder("CREATE ");
        if (r.Unique)
        {
            sb.Append("UNIQUE ");
        }
        if (r.Descending)
        {
            sb.Append("DESCENDING ");
        }
        sb.Append("INDEX ").Append(name).Append(" ON ").Append(table).Append(' ');
        if (Source.Verbatim(r.ExpressionSource) is { } expression)
        {
            sb.Append("COMPUTED BY ").Append(expression);
        }
        else
        {
            if (r.Segments.Count == 0)
            {
                throw new InvalidOperationException($"{owner} is over no columns and no expression");
            }
            sb.Append('(').Append(string.Join(", ", r.Segments.Select(column => Ident.Quote(column, ctx.IsKeyword)))).Append(')');
        }
        if (Source.Verbatim(r.ConditionSource) is { } condition)
        {
            sb.Append(' ').Append(SaysWhere(condition) ? condition : $"WHERE {condition}");
        }

        var artifacts = new List<Artifact> { new(path, sb.ToString(), Phase: Phase.Index) };
        Comments.Append(artifacts, path, "INDEX", name, r.Description);
        if (!r.Active)
        {
            artifacts.Add(new Artifact(path, $"ALTER INDEX {name} INACTIVE", Phase: Phase.IndexState));
        }
        return artifacts;
    }

    // Whether a stored condition carries its own WHERE: the keyword, whatever its case, and then not
    // another character of a name — WHEREHOUSE is a column, not a clause. Live, the engine stores the
    // whole WHERE clause of a partial index; a source without its keyword gets ours.
    static bool SaysWhere(string condition) =>
        condition.StartsWith("WHERE", StringComparison.OrdinalIgnoreCase)
        && (condition.Length == "WHERE".Length
            || !char.IsLetterOrDigit(condition["WHERE".Length]) && condition["WHERE".Length] is not ('_' or '$'));
}
