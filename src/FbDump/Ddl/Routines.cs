using System.Text;

namespace FbDump;

/// <summary>
/// A user procedure's or function's DDL — the one category whose statement is built from two sources.
/// The <b>header</b> is rebuilt from the metadata: the name, the parameters, the return list or type,
/// DETERMINISTIC, SQL SECURITY. The <b>body</b> only the catalog has — <c>RDB$PROCEDURE_SOURCE</c>,
/// <c>RDB$FUNCTION_SOURCE</c> — and is written as stored. The clauses follow the 5.0.3 grammar
/// (<c>src/dsql/parse.y</c>), and this is what each record field becomes:
/// <list type="bullet">
/// <item><b>Procedure.</b> <c>CREATE OR ALTER PROCEDURE name[ (inputs)][\nRETURNS (outputs)][\nSQL SECURITY …]\nAS\nbody</c>
/// — <c>psql_procedure_clause: procedure_clause_start sql_security_clause_opt AS local_declarations_opt
/// full_proc_block</c>. The inputs are on the name's line and the outputs on a line of their own, a comma
/// and a blank between the parameters; no parentheses at all where there are none.</item>
/// <item><b>Function.</b> <c>CREATE OR ALTER FUNCTION name[ (arguments)]\nRETURNS type[ NOT NULL][ COLLATE c][\nDETERMINISTIC][\nSQL SECURITY …]\nAS\nbody</c>
/// — <c>psql_function_clause</c>, whose start ends in <c>RETURNS domain_or_non_array_type collate_clause
/// deterministic_opt</c>. The returned value is no field of the record: it is the argument at
/// <see cref="FunctionRecord.ReturnArgument"/> — position 0 on a live Firebird 5, an unnamed row — and
/// is written as a parameter is, without a name. <c>NOT DETERMINISTIC</c> is the default and is what no
/// stored flag says.</item>
/// <item><b>A parameter</b> — an input, an output, an argument, a returned value — is
/// <c>{name} {declared}[ NOT NULL][ COLLATE c][ DEFAULT src]</c>:
/// <c>input_proc_parameter: column_domain_or_non_array_type collate_clause default_par_opt</c>, with
/// NOT NULL closing <c>domain_or_non_array_type</c>. So NOT NULL comes before COLLATE and the default is
/// last — not a column's order, where the default comes first. <c>{declared}</c> is the name of a user
/// domain the parameter was declared with; <c>TYPE OF domain</c> or <c>TYPE OF COLUMN relation.column</c>
/// where the record says so (mechanism 1) — never <c>TYPE OF DOMAIN</c>: the grammar's <c>domain_type</c>
/// has no such production, DOMAIN being a non-reserved word it would read as the name; else the type
/// spelled out (<see cref="TypeSpeller"/>). COLLATE is asked of the types that take one, by the rule every
/// type goes by, of the parameter's own number — which, like a column's, is set by a COLLATE of its own
/// and by nothing else: live, a parameter declared on a collated domain carries none, though the
/// domain's row, which is the parameter's type, carries the domain's. Where one was declared it follows
/// the domain name or the type, where <c>collate_clause</c> takes it. The default is the catalog's stripped
/// source (<see cref="CatalogText.Default"/>): <c>= 3</c> and <c>DEFAULT NULL</c> arrive as <c>3</c> and
/// <c>NULL</c>, and one keyword is written for them all. An output parameter and a returned value take no
/// default (<c>output_proc_parameter</c>; a return type).</item>
/// <item><b>SQL SECURITY</b> — true DEFINER, false INVOKER, null nothing declared — is written where
/// <c>sql_security_clause_opt</c> stands: after the RETURNS list of a procedure, after DETERMINISTIC on a
/// function, right before AS.</item>
/// <item><b>The body</b> is the source as stored, trimmed, less one leading <c>AS</c> keyword where it
/// carries one. Live, Firebird 5.0.3 (<c>tools/live-check/phase2-live-facts.md</c>, §6.1), a procedure's
/// and a function's source carry none — <c>makeParseStr</c> starts at the first token of the body,
/// <c>BEGIN</c> or a <c>DECLARE</c> — while a trigger's begins with its own; the strip is for a source that
/// has one, and for one only: the keyword ends at a word boundary, so a body may begin with a comment
/// whose first letters are AS. PSQL text, not a literal: nothing in it is escaped or spelled again — but
/// its line breaks are made ours (<see cref="LineFeeds"/>): no <c>\r</c> is written. A PSQL routine
/// without a source fails — the body is the one thing only the catalog has, and a bare header is
/// refused.</item>
/// <item><b>An external-engine routine</b> (<see cref="ProcedureRecord.IsExternal"/>, a UDR's) has a header
/// and no PSQL body: <c>…\nEXTERNAL NAME 'entry'\nENGINE engine[ AS 'body']</c> —
/// <c>external_procedure_clause: procedure_clause_start external_clause external_body_clause_opt</c>. The
/// entry point is a literal and the engine a bare name (<c>valid_symbol_name</c>) — a name of blanks
/// fails, for the clause would end in ENGINE with nothing after it; <c>EXTERNAL ENGINE engine</c> where
/// no entry point is stored — an empty name would be another declaration; and the body string — what an
/// engine that needs one is given, a UDR routine's NULL — a literal after the engine, its line breaks
/// made ours as a body's are. Its clause takes
/// no SQL SECURITY, and it is never stubbed: its create is a header already, so it is written once, in
/// <see cref="Phase.RoutineStub"/> — where a view or a routine written later already finds it.</item>
/// <item><b>Stubs.</b> Where <see cref="DdlContext.Stubs"/> is on, every PSQL routine gets its header once
/// more first, with <c>BEGIN END</c> for a body (<see cref="Phase.RoutineStub"/>): a CHECK, a view or a
/// routine's body may call it, and the real body follows in <see cref="Phase.Routine"/> — the same CREATE
/// OR ALTER said again, with the source in it.</item>
/// <item><b>Comments</b> come after the definitions (<see cref="Phase.Comment"/>): the routine's own, then
/// <c>COMMENT ON PARAMETER r.a</c> per described parameter — a procedure's inputs before its outputs, a
/// function's arguments in their order. <c>COMMENT ON PARAMETER</c> is the engine's way for a function's
/// argument as much as for a procedure's parameter: <c>CommentOnNode::checkPermission</c>
/// (<c>DdlNodes.epp</c>, 5.0.3) looks the function up in <c>RDB$FUNCTION_ARGUMENTS</c> before the
/// procedure, and the text lands in that row's description.</item>
/// <item>Every create is a PSQL statement (<see cref="Artifact.Psql"/>): the renderer wraps it in a SET TERM
/// block, with a body or without — the stub and the external header have no semicolon of their own, and
/// share one block with the bodies around them either way. The owner is not written: the grants layer has
/// it.</item>
/// </list>
/// What cannot be spelled — a type or a collation the snapshot cannot resolve, a parameter whose
/// declaration the record does not name, a return argument the catalog has no row for, an external
/// routine that names no engine, a field no declaration makes — fails with the routine's name and the
/// parameter's, as every generator's does.
/// </summary>
public static class Routines
{
    /// <summary>The keyword a stored body may begin with.</summary>
    const string AsKeyword = "AS";

