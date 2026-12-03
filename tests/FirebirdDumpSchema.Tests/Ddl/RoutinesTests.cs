namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Routines.Procedure"/> and <see cref="Routines.Function"/> — a routine's DDL from its
/// record and a <see cref="DdlContext"/>: the header rebuilt from the metadata — the parameters with what
/// the engine keeps with each, the return list or type, DETERMINISTIC, SQL SECURITY — and the body, which
/// only the catalog has, behind our own <c>AS</c>; an external-engine routine as its header and the
/// external clause; a stub before a PSQL routine's body where the run writes stubs; the comments after.
/// These strings are the canonical output of the product (ADR-0002); the seed database's routines are the
/// data where they have them, so the round-trip of Task 24 meets exactly these.
/// </summary>
public class RoutinesTests : IDisposable
{
    // A routine's grants go through the grants layer, which reaches the Log with a warning; the scope
    // puts the Log back.
    readonly LogScope log = new();

    public void Dispose() => log.Dispose();

    // -- inputs --

    // UTF8 is the database's default in the seed; the id is the engine's own.
    static readonly CharacterSetRecord Utf8 = new("UTF8", 4, "UTF8", 4, "SYSDBA", null, 1);

    // UNICODE_CI_AI is collation 4 of UTF8 (live).
    static readonly CollationRecord UnicodeCiAi = new("UNICODE_CI_AI", 4, 4, "UNICODE", 7, null, "SYSDBA", null, 1);

    static DdlContext Context(bool stubs = false, Func<string, bool>? isKeyword = null, IReadOnlyList<PrivilegeRow>? privileges = null) =>
        new(privileges ?? [], isKeyword ?? Keywords.IsKeyword, "SYSDBA", [Utf8], [UnicodeCiAi], "UTF8", stubs);

    // An EXECUTE privilege on the routine, granted by the database's owner.
    static PrivilegeRow Granted(string routine, int subjectType, string grantee = "U1", int userType = 8) =>
        new(grantee, 'X', routine, subjectType, userType, null, false, "SYSDBA");

    // A type as RDB$FIELDS stores it, by the columns a declaration reads.
    static DataTypeInfo Type(int fieldType, int subType = 0, int length = 0, int scale = 0, int? precision = null,
        int? characters = null, int? charset = null, int? collation = null, int? segment = null) =>
        new(fieldType, subType, length, scale, precision, characters, charset, collation, segment, null, null);

    static DataTypeInfo Integer() => Type(8, 0, 4);

    static DataTypeInfo Varchar(int characters = 10, int? collation = 0) =>
        Type(37, 0, characters * 4, 0, characters: characters, charset: 4, collation: collation);

    // DECIMAL(12,2) as LC_DOM_DEC stores it (live).
    static DataTypeInfo Decimal() => Type(16, 2, 8, -2, 12);

    static ProcedureParameterRecord Param(string name, int position = 0, DataTypeInfo? type = null, string? @default = null,
        bool notNull = false, string domain = "RDB$1", bool domainUserDefined = false, int? mechanism = 0,
        string? typeOfRelation = null, string? typeOfColumn = null, int? collation = null, string? description = null) =>
        new("P", name, position, type ?? Integer(), domain, domainUserDefined, mechanism, typeOfRelation, typeOfColumn, @default,
            notNull, collation, description);

    static ProcedureRecord Proc(string name = "P", ProcedureParameterRecord[]? inputs = null, ProcedureParameterRecord[]? outputs = null,
        string? source = "BEGIN END", bool? security = null, string? engine = null, string? entrypoint = null,
        string? description = null) =>
        new(name, source, security, engine, entrypoint, 1, inputs ?? [], outputs ?? [], "SYSDBA", description, 0);

    static FunctionArgumentRecord Arg(string? name, int position, DataTypeInfo? type = null, string? @default = null,
        bool notNull = false, string? domain = "RDB$1", bool domainUserDefined = false, int? mechanism = 0,
        string? typeOfRelation = null, string? typeOfColumn = null, int? collation = null, string? description = null) =>
        new("F", position, name, null, type ?? Integer(), domain, domainUserDefined, mechanism, typeOfRelation, typeOfColumn,
            @default, notNull, collation, description);

    // The returned value: the argument at position 0, unnamed — the shape of a live Firebird 5.
    static FunctionArgumentRecord Ret(DataTypeInfo type, bool notNull = false, int position = 0, int? collation = null, string? @default = null,
        string? description = null) =>
        Arg(null, position, type, @default: @default, notNull: notNull, collation: collation, description: description);

    static FunctionRecord Function(string name = "F", FunctionArgumentRecord[]? arguments = null, string? source = "BEGIN END",
        bool deterministic = false, bool? security = null, string? engine = null, string? entrypoint = null,
        string? description = null, int? returnArgument = 0) =>
        new(name, source, engine, entrypoint, deterministic, security, returnArgument, arguments ?? [Ret(Integer())], "SYSDBA",
            description, 0);

    static Artifact Psql(string path, string sql, Phase phase) => new(path, sql, phase, Psql: true);

    static Artifact In(string path, string sql, Phase phase) => new(path, sql, phase, Psql: false);

    const string ProcPath = "11_PROCEDURES/P.sql";
    const string FuncPath = "09_FUNCTIONS/F.sql";

    // The numbered layout's file for a routine: named after it, whatever its name is.
    static string ProcPathOf(string procedure) => $"11_PROCEDURES/{procedure}.sql";

    static string FuncPathOf(string function) => $"09_FUNCTIONS/{function}.sql";

    // ---- the procedure ----

    [Fact]
    public void A_procedure_is_its_rebuilt_header_and_the_stored_body_in_one_psql_artifact()
    {
        // The header is rebuilt from the records — the inputs on the name's line, the outputs on a RETURNS
        // line of their own — and the body is RDB$PROCEDURE_SOURCE as stored, behind an AS of our own.
        // PSQL: the body has semicolons of its own, so the renderer sets a terminator for it.
        var procedure = Proc(
            inputs: [Param("A"), Param("B", 1, Varchar(10), @default: "'x'")],
            outputs: [Param("R"), Param("S", 1, Varchar(40))],
            source: "BEGIN\n    R = :A;\n    S = 'it''s';\nEND");
        Assert.Equal(
            [Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER, B VARCHAR(10) DEFAULT 'x')\nRETURNS (R INTEGER, S VARCHAR(40))\nAS\nBEGIN\n    R = :A;\n    S = 'it''s';\nEND", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_procedure_without_parameters_has_no_parentheses_and_no_returns()
    {
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(Proc(), Context()));
    }

    [Fact]
    public void A_procedure_with_outputs_only_has_a_returns_line_and_no_parentheses()
    {
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nRETURNS (B INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(Proc(outputs: [Param("B")]), Context()));
    }

    [Fact]
    public void A_procedure_with_inputs_only_has_them_on_the_names_line()
    {
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(Proc(inputs: [Param("A")]), Context()));
    }

