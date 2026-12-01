using System.Text;

namespace FbDump;

/// <summary>
/// A table constraint's DDL: <c>ALTER TABLE … ADD CONSTRAINT</c>, one statement per constraint, in the
/// constraint's table's file at the phase its kind applies at — a primary key and a unique key
/// (<see cref="Phase.Key"/>) before a check (<see cref="Phase.Check"/>) before a foreign key
/// (<see cref="Phase.ForeignKey"/>), for the script applies a key before anything may reference it and a
/// check may call a routine. The clauses follow the 5.0.3 grammar's <c>constraint_name</c> forms:
/// <list type="bullet">
/// <item>the columns of a key or of a foreign key are the segments of the index behind it, quoted, in
/// segment order; a foreign key writes its partner's table and the partner constraint's columns the
/// same way;</item>
/// <item>a constraint the declaration named is written <c>ADD CONSTRAINT name</c>; one the engine named
/// itself (<c>INTEG_&lt;n&gt;</c>, what an unnamed inline constraint gets) is written without a name —
/// the engine's numbering is what a fresh database's own generated rows (a NOT NULL column's among
/// them) take first, and a written name of that shape collides with them on apply;</item>
/// <item>a foreign key's <c>ON DELETE</c> and <c>ON UPDATE</c> rules are written always, in canonical
/// spelling. A rule the declaration left out the engine keeps as RESTRICT (live) — the same action as
/// NO ACTION — and NULL keeps nothing: both are written NO ACTION, so the statement says what a fresh
/// catalog will read back either way;</item>
/// <item>the CHECK clause is the catalog's own text, the constraint trigger's source, verbatim — the
/// engine stores it from the <c>CHECK</c> keyword to the closing parenthesis, so no keyword is added
/// here, the same verbatim rule a domain's check goes by (<see cref="Domains"/>). A source that is
/// missing or does not start with that keyword is a broken catalog, and fails with the constraint's
/// name;</item>
/// <item>NOT NULL is never a statement: it is the column's definition (<see cref="Tables"/>), and the
/// record that says so reaching this far is a bug, which fails loudly.</item>
/// </list>
/// The match option of a foreign key (<c>MATCH FULL</c> and its kin) and the <c>USING INDEX</c> of a
/// constraint that named its own index are not written: the canonical format has no clause for them,
/// and the statements stay equal across a dump — apply — re-dump whatever the catalog kept there.
/// What cannot be spelled — a key over no columns, a foreign key without its partner or its columns, a
/// rule no referential action spells — fails with the constraint's and the table's name, as every
/// generator's does. A constraint has no description of its own to comment: what the catalog keeps for
/// it belongs to the index that enforces it, and that index is not dumped.
/// </summary>
public static class Constraints
{
    const string CheckKeyword = "CHECK";

