using System.Text;

namespace FbDump;

/// <summary>
/// The DDL of a view, a package and a trigger — the three categories whose statement is a rebuilt header
/// with the catalog's own text behind it. The header is built from the record; the text — the select, the
/// package's <c>BEGIN … END</c>, the trigger's body — only the catalog has, and is written as stored with
/// its line breaks made ours (<see cref="Source"/>). The clauses follow the 5.0.3 grammar
/// (<c>src/dsql/parse.y</c>; 3.0 and 4.0 spell the same productions), and this is what each record field
/// becomes:
/// <list type="bullet">
/// <item><b>View.</b> <c>CREATE OR ALTER VIEW name[ (columns)] AS\nselect</c> —
/// <c>view_clause: simple_table_name column_parens_opt AS select_expr check_opt</c>. The column list is
/// the record's columns in its order, each quoted (<see cref="Ident.Quote"/>): a view's column is a field
/// of the select or was named in its list — the engine refuses an unnamed expression ("must specify
/// column name for view select expression") — so the catalog's names are always legal in the list, and
/// the list is what keeps the name an expression was given. <c>RDB$VIEW_SOURCE</c> is the select with its
/// <c>WITH CHECK OPTION</c>, as stored (<see cref="Source.Stored"/>); a view without one fails. A view has
/// no SQL SECURITY on Firebird 3 to 5 — <c>view_clause</c> has no such clause — so
/// <see cref="ViewRecord.SqlSecurity"/> is never written. The view's comment, then one per described
/// column (<see cref="Phase.Comment"/>), then its grants: a view's privileges are kept with the
/// relations' (<see cref="GrantNamespace.Relation"/>).</item>
/// <item><b>Package.</b> The header <c>CREATE OR ALTER PACKAGE name[ SQL SECURITY DEFINER|INVOKER]\nAS\nheader</c>
/// in <see cref="Phase.RoutineStub"/> — <c>package_clause: symbol_package_name sql_security_clause_opt AS
/// BEGIN package_items_opt END</c>: the clause on the name's line, the stored header the
/// <c>BEGIN … END</c>; a header is a stub for its body. The body
/// <c>RECREATE PACKAGE BODY name AS\nbody</c> in <see cref="Phase.Routine"/> where the record has one —
/// RECREATE, for there is no CREATE OR ALTER PACKAGE BODY (<c>replace_clause</c> has PACKAGE and not
/// PACKAGE BODY) — and none for a package without a body (a NULL or a blank
/// <c>RDB$PACKAGE_BODY_SOURCE</c>); a body whose <c>RDB$VALID_BODY_FLAG</c> is false — the header was
/// altered after the body was written — is written as stored with one warning naming the package: the
/// statement may be refused at apply (the engine declines it only where the header changed a routine's
/// signature or added one), and the body is user data no warning would bring back. The body takes no
/// SQL SECURITY of its own. Both are PSQL statements.
/// Then the comment, then <c>GRANT EXECUTE ON PACKAGE</c> (<see cref="GrantNamespace.Package"/>).</item>
/// <item><b>Trigger.</b>
/// <c>CREATE OR ALTER TRIGGER name {ACTIVE|INACTIVE} {events}[ POSITION n][ ON relation][ SQL SECURITY …]</c>,
/// then <c>\nAS\nbody</c> — <c>trigger_clause: create_trigger_start trg_sql_security_clause AS
/// local_declarations_opt full_proc_block</c>, with <c>create_trigger_common: trigger_active trigger_type
/// trigger_position</c> and <c>trigger_type: table_trigger_type trigger_position ON symbol_table_name | ON
/// trigger_db_type | trigger_type_prefix trigger_ddl_type</c>: the one order the three kinds of trigger
/// share. <list type="bullet">
/// <item>the events are decoded from <c>RDB$TRIGGER_TYPE</c> — <c>BEFORE UPDATE OR INSERT</c>,
/// <c>ON TRANSACTION START</c>, <c>AFTER CREATE TABLE OR ALTER TABLE</c>,
/// <c>BEFORE ANY DDL STATEMENT</c>. A table trigger's are written in the order they were declared in, the
/// order the stored type's slots keep and the engine stores again (<see cref="TriggerTypes.DeclaredText"/>):
/// the same events in the decode's one order would come back as another stored type. One the decode names
/// as unknown is no statement's, and the trigger fails by name with what was found;</item>
/// <item><c>ON relation</c> for a table trigger — a view's, too, <c>symbol_table_name</c> being either —
/// and for no other kind: the relation follows the events. The classic <c>FOR table …</c> is the
/// grammar's other production; <c>… FOR table</c> behind the events is none, and the engine refuses it;</item>
/// <item><c>POSITION n</c> — <c>RDB$TRIGGER_SEQUENCE</c> — where it is not 0, the engine's default for a
/// trigger declared without one;</item>
/// <item><c>SQL SECURITY</c> — true DEFINER, false INVOKER, null nothing declared — last of the header,
/// right before the AS;</item>
/// <item>the body: <c>RDB$TRIGGER_SOURCE</c> as stored less its leading <c>AS</c> — the engine keeps a
/// trigger's source from the AS (<c>makeParseStr</c> of <c>trigger_clause</c>), where a procedure's starts
/// at its first token — and ours written in front (<see cref="Source.Body"/>), so the statement is what
/// the engine stored. A PSQL trigger without a source fails.</item>
/// </list>
/// An external-engine trigger (<see cref="TriggerRecord.IsExternal"/>) is its header and
/// <c>\nEXTERNAL NAME 'entry'\nENGINE engine[ AS 'body']</c> — <c>trigger_clause: create_trigger_start
/// external_clause external_body_clause_opt</c> — no AS and no body, and no SQL SECURITY: its clause is
/// the other production. A trigger is never stubbed: nothing calls one, and every body is there before
/// it. A table trigger's phase is <see cref="Phase.Trigger"/>; a database or DDL trigger's is
/// <see cref="Phase.TriggerDdl"/> — it fires on the statements that follow it, so it is dead last among
/// the definitions. Then <c>COMMENT ON TRIGGER</c>. No privilege is granted on a trigger: no grants.</item>
/// </list>
/// What cannot be spelled — a source the catalog does not have, a table trigger without a relation, an
/// event the decode names as unknown, an external trigger that names no engine or carries a SQL SECURITY
/// choice — fails with the trigger's name, as every generator's does.
/// </summary>
public static class ViewsPackagesTriggers
{
    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    // ---- the view ----

