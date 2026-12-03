namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Procedures with their parameters, functions and legacy UDFs with their arguments, packages and
/// triggers: the rows of their queries into <see cref="CatalogMapping"/>, composed. What is pinned: a
/// packaged routine is no routine of the dump; a legacy UDF is told from a PSQL or external-engine
/// function by its module name; a default loses its keyword; a trigger's type is decoded and kept raw;
/// and on a Firebird 3 server nothing reads an <c>RDB$SQL_SECURITY</c>.
/// </summary>
public class RoutineMappingTests
{
    static string Pad(string text) => CatalogRows.Char(text);

    // -- procedures --

    [Fact]
    public void Procedures_come_with_their_input_and_output_parameters_and_without_the_packaged_and_the_engine_s()
    {
        var procedures = CatalogMapping.Procedures(
        [
            Procedure("P1", source: "BEGIN END", security: true, type: 1, owner: "OPS", description: "does it"),
            Procedure("PKG.P2", package: "PKG"),
            Procedure("RDB$SYSTEM_PROC", flag: 1),
            Procedure("UDR_P", engine: "UDR", entrypoint: "e!p", source: null),
        ],
        [
            Parameter("P1", "B", 1, type: 0, mechanism: 1, domain: "USER_DOM", domainFlag: 0),
            Parameter("P1", "R", 0, type: 1, notNull: 1),
            Parameter("P1", "A", 0, type: 0, defaultSource: "= 5", description: "the count"),
            Parameter("PKG.P2", "X", 0, type: 0),
        ]);
        Assert.Equal(["P1", "UDR_P"], procedures.Select(procedure => procedure.Name));
        var p1 = procedures[0];
        Assert.Equal<(string?, string?, string?, bool?, int?)>(("OPS", "does it", "BEGIN END", true, 1), (p1.OwnerName, p1.Description, p1.Source, p1.SqlSecurity, p1.ProcedureType));
        Assert.False(p1.IsExternal);

        Assert.Equal(["A", "B"], p1.InputParameters.Select(parameter => parameter.Name));
        var a = p1.InputParameters[0];
        Assert.Equal<(int, string?, string?)>((0, "5", "the count"), (a.Position, a.DefaultSource, a.Description));
        Assert.False(a.NotNull);
        var b = p1.InputParameters[1];
        Assert.Equal<(int, bool, int?)>((1, true, 1), (b.Position, b.IsDomainUserDefined, b.Mechanism));
        Assert.Equal("USER_DOM", b.DomainName);
        Assert.Equal(["R"], p1.OutputParameters.Select(parameter => parameter.Name));
        Assert.True(p1.OutputParameters[0].NotNull);

        var udr = procedures[1];
        Assert.True(udr.IsExternal);
        Assert.Equal(("UDR", "e!p"), (udr.EngineName, udr.Entrypoint));
        Assert.Empty(udr.InputParameters);
        Assert.Empty(udr.OutputParameters);
    }

    [Fact]
    public void A_parameter_declared_as_type_of_a_column_names_it()
    {
        var parameter = Assert.Single(CatalogMapping.Procedures([Procedure("P")],
            [Parameter("P", "X", 0, type: 0, mechanism: 1, typeOfRelation: "T", typeOfColumn: "C")])[0].InputParameters);
        Assert.Equal<(int?, string?, string?)>((1, "T", "C"), (parameter.Mechanism, parameter.TypeOfRelationName, parameter.TypeOfColumnName));
        Assert.False(parameter.IsDomainUserDefined);
    }

    [Fact]
    public void On_a_firebird_3_server_a_procedure_s_sql_security_reads_as_not_declared()
    {
        var procedure = Assert.Single(CatalogMapping.Procedures([Procedure("P", firebird3: true)], []));
        Assert.Null(procedure.SqlSecurity);
    }

    // -- functions and legacy UDFs --