    /// <summary>What a stub says where the body goes: a block with nothing in it.</summary>
    const string EmptyBody = "BEGIN END";

    /// <summary>
    /// <c>RDB$PARAMETER_MECHANISM</c> and <c>RDB$ARGUMENT_MECHANISM</c> of a parameter declared
    /// <c>TYPE OF</c> a domain or a column; null or 0 of any other.
    /// </summary>
    const int TypeOfMechanism = 1;

    static readonly Layout Numbered = Layout.Preset(Layout.DefaultPreset);

    /// <summary>
    /// The artifacts of one procedure: its stub where the run writes stubs, its create — the stored body,
    /// or the external clause of an external-engine routine — then its comments.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A parameter's declaration cannot be spelled, the routine has no source to write, or the record
    /// says what no declaration makes.
    /// </exception>
    public static IReadOnlyList<Artifact> Procedure(ProcedureRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Procedure, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var owner = $"procedure {name}";

        var header = new StringBuilder("CREATE OR ALTER PROCEDURE ").Append(name);
        AppendParameters(header, " (", ")", r.InputParameters.Select(Decl.Of).ToArray(), ctx, owner, output: false);
        AppendParameters(header, "\nRETURNS (", ")", r.OutputParameters.Select(Decl.Of).ToArray(), ctx, owner, output: true);
        AppendSecurity(header, r.SqlSecurity, r.IsExternal, owner);

        var artifacts = new List<Artifact>();
        AppendCreate(artifacts, path, header.ToString(), r.IsExternal, r.Source, r.Entrypoint, r.EngineName, ctx, owner);
        Comments.Append(artifacts, path, "PROCEDURE", name, r.Description);
        foreach (var parameter in r.InputParameters.Concat(r.OutputParameters))
        {
            Comments.Append(artifacts, path, "PARAMETER", $"{name}.{Ident.Quote(parameter.Name, ctx.IsKeyword)}", parameter.Description);
        }
        return artifacts;
    }