    /// <summary>
    /// The artifacts of one view: its create, its comment and its described columns', then its grants.
    /// </summary>
    /// <exception cref="InvalidOperationException">The view has no source in the catalog.</exception>
    public static IReadOnlyList<Artifact> View(ViewRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.View, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        // Each column's name as the script carries it, spelled once for the list and the comments.
        var columns = r.Columns.Select(column => (Column: column, Name: Ident.Quote(column.Name, ctx.IsKeyword))).ToArray();

        var create = new StringBuilder("CREATE OR ALTER VIEW ").Append(name);
        if (columns.Length > 0)
        {
            create.Append(" (").Append(string.Join(", ", columns.Select(column => column.Name))).Append(')');
        }
        create.Append(" AS\n").Append(Source.Stored(r.Source) ?? throw new InvalidOperationException($"view {name} has no source in the catalog"));

        var artifacts = new List<Artifact> { new(path, create.ToString(), Phase: Phase.View) };
        Comments.Append(artifacts, path, "VIEW", name, r.Description);
        foreach (var (column, columnName) in columns)
        {
            Comments.Append(artifacts, path, "COLUMN", $"{name}.{columnName}", column.Description);
        }
        Grants.Append(artifacts, path, ctx, GrantNamespace.Relation, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- the package ----

    /// <summary>
    /// The artifacts of one package: its header, its body where it has one, its comment, then its grants.
    /// </summary>
    /// <exception cref="InvalidOperationException">The package has no header source in the catalog.</exception>
    public static IReadOnlyList<Artifact> Package(PackageRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Package, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);

        var header = new StringBuilder("CREATE OR ALTER PACKAGE ").Append(name);
        if (r.SqlSecurity is { } security)
        {
            header.Append(" SQL SECURITY ").Append(SqlSecurity.Spelled(security));
        }
        header.Append('\n').Append(Source.AsKeyword).Append('\n')
            .Append(Source.Stored(r.HeaderSource) ?? throw new InvalidOperationException($"package {name} has no header source in the catalog"));

        var artifacts = new List<Artifact> { new(path, header.ToString(), Psql: true, Phase: Phase.RoutineStub) };
        // RDB$PACKAGE_BODY_SOURCE is NULL for a package without a body: there is nothing to recreate.
        // A body the catalog keeps but whose RDB$VALID_BODY_FLAG is false is dumped as stored, with one
        // warning naming the package: the flag is set on every header ALTER and means the header was
        // altered after the body was written — not that the body is refused. The engine turns a
        // RECREATE PACKAGE BODY away only where the header changed a routine's signature or added one
        // (PackageNodes.epp), so the statement may apply as well as not; the body is user data, and the
        // round-trip cannot catch its absence — both dumps would lack it — so nothing is dropped in
        // silence. The warning is the computed expression's shape (CatalogText): dumped as stored, the
        // result may not be applicable.
        if (Source.Stored(r.BodySource) is { } body)
        {
            if (r.HasValidBody == false)
            {
                Log.Warning($"package {Layout.Quote(name)}'s header was altered after its body was written; the RECREATE PACKAGE BODY may be refused at apply");
            }
            artifacts.Add(new Artifact(path, $"RECREATE PACKAGE BODY {name} {Source.AsKeyword}\n{body}", Psql: true, Phase: Phase.Routine));
        }
        Comments.Append(artifacts, path, "PACKAGE", name, r.Description);
        Grants.Append(artifacts, path, ctx, GrantNamespace.Package, r.Name, r.OwnerName);
        return artifacts;
    }

    // ---- the trigger ----

    /// <summary>
    /// The artifacts of one trigger: its create — the stored body, or the external clause of an
    /// external-engine trigger — then its comment.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The trigger has no source in the catalog, is a table trigger the catalog names no relation for,
    /// fires on an event no declaration spells, has a position no declaration spells, or is an external
    /// trigger that names no engine or carries a SQL SECURITY choice.
    /// </exception>
    public static IReadOnlyList<Artifact> Trigger(TriggerRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Trigger, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);

        var header = new StringBuilder("CREATE OR ALTER TRIGGER ").Append(name).Append(' ').Append(r.Active ? "ACTIVE" : "INACTIVE").Append(' ');
        header.Append(Events(r, name));
        if (r.Sequence != 0)
        {
            // trigger_position takes a nonneg_short_integer: a negative RDB$TRIGGER_SEQUENCE is no declaration's.
            if (r.Sequence < 0)
            {
                throw new InvalidOperationException($"trigger {name} has position {TypeSpeller.Num(r.Sequence)}, which no declaration spells");
            }
            header.Append(" POSITION ").Append(TypeSpeller.Num(r.Sequence));
        }
        // The relation is a table trigger's alone — trigger_type of one ends in ON symbol_table_name; a
        // database or a DDL trigger has no production with one, whatever its row keeps in the column.
        if (r.Events.Kind == TriggerKind.Dml)
        {
            if (Source.Named(r.RelationName) is not { } relation)
            {
                throw new InvalidOperationException($"trigger {name} fires on table events but the catalog names no relation");
            }
            header.Append(" ON ").Append(Ident.Quote(relation, ctx.IsKeyword));
        }
        if (r.SqlSecurity is { } security)
        {
            if (r.IsExternal)
            {
                // trigger_clause is the security clause and AS, or the external clause: no declaration of an
                // external trigger makes the choice.
                throw new InvalidOperationException($"trigger {name} is an external trigger with a SQL SECURITY choice, which no declaration makes");
            }
            header.Append(" SQL SECURITY ").Append(SqlSecurity.Spelled(security));
        }

        // A database or DDL trigger fires on the statements that follow it: dead last among the definitions.
        var phase = r.IsDdlOrDatabase ? Phase.TriggerDdl : Phase.Trigger;
        var artifacts = new List<Artifact> { new(path, Create(r, header.ToString(), name), Psql: true, Phase: phase) };
        Comments.Append(artifacts, path, "TRIGGER", name, r.Description);
        return artifacts;
    }