    [Fact]
    public void A_legacy_udf_is_told_from_a_psql_or_external_engine_function_by_its_module_name()
    {
        var (external, functions) = CatalogMapping.Functions(
        [
            Function("F1", source: "BEGIN RETURN 1; END", deterministic: 1, security: false, returnArgument: -1),
            Function("UDR_F", engine: "UDR", entrypoint: "ns!Calc", returnArgument: -1),
            Function("LUMATCH", module: "fbudf", entrypoint: "lumatch", returnArgument: 0, security: true),
            Function("PKG.F", package: "PKG"),
            Function("RDB$SYSTEM_FUNC", flag: 1),
        ],
        [
            Argument("F1", 1, name: "B"),
            Argument("F1", -1, length: 4),
            Argument("F1", 0, name: "A", notNull: 1, defaultSource: "DEFAULT 'x'"),
            Argument("LUMATCH", 1, mechanism: 1, domain: null),
            Argument("LUMATCH", 0, mechanism: -3, domain: null, type: 37, length: 100, charLength: 100),
            Argument("PKG.F", 0, name: "X"),
        ]);
        var udf = Assert.Single(external);
        Assert.Equal<(string?, string, string, int?)>(("LUMATCH", "fbudf", "lumatch", 0), (udf.Name, udf.ModuleName, udf.Entrypoint, udf.ReturnArgument));
        Assert.Equal([0, 1], udf.Arguments.Select(argument => argument.Position));
        Assert.Equal<(int?, int, int?)>((-3, 37, 100), (udf.Arguments[0].Mechanism, udf.Arguments[0].Type.FieldType, udf.Arguments[0].Type.CharacterLength));
        Assert.Null(udf.Arguments[0].Name);
        Assert.Equal(1, udf.Arguments[1].Mechanism);

        Assert.Equal(["F1", "UDR_F"], functions.Select(function => function.Name));
        var f1 = functions[0];
        Assert.Equal<(string?, bool, bool?, int?)>(("BEGIN RETURN 1; END", true, false, -1), (f1.Source, f1.Deterministic, f1.SqlSecurity, f1.ReturnArgument));
        Assert.False(f1.IsExternal);
        Assert.Equal([-1, 0, 1], f1.Arguments.Select(argument => argument.Position));
        Assert.Equal([null, "A", "B"], f1.Arguments.Select(argument => argument.Name));
        Assert.Equal<(string?, bool)>(("'x'", true), (f1.Arguments[1].DefaultSource, f1.Arguments[1].NotNull));

        var udr = functions[1];
        Assert.True(udr.IsExternal);
        Assert.Equal<(string?, string?)>(("UDR", "ns!Calc"), (udr.EngineName, udr.Entrypoint));
        Assert.False(udr.Deterministic);
        Assert.Empty(udr.Arguments);
    }

    [Fact]
    public void A_legacy_udf_s_argument_has_no_domain_and_is_typed_by_its_own_columns()
    {
        // Live, Firebird 5.0.3: the RDB$FUNCTION_ARGUMENTS rows of a DECLARE EXTERNAL FUNCTION have no
        // RDB$FIELD_SOURCE and no RDB$ARGUMENT_NAME; the type is in the row's own type columns — INTEGER
        // is 8/0/4 with precision 0, CSTRING(255) in UTF8 is type 40, 1020 bytes, 255 characters — and a
        // CSTRING's collation id is 0, its character set's default. The PSQL function's argument, which
        // has a domain, has nothing in its own columns.
        var (external, functions) = CatalogMapping.Functions(
        [
            Function("LC_UDF_LOWER", module: "ib_udf", entrypoint: "ib_udf_lower", returnArgument: 0),
            Function("LC_FN_DOUBLE", source: "BEGIN RETURN 1; END", returnArgument: -1),
        ],
        [
            Argument("LC_UDF_LOWER", 0, mechanism: -1, domain: null, type: 40, length: 1020, charLength: 255, characterSetId: 4, collationId: 0),
            Argument("LC_UDF_LOWER", 1, mechanism: 1, domain: null, type: 40, length: 1020, charLength: 255, characterSetId: 4, collationId: 0),
            Argument("LC_FN_DOUBLE", -1, name: null, domain: "RDB$43", type: 8, length: 4),
        ]);
        var arguments = Assert.Single(external).Arguments;
        Assert.Equal([-1, 1], arguments.Select(argument => argument.Mechanism));
        Assert.All(arguments, argument =>
        {
            Assert.Null(argument.DomainName);
            Assert.False(argument.IsDomainUserDefined);
            Assert.Null(argument.Name);
            Assert.Null(argument.ArgumentMechanism);
        });
        Assert.Equal(new DataTypeInfo(40, 0, 1020, 0, null, 255, 4, null, null, null, null), arguments[0].Type);
        Assert.Equal(0, arguments[0].CollationId);
        Assert.Equal("RDB$43", Assert.Single(Assert.Single(functions).Arguments).DomainName);
    }