    const string NoAction = "NO ACTION";

    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    /// <summary>The artifacts of one constraint: its one statement. Its file is its table's.</summary>
    /// <exception cref="InvalidOperationException">
    /// The constraint's kind, its check source, its partner or a referential rule cannot be spelled.
    /// </exception>
    public static IReadOnlyList<Artifact> Constraint(ConstraintRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Table, r.RelationName);
        var table = Ident.Quote(r.RelationName, ctx.IsKeyword);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var owner = $"constraint {name} of table {table}";
        var sb = new StringBuilder("ALTER TABLE ").Append(table).Append(' ');
        if (IsEngineNamed(r.Name))
        {
            // No declaration named the constraint: the name is the engine's own numbering, which a
            // fresh database hands out to its own generated rows first (a NOT NULL column's among
            // them), so writing it collides on apply. The alter says no name — the engine names the
            // applied constraint as it likes, and the next dump spells it the same way.
            sb.Append("ADD");
        }
        else
        {
            sb.Append("ADD CONSTRAINT ").Append(name);
        }
        var phase = r.Kind switch
        {
            ConstraintKind.PrimaryKey => Key(sb, "PRIMARY KEY", r.Segments, ctx, owner),
            ConstraintKind.Unique => Key(sb, "UNIQUE", r.Segments, ctx, owner),
            ConstraintKind.Check => Check(sb, r.CheckSource, owner),
            ConstraintKind.ForeignKey => ForeignKey(sb, r, ctx, owner),
            _ => throw new InvalidOperationException(
                $"{owner} is a NOT NULL constraint, which is the column's definition and no alter of its own"),
        };
        return [new Artifact(path, sb.ToString(), Phase: phase)];
    }

    const string EnginePrefix = "INTEG_";

    // Whether the constraint's name is the engine's own numbering: INTEG_ and nothing but digits after it.
    // A declaration may legally give a constraint such a name; writing none then loses it, and the loss
    // is one no dump could see anyway — the name never reaches the script.
    static bool IsEngineNamed(string name) =>
        name.StartsWith(EnginePrefix, StringComparison.Ordinal)
        && name.Length > EnginePrefix.Length
        && name[EnginePrefix.Length..].AsSpan().IndexOfAnyExceptInRange('0', '9') < 0;

    // A key's statement: the kind, then the quoted columns of the index behind it. The phase is where
    // the script applies it — with the other keys.
    static Phase Key(StringBuilder sb, string kind, IReadOnlyList<string> segments, DdlContext ctx, string owner)
    {
        sb.Append(' ').Append(kind).Append(" (").Append(Columns(segments, ctx, owner)).Append(')');
        return Phase.Key;
    }

    // A check's statement: the catalog's own clause, keyword and parentheses and all.
    static Phase Check(StringBuilder sb, string? source, string owner)
    {
        if (source?.Trim() is not { Length: > 0 } check)
        {
            throw new InvalidOperationException($"{owner} has no check source, and no CHECK is spelled from nothing");
        }
        if (!IsCheckClause(check))
        {
            throw new InvalidOperationException(
                $"{owner} has a check source that does not start with the {CheckKeyword} keyword: {Layout.Quote(check)}");
        }
        sb.Append(' ').Append(check);
        return Phase.Check;
    }

    // A foreign key's statement: the columns, the partner's table and columns, then both rules, written
    // always in canonical spelling.
    static Phase ForeignKey(StringBuilder sb, ConstraintRecord r, DdlContext ctx, string owner)
    {
        sb.Append(" FOREIGN KEY (").Append(Columns(r.Segments, ctx, owner)).Append(')');
        if (r.PartnerRelationName is not { Length: > 0 } partner)
        {
            throw new InvalidOperationException($"{owner} has no partner constraint the snapshot has, and no REFERENCES names nothing");
        }
        var partnerName = Ident.Quote(partner, ctx.IsKeyword);
        if (r.PartnerSegments is not { Count: > 0 })
        {
            throw new InvalidOperationException($"{owner} references {partnerName} over no columns");
        }
        sb.Append(" REFERENCES ").Append(partnerName).Append(" (").Append(Columns(r.PartnerSegments, ctx, owner)).Append(')');
        sb.Append(" ON DELETE ").Append(Rule("delete", r.DeleteRule, owner));
        sb.Append(" ON UPDATE ").Append(Rule("update", r.UpdateRule, owner));
        return Phase.ForeignKey;
    }

    // The canonical spelling of a referential action: the engine keeps RESTRICT where a declaration
    // named no rule — the same action as NO ACTION, spelled so — and keeps NULL for no rule at all.
    // Anything else is no action Firebird knows.
    static string Rule(string clause, string? rule, string owner)
    {
        var action = rule?.Trim();
        return action switch
        {
            null or "" => NoAction,
            _ when action.Equals(NoAction, StringComparison.OrdinalIgnoreCase) => NoAction,
            _ when action.Equals("RESTRICT", StringComparison.OrdinalIgnoreCase) => NoAction,
            _ when action.Equals("CASCADE", StringComparison.OrdinalIgnoreCase) => "CASCADE",
            _ when action.Equals("SET NULL", StringComparison.OrdinalIgnoreCase) => "SET NULL",
            _ when action.Equals("SET DEFAULT", StringComparison.OrdinalIgnoreCase) => "SET DEFAULT",
            _ => throw new InvalidOperationException($"{owner} has a {clause} rule {Layout.Quote(rule ?? "")} that no referential action spells"),
        };
    }

    // The columns of a key: quoted, comma-space apart, in the segment order the index carries them.
    static string Columns(IReadOnlyList<string> segments, DdlContext ctx, string owner)
    {
        if (segments.Count == 0)
        {
            throw new InvalidOperationException($"{owner} is over no columns");
        }
        return string.Join(", ", segments.Select(column => Ident.Quote(column, ctx.IsKeyword)));
    }

    // Whether a stored check source is a CHECK clause: the keyword, whatever its case, and then not
    // another character of a name — the same test a domain's validation source goes by.
    static bool IsCheckClause(string source) =>
        source.Length > CheckKeyword.Length
        && source.StartsWith(CheckKeyword, StringComparison.OrdinalIgnoreCase)
        && !char.IsLetterOrDigit(source[CheckKeyword.Length]) && source[CheckKeyword.Length] is not ('_' or '$');
}
