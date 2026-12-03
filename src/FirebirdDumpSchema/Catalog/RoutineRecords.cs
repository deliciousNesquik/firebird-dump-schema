namespace FirebirdDumpSchema;

/// <summary>A parameter of a procedure: its type is the domain's row its <c>RDB$FIELD_SOURCE</c> names, the way a column's is.</summary>
/// <param name="ProcedureName"><c>RDB$PROCEDURE_NAME</c>.</param>
/// <param name="Name"><c>RDB$PARAMETER_NAME</c>.</param>
/// <param name="Position"><c>RDB$PARAMETER_NUMBER</c>: zero-based, within the parameter's kind — input or output.</param>
/// <param name="Type">The type, from the domain's row in <c>RDB$FIELDS</c>.</param>
/// <param name="DomainName"><c>RDB$FIELD_SOURCE</c>: the domain the parameter was declared with.</param>
/// <param name="IsDomainUserDefined">Whether the parameter was declared with a domain of its own, and not with a direct type.</param>
/// <param name="Mechanism"><c>RDB$PARAMETER_MECHANISM</c>: null or 0 a direct type or a domain; 1 <c>TYPE OF DOMAIN</c> or <c>TYPE OF COLUMN</c>.</param>
/// <param name="TypeOfRelationName"><c>RDB$RELATION_NAME</c> of a <c>TYPE OF COLUMN</c> parameter: the column's table.</param>
/// <param name="TypeOfColumnName"><c>RDB$FIELD_NAME</c> of a <c>TYPE OF COLUMN</c> parameter: the column.</param>
/// <param name="DefaultSource"><c>RDB$DEFAULT_SOURCE</c> without its leading <c>=</c> or <c>DEFAULT</c>; null for none. In the header an input parameter's follows one <c>DEFAULT</c> keyword, whatever the declaration wrote (<see cref="Routines"/>).</param>
/// <param name="NotNull">Whether <c>RDB$NULL_FLAG</c> is set.</param>
/// <param name="CollationId"><c>RDB$COLLATION_ID</c> of the parameter, when it names a collation other than its character set's default.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
public sealed record ProcedureParameterRecord(string ProcedureName, string Name, int Position, DataTypeInfo Type, string DomainName,
    bool IsDomainUserDefined, int? Mechanism, string? TypeOfRelationName, string? TypeOfColumnName, string? DefaultSource, bool NotNull,
    int? CollationId, string? Description);

/// <summary>A top-level procedure (<c>RDB$PROCEDURES</c> without an <c>RDB$PACKAGE_NAME</c>), its parameters with it.</summary>
/// <param name="Name"><c>RDB$PROCEDURE_NAME</c>.</param>
/// <param name="Source"><c>RDB$PROCEDURE_SOURCE</c>: the PSQL body, as stored.</param>
/// <param name="SqlSecurity"><c>RDB$SQL_SECURITY</c> (Firebird 4 and later): true <c>DEFINER</c>, false <c>INVOKER</c>; null when not declared, or on Firebird 3.</param>
/// <param name="EngineName"><c>RDB$ENGINE_NAME</c> of an external-engine (UDR) procedure; null for PSQL.</param>
/// <param name="Entrypoint"><c>RDB$ENTRYPOINT</c> of an external-engine procedure.</param>
/// <param name="ProcedureType"><c>RDB$PROCEDURE_TYPE</c>: 0 legacy, 1 selectable, 2 executable.</param>
/// <param name="InputParameters">The input parameters, in order.</param>
/// <param name="OutputParameters">The output parameters — the <c>RETURNS</c> list — in order.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record ProcedureRecord(string Name, string? Source, bool? SqlSecurity, string? EngineName, string? Entrypoint, int? ProcedureType,
    IReadOnlyList<ProcedureParameterRecord> InputParameters, IReadOnlyList<ProcedureParameterRecord> OutputParameters, string? OwnerName,
    string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the procedure.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);

    /// <summary>Whether an external engine runs the procedure: it has a header then, and no body of its own.</summary>
    public bool IsExternal => !string.IsNullOrEmpty(EngineName);
}