    [Fact]
    public void On_a_firebird_3_server_a_function_s_sql_security_reads_as_not_declared()
    {
        var (_, functions) = CatalogMapping.Functions([Function("F", firebird3: true)], []);
        Assert.Null(Assert.Single(functions).SqlSecurity);
    }

    // -- packages --

    [Fact]
    public void A_package_carries_its_header_and_body_and_the_engine_s_are_left_out()
    {
        var packages = CatalogMapping.Packages(
        [
            Package("RDB$SYSTEM_PKG", flag: 1),
            Package("APP_PKG", header: "CREATE PACKAGE APP_PKG AS\nEND", body: "CREATE PACKAGE BODY APP_PKG AS\nEND", valid: 1, owner: "OPS"),
        ]);
        var pkg = Assert.Single(packages);
        Assert.Equal<(string?, string?, bool?)>(("APP_PKG", "OPS", true), (pkg.Name, pkg.OwnerName, pkg.HasValidBody));
        Assert.Equal("CREATE PACKAGE APP_PKG AS\nEND", pkg.HeaderSource);
        Assert.Equal("CREATE PACKAGE BODY APP_PKG AS\nEND", pkg.BodySource);
    }

    [Fact]
    public void A_package_s_sql_security_is_carried_definer_or_invoker_and_nothing_on_a_firebird_3_server()
    {
        // Live, Firebird 5.0.3: the header takes the clause (CREATE PACKAGE name SQL SECURITY DEFINER AS …),
        // the body does not, and RDB$PACKAGES.RDB$SQL_SECURITY is TRUE, FALSE, or NULL when none was
        // declared. A Firebird 3 server has no such column, and its query selects none.
        var packages = CatalogMapping.Packages(
        [
            Package("LC_PKG_DEF", security: true),
            Package("LC_PKG_INV", security: false),
            Package("LC_PKG", security: null),
            Package("LC_PKG_3", firebird3: true),
        ]);
        Assert.Equal(["LC_PKG", "LC_PKG_3", "LC_PKG_DEF", "LC_PKG_INV"], packages.Select(package => package.Name));
        Assert.Equal([null, null, true, false], packages.Select(package => package.SqlSecurity));
    }

    // -- triggers --