    [Fact]
    public void Several_parameters_are_separated_by_a_comma_and_a_blank()
    {
        var procedure = Proc(inputs: [Param("A"), Param("B", 1), Param("C", 2)], outputs: [Param("X"), Param("Y", 1), Param("Z", 2)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER, B INTEGER, C INTEGER)\nRETURNS (X INTEGER, Y INTEGER, Z INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    // ---- the body ----

    [Theory]
    [InlineData("BEGIN END", "BEGIN END")]                                // the live shape: an empty block, as stored
    [InlineData("BEGIN\n  B = A;\nEND", "BEGIN\n  B = A;\nEND")]           // the live shape: nothing added, nothing cut
    [InlineData("DECLARE I INTEGER;\nBEGIN END", "DECLARE I INTEGER;\nBEGIN END")] // a body starts with its local declarations
    [InlineData("AS BEGIN END", "BEGIN END")]                             // a source carrying its own AS, as a trigger's does
    [InlineData("as\nBEGIN END", "BEGIN END")]                            // the keyword, whatever its case
    [InlineData("  BEGIN END\n", "BEGIN END")]                            // the blanks around the source are not the body's
    [InlineData("/* AS */ BEGIN END", "/* AS */ BEGIN END")]              // the keyword is the first word, not the first letters
    [InlineData("ASSEMBLE BEGIN END", "ASSEMBLE BEGIN END")]              // … and a word boundary ends it
    [InlineData("AS\r\nBEGIN END", "BEGIN END")]                          // the keyword, a CRLF, the body: stripped all the same
    [InlineData("AS\rBEGIN END", "BEGIN END")]                            // … and with a lone CR
    public void The_body_is_the_source_as_stored_less_one_leading_as_keyword(string source, string body)
    {
        // Live, Firebird 5.0.3 (tools/live-check/phase2-live-facts.md §6.1): a procedure's and a function's
        // source carry no AS — the engine stores from the first token of the body — while a trigger's
        // begins with its own. One leading AS is taken off when there is one, and only then; a second one
        // is the body's.
        Assert.Equal([Psql(ProcPath, $"CREATE OR ALTER PROCEDURE P\nAS\n{body}", Phase.Routine)],
            Routines.Procedure(Proc(source: source), Context()));
    }

    [Fact]
    public void Only_one_leading_as_is_taken_off()
    {
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nAS\nAS BEGIN END", Phase.Routine)],
            Routines.Procedure(Proc(source: "AS AS BEGIN END"), Context()));
    }

    [Fact]
    public void A_body_goes_in_raw_with_its_quotes_and_its_line_comments()
    {
        // The body is PSQL text, not a literal: a doubled quote in it is what its author wrote, a double
        // hyphen is the author's comment, and nothing in it is spelled or escaped again.
        const string body = "BEGIN\n  X = 'it''s -- not a comment'; -- a comment\n  Y = 'a;b';\nEND";
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nAS\n" + body, Phase.Routine)],
            Routines.Procedure(Proc(source: body), Context()));
    }

    [Fact]
    public void A_body_s_carriage_returns_are_written_as_line_feeds()
    {
        // No \r in anything fb-dump writes (AGENTS.md). A source stored from a script written on Windows
        // keeps its CRs in the catalog; they are the line breaks of the author's editor, not of the body,
        // so a CRLF and a lone CR come out as LF. What is written instead of them is the body's own
        // otherwise: nothing else in the source changes.
        const string expected = "CREATE OR ALTER PROCEDURE P\nAS\nBEGIN\n  B = A;\nEND";
        Assert.Equal([Psql(ProcPath, expected, Phase.Routine)],
            Routines.Procedure(Proc(source: "BEGIN\r\n  B = A;\r\nEND"), Context()));
        Assert.Equal([Psql(ProcPath, expected, Phase.Routine)],
            Routines.Procedure(Proc(source: "BEGIN\r  B = A;\rEND"), Context()));
        Assert.Equal([Psql(ProcPath, expected, Phase.Routine)],
            Routines.Procedure(Proc(source: "BEGIN\r\n  B = A;\nEND"), Context()));
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nAS\nBEGIN\n    RETURN 1;\nEND", Phase.Routine)],
            Routines.Function(Function(source: "BEGIN\r\n    RETURN 1;\nEND"), Context()));
        // The body string of an external routine is the same catalog column, through the other clause.
        var external = Proc(source: "line 1;\r\nline 2;\r", engine: "JAVA", entrypoint: "m!e");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'm!e'\nENGINE JAVA AS 'line 1;\nline 2;'", Phase.RoutineStub)],
            Routines.Procedure(external, Context()));
        Assert.All(
            Routines.Procedure(Proc(source: "BEGIN\r\n  B = A;\r\nEND", description: "d"), Context(stubs: true))
                .Concat(Routines.Procedure(external, Context()))
                .Concat(Routines.Function(Function(source: "BEGIN\r\n  RETURN 1;\rEND"), Context())),
            a => Assert.DoesNotContain("\r", a.Sql));
    }

    // ---- the parameters ----

    [Fact]
    public void A_default_is_the_catalogs_stripped_source_after_one_default_keyword()
    {
        // RDB$DEFAULT_SOURCE loses its keyword at the read (CatalogText.Default): `= 3` and `DEFAULT NULL`
        // arrive as `3` and `NULL`, and one spelling is written for them all.
        var procedure = Proc(inputs:
        [
            Param("A_ID", @default: "1"),
            Param("A_DOM", 1, domain: "LC_DOM_INT", domainUserDefined: true, @default: "3"),
            Param("A_NAME", 2, Varchar(40), @default: "NULL"),
        ]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_ID INTEGER DEFAULT 1, A_DOM LC_DOM_INT DEFAULT 3, A_NAME VARCHAR(40) DEFAULT NULL)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_parameter_declared_with_a_domain_is_written_by_that_domains_name()
    {
        // The domain is the type, and the domain's type is never spelled in its place.
        var procedure = Proc(inputs: [Param("A_DOMTYPE", type: Varchar(40), domain: "LC_DOM_STR", domainUserDefined: true)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_DOMTYPE LC_DOM_STR)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_type_of_domain_parameter_is_written_type_of_the_domain()
    {
        // Mechanism 1 with a domain and no column. The word DOMAIN is not written: domain_type of the
        // grammar is `TYPE OF name`, and DOMAIN — a non-reserved word — would be read as the name.
        var procedure = Proc(inputs: [Param("A_TYPEOF", type: Decimal(), domain: "LC_DOM_DEC", domainUserDefined: true, mechanism: 1)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_TYPEOF TYPE OF LC_DOM_DEC)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_type_of_column_parameter_names_the_column_with_its_relation()
    {
        // Mechanism 1 with a relation: the engine keeps the column in RDB$RELATION_NAME and RDB$FIELD_NAME.
        var toc = Proc(inputs: [Param("A_TOC", domain: "RDB$23", mechanism: 1, typeOfRelation: "LC_CHILD", typeOfColumn: "QTY")]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_TOC TYPE OF COLUMN LC_CHILD.QTY)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(toc, Context()));
        // Both are identifiers, and quoted as any other when they need it.
        var quoted = Proc(inputs: [Param("A", mechanism: 1, typeOfRelation: "ORDER", typeOfColumn: "POSITION")]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A TYPE OF COLUMN \"ORDER\".\"POSITION\")\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(quoted, Context()));
    }

    [Fact]
    public void Not_null_precedes_the_collation_and_the_default_comes_last()
    {
        // input_proc_parameter: column_domain_or_non_array_type collate_clause default_par_opt, and NOT
        // NULL closes domain_or_non_array_type (parse.y 5.0.3) — not a column's order, where the default
        // comes before NOT NULL. The same for an argument declared with a domain or TYPE OF. The
        // parameters without a default come first, as the engine requires of a list (live: "parameter
        // defaults last") — a defaulted row before a plain one is no header a catalog can hold.
        var procedure = Proc(inputs:
        [
            Param("A_NN", notNull: true),
            Param("A_TOC", 1, mechanism: 1, typeOfRelation: "LC_CHILD", typeOfColumn: "QTY", notNull: true),
            Param("A_NAME", 2, Varchar(40), collation: 4, notNull: true, @default: "NULL"),
            Param("A_DOM", 3, domain: "LC_DOM_INT", domainUserDefined: true, notNull: true, @default: "3"),
        ]);
        Assert.Equal(
            [Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_NN INTEGER NOT NULL, A_TOC TYPE OF COLUMN LC_CHILD.QTY NOT NULL, A_NAME VARCHAR(40) NOT NULL COLLATE UNICODE_CI_AI DEFAULT NULL, A_DOM LC_DOM_INT NOT NULL DEFAULT 3)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_character_parameter_carries_its_collation_unless_it_is_the_sets_default()
    {
        // The parameter's own RDB$COLLATION_ID, through the rule every type goes by (TypeSpeller.Collation):
        // written when it names another collation than its character set's default, left out when it is
        // the default — number 0, the set's own — or there is none.
        var declared = Proc(inputs: [Param("A", type: Varchar(40), collation: 4)], outputs: [Param("R", type: Varchar(40), collation: 4)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A VARCHAR(40) COLLATE UNICODE_CI_AI)\nRETURNS (R VARCHAR(40) COLLATE UNICODE_CI_AI)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(declared, Context()));
        const string bare = "CREATE OR ALTER PROCEDURE P (A VARCHAR(40))\nRETURNS (R VARCHAR(40))\nAS\nBEGIN END";
        Assert.Equal([Psql(ProcPath, bare, Phase.Routine)],
            Routines.Procedure(Proc(inputs: [Param("A", type: Varchar(40), collation: 0)], outputs: [Param("R", type: Varchar(40), collation: 0)]), Context()));
        Assert.Equal([Psql(ProcPath, bare, Phase.Routine)],
            Routines.Procedure(Proc(inputs: [Param("A", type: Varchar(40))], outputs: [Param("R", type: Varchar(40))]), Context()));
    }

    [Fact]
    public void A_domain_parameter_writes_only_the_collation_declared_on_it()
    {
        // Live, the seed's A_DOMTYPE LC_DOM_STR on a domain declared COLLATE UNICODE_CI_AI (wave-dump.txt):
        // the parameter's own RDB$COLLATION_ID is NULL — as a column's is, it is set by a COLLATE of its own
        // and by nothing else — while the domain's row, which is the parameter's Type, carries 4. So the
        // domain's collation is not the parameter's to write: nothing for A_DOMTYPE, and the name after
        // the domain name where a COLLATE was declared on the parameter, which is where the grammar's
        // collate_clause takes it. (The declared case is by the grammar; the seed has none.)
        var inherited = Proc(inputs: [Param("A_DOMTYPE", type: Varchar(40, collation: 4), domain: "LC_DOM_STR", domainUserDefined: true)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_DOMTYPE LC_DOM_STR)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(inherited, Context()));
        var declared = Proc(inputs: [Param("A_DOMTYPE", type: Varchar(40, collation: 4), collation: 4, domain: "LC_DOM_STR", domainUserDefined: true)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A_DOMTYPE LC_DOM_STR COLLATE UNICODE_CI_AI)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(declared, Context()));
    }

    [Fact]
    public void A_non_character_parameter_is_never_asked_for_a_collation()
    {
        // A number in RDB$COLLATION_ID of anything else is catalog garbage, not a clause.
        var procedure = Proc(inputs: [Param("A", type: Integer(), collation: 4)]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void A_parameter_s_type_is_spelled_by_the_one_speller()
    {
        var procedure = Proc(inputs:
        [
            Param("A", 0, Type(261, 1, 8, segment: 80, charset: 4, collation: 0)),
            Param("B", 1, Type(7, 1, 2, -2, 5)),
            Param("C", 2, Type(16, 0, 8)),
            Param("D", 3, Type(23)),
            Param("E", 4, Type(37, 0, 40, 0, characters: 10, charset: 4, collation: 0)),
        ]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A BLOB SUB_TYPE 1, B NUMERIC(5,2), C BIGINT, D BOOLEAN, E VARCHAR(10))\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void The_parameters_are_written_in_the_order_the_record_carries_them()
    {
        // The reader hands them by position; the generator does not sort — the caller's order is the
        // declaration's.
        var procedure = Proc(inputs: [Param("B", position: 1), Param("A")], outputs: [Param("Y", position: 1), Param("X")]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (B INTEGER, A INTEGER)\nRETURNS (Y INTEGER, X INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    // ---- the sql security ----

    [Fact]
    public void A_declared_sql_security_follows_the_returns_list_and_precedes_the_as()
    {
        // psql_procedure_clause: procedure_clause_start sql_security_clause_opt AS (parse.y 5.0.3). True
        // is DEFINER, false INVOKER; null — Firebird 3, or never declared — writes nothing.
        var definer = Proc(inputs: [Param("A")], outputs: [Param("B")], security: true);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nRETURNS (B INTEGER)\nSQL SECURITY DEFINER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(definer, Context()));
        var invoker = Proc(security: false);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nSQL SECURITY INVOKER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(invoker, Context()));
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(Proc(), Context()));
    }

    // ---- the external-engine routine ----

    [Fact]
    public void An_external_engine_procedure_is_its_header_and_the_external_clause_and_no_body()
    {
        // external_procedure_clause: procedure_clause_start external_clause — the entry point a string,
        // the engine a bare name; no AS and no body (parse.y 5.0.3; the seed's LC_PROC_UDR). Its create
        // is all there is of it, so it is its own stub: phase RoutineStub, where a view or a routine
        // created later can already call it.
        var procedure = Proc(inputs: [Param("CNT")], outputs: [Param("ID")], source: null, engine: "UDR", entrypoint: "udrcpp_example!gen_rows");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (CNT INTEGER)\nRETURNS (ID INTEGER)\nEXTERNAL NAME 'udrcpp_example!gen_rows'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void An_external_procedure_without_parameters_has_no_parentheses()
    {
        var procedure = Proc(source: null, engine: "UDR", entrypoint: "m!e");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void An_entry_point_is_a_literal_with_its_quotes_doubled_and_the_engine_is_written_bare()
    {
        var procedure = Proc(source: null, engine: "UDR", entrypoint: "it's!e");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'it''s!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void An_external_procedure_with_no_entry_point_names_its_engine_alone()
    {
        // external_clause: `EXTERNAL NAME string ENGINE name`, or `EXTERNAL ENGINE name` for a routine
        // declared without a name. An empty name would be another declaration.
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL ENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(Proc(source: null, engine: "UDR"), Context()));
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL ENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(Proc(source: null, engine: "UDR", entrypoint: "  "), Context()));
    }

    [Fact]
    public void An_external_routine_whose_engine_name_is_blank_fails_naming_it()
    {
        // A routine is external when its engine name is not empty — blanks included — and the engine is
        // written as a bare symbol: a name of blanks would end the clause in ENGINE with nothing after it.
        var procedure = Assert.Throws<InvalidOperationException>(() =>
            Routines.Procedure(Proc(source: null, engine: "  ", entrypoint: "e!p"), Context()));
        Assert.Equal("procedure P is an external routine whose engine the catalog does not name", procedure.Message);
        var function = Assert.Throws<InvalidOperationException>(() =>
            Routines.Function(Function(source: null, engine: "\t", entrypoint: "e!p"), Context()));
        Assert.Equal("function F is an external routine whose engine the catalog does not name", function.Message);
    }

    [Fact]
    public void The_body_string_of_an_external_procedure_follows_the_engine_as_a_literal()
    {
        // external_body_clause_opt: AS string — the text an engine that needs one is given; a UDR
        // routine's is NULL, and nothing is written for it.
        var withBody = Proc(source: "it's the source", engine: "JAVA", entrypoint: "m!e");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'm!e'\nENGINE JAVA AS 'it''s the source'", Phase.RoutineStub)],
            Routines.Procedure(withBody, Context()));
        var without = Proc(source: " \n", engine: "JAVA", entrypoint: "m!e");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'm!e'\nENGINE JAVA", Phase.RoutineStub)],
            Routines.Procedure(without, Context()));
    }

    [Fact]
    public void An_external_procedure_s_comments_follow_its_create()
    {
        var procedure = Proc(source: null, engine: "UDR", entrypoint: "m!e", inputs: [Param("A", description: "a count")], description: "makes rows");
        Assert.Equal(
        [
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub),
            In(ProcPath, "COMMENT ON PROCEDURE P IS 'makes rows'", Phase.Comment),
            In(ProcPath, "COMMENT ON PARAMETER P.A IS 'a count'", Phase.Comment),
        ], Routines.Procedure(procedure, Context()));
    }

    // ---- the stubs ----

    [Fact]
    public void With_stubs_off_a_psql_procedure_is_written_once()
    {
        var procedure = Proc(inputs: [Param("A")]);
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context(stubs: false)));
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Procedure(procedure, Context()));
    }

    [Fact]
    public void With_stubs_on_a_psql_procedure_gets_its_header_with_an_empty_body_before_its_body()
    {
        // Script mode: the header first, with BEGIN END for a body, so that whatever calls the procedure
        // — a CHECK, a view, a routine written before it — finds it; the body follows as a statement of
        // its own, the same CREATE OR ALTER said again with the source in it. The stub is the whole
        // header, SQL SECURITY included.
        var procedure = Proc(inputs: [Param("A")], outputs: [Param("B")], source: "BEGIN\n  B = A;\nEND", security: true);
        // The same routine, stubs off: the body alone.
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nRETURNS (B INTEGER)\nSQL SECURITY DEFINER\nAS\nBEGIN\n  B = A;\nEND", Phase.Routine)],
            Routines.Procedure(procedure, Context(stubs: false)));
        Assert.Equal(
        [
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nRETURNS (B INTEGER)\nSQL SECURITY DEFINER\nAS\nBEGIN END", Phase.RoutineStub),
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nRETURNS (B INTEGER)\nSQL SECURITY DEFINER\nAS\nBEGIN\n  B = A;\nEND", Phase.Routine),
        ], Routines.Procedure(procedure, Context(stubs: true)));
    }

    [Fact]
    public void An_external_procedure_is_never_stubbed()
    {
        // Its create is already a header; there is nothing to put before it.
        var procedure = Proc(source: null, engine: "UDR", entrypoint: "e!p");
        Assert.Equal([Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'e!p'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Procedure(procedure, Context(stubs: true)));
    }

    [Fact]
    public void A_fresh_context_does_not_stub()
    {
        Assert.False(new DdlContext([], null, null).Stubs);
        Assert.False(Context().Stubs);
        Assert.True(Context(stubs: true).Stubs);
    }

    // ---- the comments ----

    [Fact]
    public void The_procedure_s_comment_and_its_described_parameters_come_after_the_body()
    {
        // The procedure's own comment first, then one per described parameter — the inputs before the
        // outputs, each in its order — as COMMENT ON PARAMETER, the one form the engine takes for a
        // parameter (live, 5.0.3). A comment is an artifact of its own, after every definition.
        var procedure = Proc(
            inputs: [Param("A", description: "the count"), Param("B", 1)],
            outputs: [Param("R", description: "it's\nfound"), Param("S", 1)],
            description: "does it");
        Assert.Equal(
        [
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER, B INTEGER)\nRETURNS (R INTEGER, S INTEGER)\nAS\nBEGIN END", Phase.Routine),
            In(ProcPath, "COMMENT ON PROCEDURE P IS 'does it'", Phase.Comment),
            In(ProcPath, "COMMENT ON PARAMETER P.A IS 'the count'", Phase.Comment),
            In(ProcPath, "COMMENT ON PARAMETER P.R IS 'it''s\nfound'", Phase.Comment),
        ], Routines.Procedure(procedure, Context()));
    }

    // ---- the grants ----

    [Fact]
    public void A_procedure_s_execute_grants_follow_its_comments_and_its_owner_s_own_are_left_out()
    {
        // GRANT EXECUTE ON PROCEDURE — the procedure's namespace, RDB$OBJECT_TYPE 5 — is the last
        // statement of its file, after every comment, through the grants layer with the procedure's owner
        // handed to it: the owner's own row is implicit and is left out. The seed's LC_PROC_SEL grant
        // (live). An external routine's file ends the same way.
        var procedure = Proc(description: "p", inputs: [Param("A", description: "d")]);
        var ctx = Context(privileges: [Granted("P", 5), Granted("P", 5, grantee: "SYSDBA")]);
        Assert.Equal(
        [
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", Phase.Routine),
            In(ProcPath, "COMMENT ON PROCEDURE P IS 'p'", Phase.Comment),
            In(ProcPath, "COMMENT ON PARAMETER P.A IS 'd'", Phase.Comment),
            In(ProcPath, "GRANT EXECUTE ON PROCEDURE P TO USER U1", Phase.Grant),
        ], Routines.Procedure(procedure, ctx));
        var external = Proc(source: null, engine: "UDR", entrypoint: "e!p");
        Assert.Equal(
        [
            Psql(ProcPath, "CREATE OR ALTER PROCEDURE P\nEXTERNAL NAME 'e!p'\nENGINE UDR", Phase.RoutineStub),
            In(ProcPath, "GRANT EXECUTE ON PROCEDURE P TO USER U1", Phase.Grant),
        ], Routines.Procedure(external, ctx));
    }

    [Fact]
    public void A_function_s_execute_grants_follow_its_comments()
    {
        // GRANT EXECUTE ON FUNCTION — RDB$OBJECT_TYPE 15 — after the comments; a role is written with its
        // keyword, as the grants layer spells a grantee of every kind, and the owner's own row is left
        // out. The seed's LC_FN_DOUBLE grant (live).
        var function = Function(arguments: [Ret(Integer()), Arg("A", 1, description: "d")], description: "f");
        var ctx = Context(privileges: [Granted("F", 15, grantee: "LC_ROLE1", userType: 13), Granted("F", 15, grantee: "SYSDBA")]);
        Assert.Equal(
        [
            Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER)\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine),
            In(FuncPath, "COMMENT ON FUNCTION F IS 'f'", Phase.Comment),
            In(FuncPath, "COMMENT ON PARAMETER F.A IS 'd'", Phase.Comment),
            In(FuncPath, "GRANT EXECUTE ON FUNCTION F TO ROLE LC_ROLE1", Phase.Grant),
        ], Routines.Function(function, ctx));
    }

    // ---- names ----

    [Fact]
    public void A_keyword_procedure_or_parameter_name_is_quoted_and_the_parameter_comment_with_it()
    {
        var procedure = Proc(name: "SESSION", inputs: [Param("ORDER", description: "the order")], description: "a keyword for both");
        Assert.Equal(
        [
            Psql(ProcPathOf("SESSION"), "CREATE OR ALTER PROCEDURE \"SESSION\" (\"ORDER\" INTEGER)\nAS\nBEGIN END", Phase.Routine),
            In(ProcPathOf("SESSION"), "COMMENT ON PROCEDURE \"SESSION\" IS 'a keyword for both'", Phase.Comment),
            In(ProcPathOf("SESSION"), "COMMENT ON PARAMETER \"SESSION\".\"ORDER\" IS 'the order'", Phase.Comment),
        ], Routines.Procedure(procedure, Context()));
    }

    // ---- failures ----

    [Fact]
    public void A_psql_procedure_without_a_source_fails_naming_it()
    {
        // The body is the one thing only the catalog has: where nothing is stored there is no statement
        // that would be this procedure — a bare header is refused — so it fails rather than written.
        const string expected = "procedure P has no source in the catalog";
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => Routines.Procedure(Proc(source: null), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => Routines.Procedure(Proc(source: " \n"), Context())).Message);
        Assert.Equal(expected, Assert.Throws<InvalidOperationException>(() => Routines.Procedure(Proc(source: "AS"), Context())).Message);
    }

    [Fact]
    public void An_output_parameter_with_a_default_fails_naming_the_procedure_and_the_parameter()
    {
        // output_proc_parameter takes a type and a collation (parse.y); no declaration puts a default there.
        var procedure = Proc(outputs: [Param("R", @default: "1")]);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Procedure(procedure, Context()));
        Assert.Equal("procedure P output parameter R has a default, which no declaration makes", error.Message);
    }

    [Fact]
    public void An_external_procedure_with_a_sql_security_choice_fails_naming_it()
    {
        // external_procedure_clause is the header and the external clause: sql_security_clause_opt is
        // the PSQL clause's alone, and no declaration of an external routine makes the choice.
        var procedure = Proc(source: null, engine: "UDR", entrypoint: "e!p", security: true);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Procedure(procedure, Context()));
        Assert.Equal("procedure P is an external routine with a SQL SECURITY choice, which no declaration makes", error.Message);
    }

    [Fact]
    public void A_parameter_whose_declaration_cannot_be_read_fails_naming_the_procedure_and_the_parameter()
    {
        static string Failure(ProcedureParameterRecord parameter) =>
            Assert.Throws<InvalidOperationException>(() => Routines.Procedure(Proc(inputs: [parameter]), Context())).Message;

        Assert.Equal("procedure P parameter A has mechanism 2, which no declaration spells",
            Failure(Param("A", mechanism: 2)));
        Assert.Equal("procedure P parameter A is TYPE OF neither a domain nor a column",
            Failure(Param("A", domain: "", mechanism: 1)));
        Assert.Equal("procedure P parameter A is TYPE OF COLUMN without a column",
            Failure(Param("A", mechanism: 1, typeOfRelation: "T", typeOfColumn: null)));
        Assert.Equal("procedure P parameter A is TYPE OF COLUMN without a column",
            Failure(Param("A", mechanism: 1, typeOfRelation: "T", typeOfColumn: " ")));
        Assert.Equal("procedure P parameter A was declared with a domain the catalog does not name",
            Failure(Param("A", domain: "", domainUserDefined: true)));
        Assert.Equal("procedure P parameter A has field type 45, which no declaration spells",
            Failure(Param("A", type: Type(45, length: 8))));
        Assert.Equal("procedure P parameter A names collation 99 of character set 4, which the snapshot does not have",
            Failure(Param("A", type: Varchar(40), collation: 99)));
    }

    // ---- what every generator promises ----

    [Fact]
    public void Every_procedure_artifact_is_unterminated_in_the_procedures_file_and_the_creates_are_psql()
    {
        var procedure = Proc(inputs: [Param("A", description: "d")], source: "BEGIN END", description: "p");
        var artifacts = Routines.Procedure(procedure, Context(stubs: true)).ToList();
        Assert.Equal([Phase.RoutineStub, Phase.Routine, Phase.Comment, Phase.Comment], artifacts.Select(a => a.Phase));
        Assert.Equal([true, true, false, false], artifacts.Select(a => a.Psql));
        Assert.All(artifacts, a =>
        {
            Assert.StartsWith("11_PROCEDURES/", a.Path);
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.DoesNotContain("\r", a.Sql);
        });
        // No terminator: the renderer adds the SET TERM one.
        Assert.All(artifacts.Where(a => a.Psql), a => Assert.False(a.Sql.EndsWith(";") || a.Sql.EndsWith("^")));
        Assert.DoesNotContain(";", artifacts[0].Sql);
        Assert.Equal("CREATE OR ALTER PROCEDURE P (A INTEGER)\nAS\nBEGIN END", artifacts[0].Sql);
    }

    // ---- the function ----

    [Fact]
    public void A_function_is_its_rebuilt_header_and_the_stored_body_in_one_psql_artifact()
    {
        var function = Function(arguments: [Ret(Integer()), Arg("A", 1)], source: "BEGIN\n    RETURN A;\nEND");
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER)\nRETURNS INTEGER\nAS\nBEGIN\n    RETURN A;\nEND", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void A_function_without_arguments_has_no_parentheses()
    {
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(Function(), Context()));
    }

    [Fact]
    public void A_deterministic_function_says_so_on_a_line_of_its_own_before_the_as()
    {
        // function_clause_start ends in deterministic_opt (parse.y 5.0.3): DETERMINISTIC follows the
        // return type; NOT DETERMINISTIC is the default and is what no declaration says.
        var function = Function(arguments: [Ret(Integer()), Arg("A", 1, @default: "1")], source: "BEGIN\n    RETURN A;\nEND", deterministic: true);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER DEFAULT 1)\nRETURNS INTEGER\nDETERMINISTIC\nAS\nBEGIN\n    RETURN A;\nEND", Phase.Routine)],
            Routines.Function(function, Context()));
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(Function(), Context()));
    }

    [Fact]
    public void A_default_that_carries_carriage_returns_is_written_with_line_feeds()
    {
        // Production keeps \r\n in RDB$DEFAULT_SOURCE when the declaration was written on Windows: the
        // clause is the catalog's stripped source, but its line breaks are made ours (Source.Verbatim) —
        // the script's bytes carry \n only, or a dump would never equal its re-dump.
        var function = Function(arguments: [Ret(Integer()), Arg("A", 1, @default: "CASE\r\nWHEN A > 0 THEN 1 ELSE 2 END")]);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER DEFAULT CASE\nWHEN A > 0 THEN 1 ELSE 2 END)\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void The_return_value_is_the_argument_the_return_argument_names_whatever_its_position()
    {
        // The record has no return type of its own: the returned value is an argument row, the one at
        // RDB$RETURN_ARGUMENT. Live, Firebird 5.0.3, that is position 0 — the seed's LC_FN_DOUBLE has
        // rows at 0 (unnamed, INTEGER) and 1 (A) — and the mapping tests build the row at −1; both are
        // the same function.
        const string expected = "CREATE OR ALTER FUNCTION F (A INTEGER)\nRETURNS INTEGER\nAS\nBEGIN END";
        Assert.Equal([Psql(FuncPath, expected, Phase.Routine)],
            Routines.Function(Function(arguments: [Ret(Integer(), position: 0), Arg("A", 1)], returnArgument: 0), Context()));
        Assert.Equal([Psql(FuncPath, expected, Phase.Routine)],
            Routines.Function(Function(arguments: [Arg("A", 1), Ret(Integer(), position: -1)], returnArgument: -1), Context()));
        // The row's order among the arguments is nothing; the parameters keep theirs.
        Assert.Equal([Psql(FuncPath, expected, Phase.Routine)],
            Routines.Function(Function(arguments: [Arg("A", 1), Ret(Integer(), position: 0)], returnArgument: 0), Context()));
    }

    [Fact]
    public void A_return_argument_that_is_null_reads_as_position_zero()
    {
        // As the legacy UDF's generator reads it: a value of the function's own.
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(Function(arguments: [Ret(Integer(), position: 0)], returnArgument: null), Context()));
    }

    [Fact]
    public void An_argument_declared_with_a_domain_is_written_by_that_domains_name()
    {
        // The seed's LC_FN_DOM, live: the domain is collated, and the argument — which declares no COLLATE
        // of its own, its RDB$COLLATION_ID NULL — is written by the domain's name alone.
        var function = Function(arguments: [Ret(Varchar(40)), Arg("A", 1, Varchar(40, collation: 4), domain: "LC_DOM_STR", domainUserDefined: true)]);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A LC_DOM_STR)\nRETURNS VARCHAR(40)\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void Not_null_is_written_on_an_argument_and_on_the_return_and_sql_security_follows()
    {
        // The seed's LC_FN_SQLSEC, live: `(A INTEGER NOT NULL, B TYPE OF LC_DOM_DEC NOT NULL) RETURNS
        // DECIMAL(12,2) NOT NULL SQL SECURITY INVOKER`. psql_function_clause: function_clause_start
        // sql_security_clause_opt AS, the start ending in RETURNS type collate_clause deterministic_opt.
        var function = Function(
            arguments:
            [
                Ret(Decimal(), notNull: true),
                Arg("A", 1, notNull: true),
                Arg("B", 2, Decimal(), domain: "LC_DOM_DEC", domainUserDefined: true, notNull: true, mechanism: 1),
            ],
            security: false);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER NOT NULL, B TYPE OF LC_DOM_DEC NOT NULL)\nRETURNS DECIMAL(12,2) NOT NULL\nSQL SECURITY INVOKER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void Deterministic_precedes_the_sql_security()
    {
        var function = Function(deterministic: true, security: true);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nDETERMINISTIC\nSQL SECURITY DEFINER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void A_collation_is_written_on_the_return_and_on_an_argument()
    {
        // collate_clause follows domain_or_non_array_type in input_proc_parameter and in the return type alike.
        var function = Function(arguments: [Ret(Varchar(40), collation: 4), Arg("A", 1, Varchar(40), collation: 4)]);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A VARCHAR(40) COLLATE UNICODE_CI_AI)\nRETURNS VARCHAR(40) COLLATE UNICODE_CI_AI\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void The_function_s_comment_and_its_described_arguments_come_after_the_body()
    {
        // The function's own comment first, then one per described argument, in order, as COMMENT ON
        // PARAMETER — the statement the engine takes for a function's argument as for a procedure's
        // parameter: CommentOnNode::checkPermission looks the function up in RDB$FUNCTION_ARGUMENTS
        // before the procedure (DdlNodes.epp, 5.0.3), and the text is stored in that row's description.
        // (The seed's "a function argument takes no COMMENT ON" note came from `COMMENT ON FUNCTION f
        // ARGUMENT a`, a form the grammar does not have.) The returned value is a row too, found by its
        // position whatever its row's name: it is no parameter to name in a comment — the engine would
        // refuse the name, or find an argument of that name — so a description on its row is not written.
        var function = Function(
            arguments:
            [
                Arg("RESULT", 0, Integer(), description: "the returned"),
                Arg("A", 1, description: "the factor"), Arg("B", 2), Arg("C", 3, description: "it's\noptional"),
            ],
            description: "twice its argument");
        Assert.Equal(
        [
            Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER, B INTEGER, C INTEGER)\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine),
            In(FuncPath, "COMMENT ON FUNCTION F IS 'twice its argument'", Phase.Comment),
            In(FuncPath, "COMMENT ON PARAMETER F.A IS 'the factor'", Phase.Comment),
            In(FuncPath, "COMMENT ON PARAMETER F.C IS 'it''s\noptional'", Phase.Comment),
        ], Routines.Function(function, Context()));
        // Nothing described: nothing to comment on.
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER)\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(Function(arguments: [Ret(Integer()), Arg("A", 1)]), Context()));
    }

    // ---- the external-engine function ----

    [Fact]
    public void An_external_engine_function_is_its_header_and_the_external_clause_and_no_body()
    {
        // The seed's LC_FN_UDR, live.
        var function = Function(arguments: [Ret(Type(27, 0, 8)), Arg("VAL", 1, Type(27, 0, 8))], source: null, engine: "UDR", entrypoint: "udf_compat!UC_frac");
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (VAL DOUBLE PRECISION)\nRETURNS DOUBLE PRECISION\nEXTERNAL NAME 'udf_compat!UC_frac'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void An_external_function_without_arguments_has_no_parentheses()
    {
        var function = Function(source: null, engine: "UDR", entrypoint: "m!e");
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void An_external_function_may_be_deterministic()
    {
        // function_clause_start ends in deterministic_opt for the external clause too.
        var function = Function(source: null, engine: "UDR", entrypoint: "m!e", deterministic: true);
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nDETERMINISTIC\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void An_external_function_is_never_stubbed_and_is_written_once()
    {
        var function = Function(source: null, engine: "UDR", entrypoint: "m!e");
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Function(function, Context(stubs: true)));
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub)],
            Routines.Function(function, Context(stubs: false)));
    }

    [Fact]
    public void The_body_string_of_an_external_function_follows_the_engine_as_a_literal()
    {
        var function = Function(source: "return 1;", engine: "JAVA", entrypoint: "m!e");
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nEXTERNAL NAME 'm!e'\nENGINE JAVA AS 'return 1;'", Phase.RoutineStub)],
            Routines.Function(function, Context()));
    }

    [Fact]
    public void An_external_function_s_comment_and_its_described_arguments_follow_its_create()
    {
        var function = Function(source: null, engine: "UDR", entrypoint: "m!e", description: "a fraction",
            arguments: [Ret(Integer()), Arg("VAL", 1, description: "the value")]);
        Assert.Equal(
        [
            Psql(FuncPath, "CREATE OR ALTER FUNCTION F (VAL INTEGER)\nRETURNS INTEGER\nEXTERNAL NAME 'm!e'\nENGINE UDR", Phase.RoutineStub),
            In(FuncPath, "COMMENT ON FUNCTION F IS 'a fraction'", Phase.Comment),
            In(FuncPath, "COMMENT ON PARAMETER F.VAL IS 'the value'", Phase.Comment),
        ], Routines.Function(function, Context()));
    }

    // ---- the function stubs ----

    [Fact]
    public void With_stubs_on_a_psql_function_gets_its_header_with_an_empty_body_before_its_body()
    {
        var function = Function(arguments: [Ret(Decimal(), notNull: true), Arg("A", 1, notNull: true)], deterministic: true, security: true,
            source: "BEGIN\n    RETURN A;\nEND");
        // The same routine, stubs off: the body alone.
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER NOT NULL)\nRETURNS DECIMAL(12,2) NOT NULL\nDETERMINISTIC\nSQL SECURITY DEFINER\nAS\nBEGIN\n    RETURN A;\nEND", Phase.Routine)],
            Routines.Function(function, Context(stubs: false)));
        Assert.Equal(
        [
            Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER NOT NULL)\nRETURNS DECIMAL(12,2) NOT NULL\nDETERMINISTIC\nSQL SECURITY DEFINER\nAS\nBEGIN END", Phase.RoutineStub),
            Psql(FuncPath, "CREATE OR ALTER FUNCTION F (A INTEGER NOT NULL)\nRETURNS DECIMAL(12,2) NOT NULL\nDETERMINISTIC\nSQL SECURITY DEFINER\nAS\nBEGIN\n    RETURN A;\nEND", Phase.Routine),
        ], Routines.Function(function, Context(stubs: true)));
    }

    [Fact]
    public void With_stubs_off_a_psql_function_is_written_once()
    {
        Assert.Equal([Psql(FuncPath, "CREATE OR ALTER FUNCTION F\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine)],
            Routines.Function(Function(), Context(stubs: false)));
    }

    // ---- the function names ----

    [Fact]
    public void A_keyword_function_or_argument_name_is_quoted_and_the_comments_with_it()
    {
        var function = Function(name: "SESSION", arguments: [Ret(Integer()), Arg("ORDER", 1, description: "the order")], description: "a keyword for both");
        Assert.Equal(
        [
            Psql(FuncPathOf("SESSION"), "CREATE OR ALTER FUNCTION \"SESSION\" (\"ORDER\" INTEGER)\nRETURNS INTEGER\nAS\nBEGIN END", Phase.Routine),
            In(FuncPathOf("SESSION"), "COMMENT ON FUNCTION \"SESSION\" IS 'a keyword for both'", Phase.Comment),
            In(FuncPathOf("SESSION"), "COMMENT ON PARAMETER \"SESSION\".\"ORDER\" IS 'the order'", Phase.Comment),
        ], Routines.Function(function, Context()));
    }

    // ---- the function failures ----

    [Fact]
    public void A_function_whose_return_the_catalog_does_not_have_fails_naming_it()
    {
        var missing = Function(arguments: [Arg("A", 1)]);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(missing, Context()));
        Assert.Equal("function F has no return argument at position 0 in the catalog", error.Message);

        // The row is where the catalog put it; the record asks for another position.
        var elsewhere = Function(arguments: [Ret(Integer(), position: 0)], returnArgument: -1);
        Assert.Equal("function F has no return argument at position -1 in the catalog",
            Assert.Throws<InvalidOperationException>(() => Routines.Function(elsewhere, Context())).Message);
    }

    [Fact]
    public void A_function_that_returns_a_parameter_fails_naming_it()
    {
        // RETURNS PARAMETER n is a legacy UDF's declaration, and a legacy UDF is no FunctionRecord.
        var function = Function(arguments: [Arg("A", 1)], returnArgument: 1);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(function, Context()));
        Assert.Equal("function F returns parameter 1, which only the declaration of a legacy UDF does", error.Message);
    }

    [Fact]
    public void An_argument_that_is_neither_a_parameter_nor_the_return_value_fails_naming_it()
    {
        // Nothing of a function's header it could be; written nowhere, it would be lost without a sound.
        var function = Function(arguments: [Ret(Integer(), position: -1), Arg("A", 1), Arg("X", 0)], returnArgument: -1);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(function, Context()));
        Assert.Equal("function F has an argument at position 0 that is neither its return value nor a parameter", error.Message);
    }

    [Fact]
    public void An_unnamed_argument_fails_naming_the_function_and_the_position()
    {
        // A PSQL function's arguments are named; an unnamed row is a legacy UDF's, and written as it is
        // it would be an empty identifier the engine refuses.
        var function = Function(arguments: [Ret(Integer()), Arg(null, 1)]);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(function, Context()));
        Assert.Equal("function F has an unnamed argument at position 1, which no declaration of it makes", error.Message);
    }

    [Fact]
    public void A_psql_function_without_a_source_fails_naming_it()
    {
        Assert.Equal("function F has no source in the catalog",
            Assert.Throws<InvalidOperationException>(() => Routines.Function(Function(source: null), Context())).Message);
        Assert.Equal("function F has no source in the catalog",
            Assert.Throws<InvalidOperationException>(() => Routines.Function(Function(source: "as"), Context())).Message);
    }

    [Fact]
    public void An_external_function_with_a_sql_security_choice_fails_naming_it()
    {
        var function = Function(source: null, engine: "UDR", entrypoint: "m!e", security: false);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(function, Context()));
        Assert.Equal("function F is an external routine with a SQL SECURITY choice, which no declaration makes", error.Message);
    }

    [Fact]
    public void A_return_value_with_a_default_fails_naming_the_function()
    {
        var function = Function(arguments: [Ret(Integer(), @default: "1")]);
        var error = Assert.Throws<InvalidOperationException>(() => Routines.Function(function, Context()));
        Assert.Equal("the return value of function F has a default, which no declaration makes", error.Message);
    }

    [Fact]
    public void An_argument_whose_declaration_cannot_be_read_fails_naming_the_function_and_the_argument()
    {
        static string Failure(FunctionArgumentRecord argument) =>
            Assert.Throws<InvalidOperationException>(() => Routines.Function(Function(arguments: [Ret(Integer()), argument]), Context())).Message;

        Assert.Equal("function F parameter A has mechanism 2, which no declaration spells", Failure(Arg("A", 1, mechanism: 2)));
        Assert.Equal("function F parameter A is TYPE OF neither a domain nor a column", Failure(Arg("A", 1, domain: null, mechanism: 1)));
        Assert.Equal("function F parameter A is TYPE OF COLUMN without a column", Failure(Arg("A", 1, mechanism: 1, typeOfRelation: "T")));
        Assert.Equal("function F parameter A was declared with a domain the catalog does not name",
            Failure(Arg("A", 1, domain: null, domainUserDefined: true)));
        Assert.Equal("function F parameter A has field type 45, which no declaration spells", Failure(Arg("A", 1, Type(45, length: 8))));
        Assert.Equal("the return value of function F has field type 45, which no declaration spells",
            Assert.Throws<InvalidOperationException>(() => Routines.Function(Function(arguments: [Ret(Type(45, length: 8))]), Context())).Message);
    }

    // ---- what the function promises ----

    [Fact]
    public void Every_function_artifact_is_unterminated_in_the_functions_file_and_the_creates_are_psql()
    {
        var function = Function(arguments: [Ret(Integer()), Arg("A", 1)], source: "BEGIN END", description: "f");
        var artifacts = Routines.Function(function, Context(stubs: true)).ToList();
        Assert.Equal([Phase.RoutineStub, Phase.Routine, Phase.Comment], artifacts.Select(a => a.Phase));
        Assert.Equal([true, true, false], artifacts.Select(a => a.Psql));
        Assert.All(artifacts, a =>
        {
            Assert.StartsWith("09_FUNCTIONS/", a.Path);
            Assert.Equal(a.Sql.Trim(), a.Sql);
            Assert.DoesNotContain("\r", a.Sql);
        });
        Assert.All(artifacts.Where(a => a.Psql), a => Assert.False(a.Sql.EndsWith(";") || a.Sql.EndsWith("^")));
    }
}