    // The events as the header writes them. A table trigger's are spelled from the slots of the stored
    // type, in the order they were declared in — the order the engine stores again (TriggerTypes.
    // DeclaredText); the decode's text has them always INSERT, UPDATE, DELETE, and a header in that order
    // would bring an UPDATE OR INSERT trigger back as another stored type. A database or DDL trigger has
    // one order only: the decode's text. The decode names an event this tool does not know "<unknown …
    // event N>" — carried so that nothing is dropped in silence (TriggerTypes) — and no statement spells
    // such a header: the trigger fails by name, with what was found.
    static string Events(TriggerRecord r, string name)
    {
        if (r.Events.Text.Contains("<unknown", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"trigger {name} fires on an event no declaration spells: {r.Events.Text}");
        }
        return r.Events.Kind == TriggerKind.Dml ? TriggerTypes.DeclaredText(r.TriggerType) : r.Events.Text;
    }

    // What stands behind the header: our AS and the stored body, or — for an external-engine trigger — the
    // external clause, the entry point a literal and the engine a bare name (Source.External).
    static string Create(TriggerRecord r, string header, string name)
    {
        if (!r.IsExternal)
        {
            var body = Source.Body(r.Source) ?? throw new InvalidOperationException($"trigger {name} has no source in the catalog");
            return $"{header}\n{Source.AsKeyword}\n{body}";
        }
        // The engine is a bare symbol after ENGINE (valid_symbol_name): a name of blanks — a trigger is
        // external when its engine name is not empty — would end the clause with nothing after it.
        if (Source.Named(r.EngineName) is not { } engine)
        {
            throw new InvalidOperationException($"trigger {name} is an external trigger whose engine the catalog does not name");
        }
        var create = new StringBuilder(header).Append('\n').Append(Source.External(r.Entrypoint, engine));
        // external_body_clause_opt: AS string — what an engine that needs a body text is given; a UDR
        // trigger's is NULL, and nothing is written for it.
        if (Source.Named(r.Source) is { } text)
        {
            create.Append($" {Source.AsKeyword} ").Append(Literal.Quote(text));
        }
        return create.ToString();
    }

    // ---- what the three share ----
}