/// <summary>An argument of a function — a legacy UDF's or a PSQL one's; the returned value is the argument at the function's <c>RDB$RETURN_ARGUMENT</c> position.</summary>
/// <param name="FunctionName"><c>RDB$FUNCTION_NAME</c>.</param>
/// <param name="Position"><c>RDB$ARGUMENT_POSITION</c>: 0 the returned value — a legacy UDF's, and a PSQL function's: live on Firebird 5.0.3 an unnamed row at 0, the position <see cref="FunctionRecord.ReturnArgument"/> names — and 1 to n the parameters.</param>
/// <param name="Name"><c>RDB$ARGUMENT_NAME</c>; null for a legacy UDF's, which are not named.</param>
/// <param name="Mechanism"><c>RDB$MECHANISM</c> of a legacy UDF's argument: 0 by value, 1 by reference, 2 by VMS descriptor, 3 by ISC descriptor, 4 by scalar array descriptor, 5 by reference with null; negative when the engine frees the returned value (<c>FREE_IT</c>).</param>
/// <param name="Type">The type, from the domain's row in <c>RDB$FIELDS</c>; for a legacy UDF's argument, which has no domain, from the argument's own type columns — a <c>CSTRING</c> is type 40 there.</param>
/// <param name="DomainName"><c>RDB$FIELD_SOURCE</c>; null for a legacy UDF's argument, which is typed directly and based on no domain.</param>
/// <param name="IsDomainUserDefined">Whether the argument was declared with a domain of its own, and not with a direct type.</param>
/// <param name="ArgumentMechanism"><c>RDB$ARGUMENT_MECHANISM</c> of a PSQL function's argument: null or 0 a direct type or a domain; 1 <c>TYPE OF DOMAIN</c> or <c>TYPE OF COLUMN</c>.</param>
/// <param name="TypeOfRelationName"><c>RDB$RELATION_NAME</c> of a <c>TYPE OF COLUMN</c> argument: the column's table.</param>
/// <param name="TypeOfColumnName"><c>RDB$FIELD_NAME</c> of a <c>TYPE OF COLUMN</c> argument: the column.</param>
/// <param name="DefaultSource"><c>RDB$DEFAULT_SOURCE</c> without its leading <c>=</c> or <c>DEFAULT</c>; null for none.</param>
/// <param name="NotNull">Whether <c>RDB$NULL_FLAG</c> is set.</param>
/// <param name="CollationId"><c>RDB$COLLATION_ID</c> of the argument: its own number, set by a <c>COLLATE</c> of its own and by nothing else — live, an argument declared on a collated domain carries none, though the domain's row, which is the argument's <see cref="Type"/>, carries the domain's. 0 is the character set's default, what a legacy UDF's <c>CSTRING</c> argument carries; null where no <c>COLLATE</c> was declared on the argument.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
public sealed record FunctionArgumentRecord(string FunctionName, int Position, string? Name, int? Mechanism, DataTypeInfo Type, string? DomainName,
    bool IsDomainUserDefined, int? ArgumentMechanism, string? TypeOfRelationName, string? TypeOfColumnName, string? DefaultSource, bool NotNull,
    int? CollationId, string? Description);

/// <summary>A top-level PSQL or external-engine (UDR) function (<c>RDB$FUNCTIONS</c> without a module name and without an <c>RDB$PACKAGE_NAME</c>), its arguments with it.</summary>
/// <param name="Name"><c>RDB$FUNCTION_NAME</c>.</param>
/// <param name="Source"><c>RDB$FUNCTION_SOURCE</c>: the PSQL body, as stored; null for an external-engine function, which has none.</param>
/// <param name="EngineName"><c>RDB$ENGINE_NAME</c> of an external-engine function; null for PSQL.</param>
/// <param name="Entrypoint"><c>RDB$ENTRYPOINT</c> of an external-engine function.</param>
/// <param name="Deterministic">Whether <c>RDB$DETERMINISTIC_FLAG</c> is 1.</param>
/// <param name="SqlSecurity"><c>RDB$SQL_SECURITY</c> (Firebird 4 and later): true <c>DEFINER</c>, false <c>INVOKER</c>; null when not declared, or on Firebird 3.</param>
/// <param name="ReturnArgument"><c>RDB$RETURN_ARGUMENT</c>: the position of the returned value among the arguments.</param>
/// <param name="Arguments">Every argument, by position — the returned value's included.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record FunctionRecord(string Name, string? Source, string? EngineName, string? Entrypoint, bool Deterministic, bool? SqlSecurity,
    int? ReturnArgument, IReadOnlyList<FunctionArgumentRecord> Arguments, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the function.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);

    /// <summary>Whether an external engine runs the function: it is written as its header and an <c>EXTERNAL NAME</c> clause then.</summary>
    public bool IsExternal => !string.IsNullOrEmpty(EngineName);
}