    [Fact]
    public void Triggers_come_sorted_with_their_type_decoded_and_the_raw_value_kept()
    {
        var triggers = CatalogMapping.Triggers(
        [
            Trigger("TR_DML", relation: "T", type: 17, source: "BEGIN END", security: true),
            Trigger("TR_DDL", type: 16384 | 1 | (1 << 3), sequence: 1),
            Trigger("TR_DB", type: 8192),
            Trigger("TR_OFF", relation: "T", type: 1, inactive: 1),
            Trigger("RDB$SYSTEM_TRIGGER", flag: 1),
            Trigger("TR_UDR", relation: "T", type: 2, engine: "UDR", entrypoint: "it's"),
        ]);
        Assert.Equal(["TR_DB", "TR_DDL", "TR_DML", "TR_OFF", "TR_UDR"], triggers.Select(trigger => trigger.Name));
        var dml = triggers[2];
        Assert.Equal<(string?, string?, bool, bool?)>(("T", "BEGIN END", true, true), (dml.RelationName, dml.Source, dml.Active, dml.SqlSecurity));
        Assert.Equal(17, dml.TriggerType);
        Assert.Equal(TriggerKind.Dml, dml.Events.Kind);
        Assert.Equal((false, DmlEvents.Insert | DmlEvents.Update), (dml.Events.After, dml.Events.Dml));
        Assert.Equal("BEFORE INSERT OR UPDATE", dml.Events.Text);
        Assert.False(dml.IsDdlOrDatabase);
        Assert.False(dml.IsExternal);

        Assert.Equal("AFTER DROP TABLE", triggers[1].Events.Text);
        Assert.Equal(1, triggers[1].Sequence);
        Assert.True(triggers[1].IsDdlOrDatabase);
        Assert.Equal(DatabaseTriggerEvent.Connect, triggers[0].Events.Database);
        Assert.True(triggers[0].IsDdlOrDatabase);
        Assert.False(triggers[3].Active);
        var udr = triggers[4];
        Assert.Equal<(bool, string?, string?)>((true, "UDR", "it's"), (udr.IsExternal, udr.EngineName, udr.Entrypoint));
        Assert.Null(udr.Source);
    }

    [Fact]
    public void A_trigger_type_the_engine_could_not_have_stored_fails_the_collection()
    {
        // Better a collection that will not read than a trigger header that will not apply.
        Assert.Throws<InvalidOperationException>(() => CatalogMapping.Triggers([Trigger("TR_BAD", type: 3 << 13)]));
    }

    [Fact]
    public void On_a_firebird_3_server_a_trigger_s_sql_security_reads_as_not_declared()
    {
        var trigger = Assert.Single(CatalogMapping.Triggers([Trigger("TR", type: 1, firebird3: true)]));
        Assert.Null(trigger.SqlSecurity);
    }

    [Fact]
    public void A_null_or_zero_system_flag_is_a_user_s_and_a_set_one_the_engine_s()
    {
        // coalesce(rdb$system_flag, 0) = 0 is the queries' rule and the mappers', for every kind of routine.
        Assert.Equal(["P_NULL", "P_ZERO"], CatalogMapping.Procedures(
            [Procedure("P_ONE", flag: 1), Procedure("P_ZERO", flag: 0), Procedure("P_NULL", flag: null)], []).Select(procedure => procedure.Name));
        var (external, functions) = CatalogMapping.Functions(
        [
            Function("F_ONE", flag: 1), Function("F_ZERO", flag: 0), Function("F_NULL", flag: null),
            Function("U_ONE", module: "m", entrypoint: "e", flag: 1), Function("U_ZERO", module: "m", entrypoint: "e", flag: 0),
            Function("U_NULL", module: "m", entrypoint: "e", flag: null),
        ], []);
        Assert.Equal(["F_NULL", "F_ZERO"], functions.Select(function => function.Name));
        Assert.Equal(["U_NULL", "U_ZERO"], external.Select(function => function.Name));
        Assert.Equal(["K_NULL", "K_ZERO"], CatalogMapping.Packages(
            [Package("K_ONE", flag: 1), Package("K_ZERO", flag: 0), Package("K_NULL", flag: null)]).Select(package => package.Name));
        Assert.Equal(["R_NULL", "R_ZERO"], CatalogMapping.Triggers(
            [Trigger("R_ONE", type: 1, flag: 1), Trigger("R_ZERO", type: 1, flag: 0), Trigger("R_NULL", type: 1, flag: null)]).Select(trigger => trigger.Name));
    }

    // -- the rows, under the names their queries select --