    /// <summary>
    /// The artifacts of one function: its stub where the run writes stubs, its create — the stored body,
    /// or the external clause of an external-engine routine — then its comment.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// An argument's declaration cannot be spelled, the return argument is not where the record says or
    /// is a legacy UDF's, the routine has no source to write, or the record says what no declaration makes.
    /// </exception>
    public static IReadOnlyList<Artifact> Function(FunctionRecord r, DdlContext ctx)
    {
        var path = Numbered.PathFor(CategoryKey.Function, r.Name);
        var name = Ident.Quote(r.Name, ctx.IsKeyword);
        var owner = $"function {name}";

        // The returned value is the argument at RDB$RETURN_ARGUMENT — position 0 on a live Firebird 5. A
        // position of 1 or more is RETURNS PARAMETER n, a legacy UDF's declaration, and a legacy UDF is no
        // FunctionRecord. Every other row is a parameter, at 1 to n.
        var position = r.ReturnArgument ?? 0;
        if (position >= 1)
        {
            throw new InvalidOperationException(
                $"{owner} returns parameter {TypeSpeller.Num(position)}, which only the declaration of a legacy UDF does");
        }
        Decl? value = null;
        int? stray = null;
        var inputs = new List<Decl>();
        foreach (var argument in r.Arguments)
        {
            if (argument.Position == position)
            {
                value = Decl.Of(argument);
            }
            else if (argument.Position >= 1)
            {
                if (Named(argument.Name) is null)
                {
                    // A PSQL function's arguments are named; an unnamed row is a legacy UDF's.
                    throw new InvalidOperationException(
                        $"{owner} has an unnamed argument at position {TypeSpeller.Num(argument.Position)}, which no declaration of it makes");
                }
                inputs.Add(Decl.Of(argument));
            }
            else
            {
                // Nothing of the header it could be; said after the return is found to be missing, which
                // is the likelier reading of a row at another position.
                stray ??= argument.Position;
            }
        }
        var returned = value
            ?? throw new InvalidOperationException($"{owner} has no return argument at position {TypeSpeller.Num(position)} in the catalog");
        if (stray is int lost)
        {
            // Written nowhere, it would be lost without a sound.
            throw new InvalidOperationException(
                $"{owner} has an argument at position {TypeSpeller.Num(lost)} that is neither its return value nor a parameter");
        }

        var header = new StringBuilder("CREATE OR ALTER FUNCTION ").Append(name);
        AppendParameters(header, " (", ")", inputs.ToArray(), ctx, owner, output: false);
        header.Append("\nRETURNS ").Append(returned.Spelled(ctx, $"the return value of {owner}", named: false, mayDefault: false));
        if (r.Deterministic)
        {
            header.Append("\nDETERMINISTIC");
        }
        AppendSecurity(header, r.SqlSecurity, r.IsExternal, owner);

        var artifacts = new List<Artifact>();
        AppendCreate(artifacts, path, header.ToString(), r.IsExternal, r.Source, r.Entrypoint, r.EngineName, ctx, owner);
        Comments.Append(artifacts, path, "FUNCTION", name, r.Description);
        // COMMENT ON PARAMETER names a function's argument as it does a procedure's parameter: the engine
        // looks the function up in RDB$FUNCTION_ARGUMENTS before the procedure (CommentOnNode::
        // checkPermission, DdlNodes.epp) and stores the text in that row. The returned value is found by
        // its position, whatever its row's name: it is no parameter to name in a comment, and a
        // description on its row is not written.
        foreach (var argument in r.Arguments)
        {
            // Every argument at 1 or more was named above, or the routine failed; the returned value is at 0.
            if (argument.Position >= 1 && argument.Name is { } parameterName)
            {
                Comments.Append(artifacts, path, "PARAMETER", $"{name}.{Ident.Quote(parameterName, ctx.IsKeyword)}", argument.Description);
            }
        }
        return artifacts;
    }