/// <summary>A legacy UDF — a function declared with <c>DECLARE EXTERNAL FUNCTION</c>, known by its module name — its arguments with it.</summary>
/// <param name="Name"><c>RDB$FUNCTION_NAME</c>.</param>
/// <param name="ModuleName"><c>RDB$MODULE_NAME</c>: the library the function lives in, verbatim.</param>
/// <param name="Entrypoint"><c>RDB$ENTRYPOINT</c>: the exported name.</param>
/// <param name="ReturnArgument"><c>RDB$RETURN_ARGUMENT</c>: the position of the returned value; 0 for a value of its own, the position of a parameter for <c>RETURNS PARAMETER</c>.</param>
/// <param name="Arguments">Every argument, by position — the returned value's included.</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record ExternalFunctionRecord(string Name, string ModuleName, string Entrypoint, int? ReturnArgument,
    IReadOnlyList<FunctionArgumentRecord> Arguments, string? OwnerName, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the function.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>A user-defined row of <c>RDB$PACKAGES</c>: the header and the body as the engine stored them. The procedures and functions inside are not read as routines of their own.</summary>
/// <param name="Name"><c>RDB$PACKAGE_NAME</c>.</param>
/// <param name="HeaderSource"><c>RDB$PACKAGE_HEADER_SOURCE</c>, as stored.</param>
/// <param name="BodySource"><c>RDB$PACKAGE_BODY_SOURCE</c>, as stored; null for a package without a body.</param>
/// <param name="SqlSecurity">
/// <c>RDB$SQL_SECURITY</c> (Firebird 4 and later) of the header: true <c>DEFINER</c>, false <c>INVOKER</c> —
/// the body takes no clause of its own. Null when none was declared, and on a Firebird 3 server.
/// </param>
/// <param name="HasValidBody"><c>RDB$VALID_BODY_FLAG</c>: false when the header was altered since the body was written — the flag gates CREATE-versus-RECREATE in the engine, not the body's fate — and it exists on Firebird 3 as well; null for a package without a body (<c>DROP PACKAGE BODY</c> nulls the source).</param>
/// <param name="OwnerName"><c>RDB$OWNER_NAME</c>.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record PackageRecord(string Name, string? HeaderSource, string? BodySource, bool? SqlSecurity, bool? HasValidBody, string? OwnerName,
    string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the package.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);
}

/// <summary>
/// A user trigger (<c>RDB$TRIGGERS</c>): on a table or a view, on the database, or on DDL. The catalog
/// keeps no owner for a trigger, and none is needed: no privilege is granted on a trigger — it appears in
/// <c>RDB$USER_PRIVILEGES</c> as a grantee only — so the DDL writes no grant for one.
/// </summary>
/// <param name="Name"><c>RDB$TRIGGER_NAME</c>.</param>
/// <param name="RelationName"><c>RDB$RELATION_NAME</c>: the table or view a table trigger fires for; null for a database or DDL trigger.</param>
/// <param name="TriggerType"><c>RDB$TRIGGER_TYPE</c>, the raw value: a table trigger's header is spelled from its slots, in the order the events were declared — the order the engine stores again (<see cref="TriggerTypes.DeclaredText"/>).</param>
/// <param name="Events">What it fires on, decoded from the raw value.</param>
/// <param name="Sequence"><c>RDB$TRIGGER_SEQUENCE</c>: its position among the triggers on the same event.</param>
/// <param name="Active">Whether <c>RDB$TRIGGER_INACTIVE</c> is 0.</param>
/// <param name="Source"><c>RDB$TRIGGER_SOURCE</c>: the PSQL body, as stored; null for an external-engine trigger, which has none.</param>
/// <param name="EngineName"><c>RDB$ENGINE_NAME</c> of an external-engine trigger; null for PSQL.</param>
/// <param name="Entrypoint"><c>RDB$ENTRYPOINT</c> of an external-engine trigger.</param>
/// <param name="SqlSecurity"><c>RDB$SQL_SECURITY</c> (Firebird 4 and later): true <c>DEFINER</c>, false <c>INVOKER</c>; null when not declared, or on Firebird 3.</param>
/// <param name="Description"><c>RDB$DESCRIPTION</c>.</param>
/// <param name="SystemFlag"><c>RDB$SYSTEM_FLAG</c>; null means user-defined.</param>
public sealed record TriggerRecord(string Name, string? RelationName, long TriggerType, TriggerEvents Events, int Sequence, bool Active,
    string? Source, string? EngineName, string? Entrypoint, bool? SqlSecurity, string? Description, int? SystemFlag)
{
    /// <summary>Whether the engine owns the trigger.</summary>
    public bool IsSystem => CatalogText.IsSystem(SystemFlag);

    /// <summary>Whether an external engine runs the trigger: it is written as its header and an <c>EXTERNAL NAME</c> clause then.</summary>
    public bool IsExternal => !string.IsNullOrEmpty(EngineName);

    /// <summary>Whether the trigger fires on DDL or on the database: it must be applied after every definition, as it fires on the statements that follow it.</summary>
    public bool IsDdlOrDatabase => Events.Kind != TriggerKind.Dml;
}