    static CatalogRow Procedure(string name, string? source = null, bool? security = null, int? type = 0, string? package = null, string? engine = null,
        string? entrypoint = null, string? owner = null, string? description = null, short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)> { ("RDB$PROCEDURE_NAME", Pad(name)), ("RDB$PACKAGE_NAME", package is null ? null : Pad(package)), ("RDB$PROCEDURE_TYPE", type is null ? null : (short)type) };
        cells.Add(("RDB$PROCEDURE_SOURCE", source is null ? null : CatalogRows.Blob(source)));
        cells.Add(("RDB$ENGINE_NAME", engine is null ? null : Pad(engine)));
        cells.Add(("RDB$ENTRYPOINT", entrypoint is null ? null : entrypoint.PadRight(255)));
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$OWNER_NAME", owner is null ? null : Pad(owner)), ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }

    static CatalogRow Parameter(string procedure, string name, int position, int type = 0, int? mechanism = null, string domain = "RDB$1", short? domainFlag = null,
        string? typeOfRelation = null, string? typeOfColumn = null, string? defaultSource = null, short? notNull = null, string? description = null) =>
        CatalogRows.Row(
            ("RDB$PROCEDURE_NAME", Pad(procedure)), ("RDB$PARAMETER_NAME", Pad(name)), ("RDB$PARAMETER_NUMBER", (short)position), ("RDB$PARAMETER_TYPE", (short)type),
            ("RDB$PARAMETER_MECHANISM", mechanism is null ? null : (short)mechanism), ("RDB$FIELD_SOURCE", Pad(domain)),
            ("TYPE_OF_COLUMN", typeOfColumn is null ? null : Pad(typeOfColumn)), ("TYPE_OF_RELATION", typeOfRelation is null ? null : Pad(typeOfRelation)),
            ("RDB$DEFAULT_SOURCE", defaultSource is null ? null : CatalogRows.Blob(defaultSource)), ("RDB$NULL_FLAG", notNull), ("RDB$COLLATION_ID", null),
            ("RDB$DESCRIPTION", description is null ? null : CatalogRows.Blob(description)),
            ("RDB$FIELD_TYPE", (short)7), ("RDB$FIELD_SUB_TYPE", (short)0), ("RDB$FIELD_LENGTH", (short)2), ("RDB$FIELD_SCALE", (short)0), ("RDB$FIELD_PRECISION", null),
            ("RDB$CHARACTER_LENGTH", null), ("RDB$CHARACTER_SET_ID", null), ("DOMAIN_COLLATION_ID", null), ("RDB$SEGMENT_LENGTH", null), ("RDB$DIMENSIONS", (short)0),
            ("DOMAIN_SYSTEM_FLAG", domainFlag));

    static CatalogRow Function(string name, string? source = null, string? module = null, string? entrypoint = null, int? returnArgument = null, string? engine = null,
        string? package = null, int deterministic = 0, bool? security = null, short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)>
        {
            ("RDB$FUNCTION_NAME", Pad(name)), ("RDB$PACKAGE_NAME", package is null ? null : Pad(package)), ("RDB$MODULE_NAME", module), ("RDB$ENTRYPOINT", entrypoint is null ? null : entrypoint.PadRight(255)),
            ("RDB$RETURN_ARGUMENT", returnArgument is null ? null : (short)returnArgument), ("RDB$ENGINE_NAME", engine is null ? null : Pad(engine)),
            ("RDB$FUNCTION_SOURCE", source is null ? null : CatalogRows.Blob(source)), ("RDB$DETERMINISTIC_FLAG", (short)deterministic),
        };
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$OWNER_NAME", Pad("OPS$MAKER")), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }

    // The row of a function argument as Firebird 5 stores it: an argument with a domain carries its
    // type in the domain's columns and nothing in its own; a legacy UDF's, which has no domain
    // (RDB$FIELD_SOURCE NULL), the other way round. The own type columns are what the query selects
    // under the argument_* names; the domain's under the catalog names.
    static CatalogRow Argument(string function, int position, string? name = null, int? mechanism = null, string? domain = "RDB$1", short? domainFlag = null,
        string? defaultSource = null, short? notNull = null, int type = 7, int subType = 0, int length = 2, int scale = 0, int? precision = null, int? charLength = null,
        int? characterSetId = null, int? collationId = null)
    {
        var legacy = domain is null;
        return CatalogRows.Row(
            ("RDB$FUNCTION_NAME", Pad(function)), ("RDB$ARGUMENT_POSITION", (short)position), ("RDB$ARGUMENT_NAME", name is null ? null : Pad(name)),
            ("RDB$MECHANISM", mechanism is null ? null : (short)mechanism), ("RDB$ARGUMENT_MECHANISM", null), ("RDB$FIELD_SOURCE", domain is null ? null : Pad(domain)),
            ("TYPE_OF_COLUMN", null), ("TYPE_OF_RELATION", null),
            ("RDB$DEFAULT_SOURCE", defaultSource is null ? null : CatalogRows.Blob(defaultSource)), ("RDB$NULL_FLAG", notNull), ("RDB$COLLATION_ID", collationId), ("RDB$DESCRIPTION", null),
            ("RDB$FIELD_TYPE", legacy ? null : (short)type), ("RDB$FIELD_SUB_TYPE", legacy ? null : (short)subType), ("RDB$FIELD_LENGTH", legacy ? null : (short)length),
            ("RDB$FIELD_SCALE", legacy ? null : (short)scale), ("RDB$FIELD_PRECISION", legacy ? null : precision), ("RDB$CHARACTER_LENGTH", legacy ? null : charLength),
            ("RDB$CHARACTER_SET_ID", legacy ? null : characterSetId), ("DOMAIN_COLLATION_ID", null), ("RDB$SEGMENT_LENGTH", null), ("RDB$DIMENSIONS", legacy ? null : (short)0),
            ("DOMAIN_SYSTEM_FLAG", domainFlag),
            ("ARGUMENT_FIELD_TYPE", legacy ? (short)type : null), ("ARGUMENT_FIELD_SUB_TYPE", legacy ? (short)subType : null), ("ARGUMENT_FIELD_LENGTH", legacy ? (short)length : null),
            ("ARGUMENT_FIELD_SCALE", legacy ? (short)scale : null), ("ARGUMENT_FIELD_PRECISION", legacy ? precision : null), ("ARGUMENT_CHARACTER_LENGTH", legacy ? charLength : null),
            ("ARGUMENT_CHARACTER_SET_ID", legacy ? characterSetId : null));
    }

    static CatalogRow Package(string name, string? header = null, string? body = null, bool? security = null, short? valid = null, string? owner = null,
        short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)>
        {
            ("RDB$PACKAGE_NAME", Pad(name)), ("RDB$PACKAGE_HEADER_SOURCE", header is null ? null : CatalogRows.Blob(header)),
            ("RDB$PACKAGE_BODY_SOURCE", body is null ? null : CatalogRows.Blob(body)),
        };
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$VALID_BODY_FLAG", valid), ("RDB$OWNER_NAME", owner is null ? null : Pad(owner)), ("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }

    static CatalogRow Trigger(string name, string? relation = null, long type = 1, int sequence = 0, int inactive = 0, string? source = null, string? engine = null,
        string? entrypoint = null, bool? security = null, short? flag = 0, bool firebird3 = false)
    {
        var cells = new List<(string, object?)>
        {
            ("RDB$TRIGGER_NAME", Pad(name)), ("RDB$RELATION_NAME", relation is null ? null : Pad(relation)), ("RDB$TRIGGER_TYPE", type),
            ("RDB$TRIGGER_SEQUENCE", (short)sequence), ("RDB$TRIGGER_INACTIVE", (short)inactive), ("RDB$TRIGGER_SOURCE", source is null ? null : CatalogRows.Blob(source)),
            ("RDB$ENGINE_NAME", engine is null ? null : Pad(engine)), ("RDB$ENTRYPOINT", entrypoint is null ? null : entrypoint.PadRight(255)),
        };
        if (!firebird3)
        {
            cells.Add(("RDB$SQL_SECURITY", security));
        }
        cells.AddRange([("RDB$DESCRIPTION", null), ("RDB$SYSTEM_FLAG", flag)]);
        return CatalogRows.Row(cells.ToArray());
    }
}