    // The parameters between the brackets — " (" and ")" on the name's line, "\nRETURNS (" and ")" on a
    // line of their own — a comma and a blank between them; nothing at all for an empty list. An output
    // parameter takes no default.
    static void AppendParameters(StringBuilder sb, string open, string close, Decl[] parameters, DdlContext ctx, string owner, bool output)
    {
        if (parameters.Length == 0)
        {
            return;
        }
        sb.Append(open);
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }
            sb.Append(parameters[i].Spelled(ctx, parameters[i].Who(ctx, owner, output), named: true, mayDefault: !output));
        }
        sb.Append(close);
    }

    // "\nSQL SECURITY DEFINER|INVOKER" where the choice was declared, right before the AS of a PSQL
    // clause. An external routine's clause has no place for it — external_procedure_clause is the header
    // and the external clause — so a record with both says what no declaration makes.
    static void AppendSecurity(StringBuilder sb, bool? security, bool external, string owner)
    {
        if (security is not { } choice)
        {
            return;
        }
        if (external)
        {
            throw new InvalidOperationException($"{owner} is an external routine with a SQL SECURITY choice, which no declaration makes");
        }
        sb.Append("\nSQL SECURITY ").Append(choice ? "DEFINER" : "INVOKER");
    }

    // The stub where the run writes stubs and the routine has a body of its own, then the create: for an
    // external routine the header and the external clause — that is all of it, and its phase is the
    // stubs'; for a PSQL routine the header, AS and the stored body.
    static void AppendCreate(List<Artifact> artifacts, string path, string header, bool external, string? source, string? entrypoint,
        string? engine, DdlContext ctx, string owner)
    {
        if (!external && ctx.Stubs)
        {
            artifacts.Add(new Artifact(path, $"{header}\n{AsKeyword}\n{EmptyBody}", Psql: true, Phase: Phase.RoutineStub));
        }
        if (external)
        {
            // The engine is a bare symbol after ENGINE (valid_symbol_name): a name of blanks — a routine is
            // external when its engine name is not empty — would end the clause with nothing after it.
            if (Named(engine) is not { } named)
            {
                throw new InvalidOperationException($"{owner} is an external routine whose engine the catalog does not name");
            }
            var create = new StringBuilder(header).Append('\n').Append(External(entrypoint, named));
            // external_body_clause_opt: AS string — what an engine that needs a body text is given. It is
            // the same catalog column as a PSQL body, and its line breaks are made ours the same way.
            if (Named(source) is { } text)
            {
                create.Append($" {AsKeyword} ").Append(Literal.Quote(LineFeeds(text)));
            }
            artifacts.Add(new Artifact(path, create.ToString(), Psql: true, Phase: Phase.RoutineStub));
            return;
        }
        var body = Body(source) ?? throw new InvalidOperationException($"{owner} has no source in the catalog");
        artifacts.Add(new Artifact(path, $"{header}\n{AsKeyword}\n{body}", Psql: true, Phase: Phase.Routine));
    }

    // external_clause: "EXTERNAL NAME 'entry'\nENGINE engine" — or "EXTERNAL ENGINE engine" where nothing
    // names an entry point. The name is a string, the engine a bare symbol: quoted, it would not parse.
    static string External(string? entrypoint, string engine) =>
        Named(entrypoint) is { } named
            ? $"EXTERNAL NAME {Literal.Quote(named)}\nENGINE {engine}"
            : $"EXTERNAL ENGINE {engine}";

    // The body of a PSQL routine: the source as stored, trimmed, its line breaks made ours, without one
    // leading AS keyword and the blanks after it; null where nothing is left.
    static string? Body(string? source)
    {
        var text = source?.Trim();
        if (text is not { Length: > 0 })
        {
            return null;
        }
        text = LineFeeds(text);
        if (SaysAs(text))
        {
            text = text[AsKeyword.Length..].TrimStart();
        }
        return text is { Length: > 0 } body ? body : null;
    }

    /// <summary>
    /// The text with its line breaks made ours: a CRLF and a lone CR become LF, and no <c>\r</c> is written
    /// whatever editor the script the engine stored was written in. The breaks belong to the author's
    /// platform, not to the text: made one here, two dumps of one database compare equal at the artifact,
    /// which is where the round-trip is judged — a normalization at the writer would let a CR-sourced dump
    /// and an LF-sourced one differ with nothing to see it.
    /// </summary>
    static string LineFeeds(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // Whether the text begins with the keyword AS, whatever its case — and not another letter of a word.
    static bool SaysAs(string text) =>
        text.StartsWith(AsKeyword, StringComparison.OrdinalIgnoreCase)
        && (text.Length == AsKeyword.Length || !(char.IsLetterOrDigit(text[AsKeyword.Length]) || text[AsKeyword.Length] is '_' or '$'));

    // The text where it names something — blanks name nothing — trimmed; null otherwise.
    static string? Named(string? text) => text?.Trim() is { Length: > 0 } named ? named : null;

    /// <summary>
    /// What a parameter, an argument or a returned value was declared as and what the engine keeps with
    /// it: the fields <see cref="ProcedureParameterRecord"/> and <see cref="FunctionArgumentRecord"/>
    /// share, under one spelling — a procedure's outputs, its inputs, a function's arguments and its
    /// returned value are written alike.
    /// </summary>
    sealed record Decl(string Name, DataTypeInfo Type, string? DomainName, bool DomainUserDefined, int? Mechanism,
        string? TypeOfRelationName, string? TypeOfColumnName, string? DefaultSource, bool NotNull, int? CollationId)
    {
        public static Decl Of(ProcedureParameterRecord p) => new(p.Name, p.Type, p.DomainName, p.IsDomainUserDefined, p.Mechanism,
            p.TypeOfRelationName, p.TypeOfColumnName, p.DefaultSource, p.NotNull, p.CollationId);

        public static Decl Of(FunctionArgumentRecord a) => new(a.Name ?? "", a.Type, a.DomainName, a.IsDomainUserDefined,
            a.ArgumentMechanism, a.TypeOfRelationName, a.TypeOfColumnName, a.DefaultSource, a.NotNull, a.CollationId);

        /// <summary>The parameter by name, for a failure's message: "procedure P parameter A", or "… output parameter A".</summary>
        public string Who(DdlContext ctx, string owner, bool output = false) =>
            $"{owner} {(output ? "output parameter" : "parameter")} {Ident.Quote(Name, ctx.IsKeyword)}";

        /// <summary>
        /// The declaration as the header writes it: the name (left out for a returned value), what it was
        /// declared as, NOT NULL, COLLATE, then the default — where <paramref name="mayDefault"/> says
        /// one can be.
        /// <paramref name="who"/> names it in a failure's message.
        /// </summary>
        /// <exception cref="InvalidOperationException">The declaration cannot be spelled, or there is a default where none can be.</exception>
        public string Spelled(DdlContext ctx, string who, bool named, bool mayDefault)
        {
            var sb = new StringBuilder();
            if (named)
            {
                sb.Append(Ident.Quote(Name, ctx.IsKeyword)).Append(' ');
            }
            AppendDeclared(sb, ctx, who);
            if (NotNull)
            {
                sb.Append(" NOT NULL");
            }
            // The collation of the types that take one, by the rule every type goes by; a number on any
            // other type is catalog garbage and is never asked for.
            if (TypeSpeller.TakesCollation(Type))
            {
                sb.Append(TypeSpeller.Collation(CollationId, TypeSpeller.CharacterSet(Type, ctx, who).Id, ctx, who));
            }
            if (DefaultSource is { Length: > 0 } @default)
            {
                if (!mayDefault)
                {
                    throw new InvalidOperationException($"{who} has a default, which no declaration makes");
                }
                sb.Append(" DEFAULT ").Append(@default);
            }
            return sb.ToString();
        }

        // What it was declared as: TYPE OF a column or of a domain where the record says so (mechanism
        // 1), a user domain's name, else the type spelled out.
        void AppendDeclared(StringBuilder sb, DdlContext ctx, string who)
        {
            if (Mechanism is int mechanism && mechanism != 0)
            {
                if (mechanism != TypeOfMechanism)
                {
                    throw new InvalidOperationException($"{who} has mechanism {TypeSpeller.Num(mechanism)}, which no declaration spells");
                }
                // TYPE OF — and never TYPE OF DOMAIN: domain_type of the grammar is `TYPE OF name`.
                if (Named(TypeOfRelationName) is { } relation)
                {
                    if (Named(TypeOfColumnName) is not { } column)
                    {
                        throw new InvalidOperationException($"{who} is TYPE OF COLUMN without a column");
                    }
                    sb.Append("TYPE OF COLUMN ").Append(Ident.Quote(relation, ctx.IsKeyword)).Append('.').Append(Ident.Quote(column, ctx.IsKeyword));
                    return;
                }
                if (Named(DomainName) is { } typeOf)
                {
                    sb.Append("TYPE OF ").Append(Ident.Quote(typeOf, ctx.IsKeyword));
                    return;
                }
                throw new InvalidOperationException($"{who} is TYPE OF neither a domain nor a column");
            }
            if (DomainUserDefined)
            {
                if (Named(DomainName) is not { } domain)
                {
                    throw new InvalidOperationException($"{who} was declared with a domain the catalog does not name");
                }
                // The domain is the type: its own type is never spelled in its place.
                sb.Append(Ident.Quote(domain, ctx.IsKeyword));
                return;
            }
            sb.Append(TypeSpeller.Spell(Type, ctx, who));
        }
    }
}
