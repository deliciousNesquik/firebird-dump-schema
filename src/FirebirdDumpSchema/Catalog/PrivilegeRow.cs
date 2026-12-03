namespace FirebirdDumpSchema;

/// <summary>
/// One row of <c>RDB$USER_PRIVILEGES</c>, raw: every code as the catalog stores it and nothing decoded.
/// The grants layer reads these rows directly (<see cref="GrantIndex"/> sorts them into buckets,
/// <see cref="GrantRenderer"/> writes them), so a code it does not know costs one skipped row — never
/// a failed dump. The names are compared exactly: <c>D</c>, the owner, the grantor. Whatever pads them
/// in the catalog is trimmed before a row is built.
/// </summary>
/// <param name="UserName"><c>RDB$USER</c>: the grantee — a user, a role, a procedure, a view, a trigger, a function, a package, a group, or <c>PUBLIC</c>.</param>
/// <param name="PrivilegeCode">
/// <c>RDB$PRIVILEGE</c>, one character: <c>S</c> select, <c>I</c> insert, <c>U</c> update, <c>D</c> delete,
/// <c>R</c> references, <c>X</c> execute, <c>G</c> usage, <c>M</c> member of a role; <c>C</c> create,
/// <c>L</c> alter, <c>O</c> drop — the DDL privileges of Firebird 3 and later.
/// </param>
/// <param name="SubjectName"><c>RDB$RELATION_NAME</c>: the name of the object the privilege is on, whatever its type.</param>
/// <param name="SubjectType"><c>RDB$OBJECT_TYPE</c>: what the subject is; null when the catalog's code could not be read.</param>
/// <param name="UserType"><c>RDB$USER_TYPE</c>: what the grantee is; null when the catalog's code could not be read.</param>
/// <param name="FieldName">
/// <c>RDB$FIELD_NAME</c>: the column of a column-level privilege; <c>D</c> for a <c>DEFAULT</c> role
/// membership (Firebird 4 and later); null — an empty value reads the same — for a privilege on the
/// whole relation.
/// </param>
/// <param name="GrantOption"><c>RDB$GRANT_OPTION</c>: whether the grantee may grant the privilege on.</param>
/// <param name="Grantor"><c>RDB$GRANTOR</c>: who granted; null or empty for the role memberships the engine writes itself.</param>
public sealed record PrivilegeRow(
    string UserName,
    char PrivilegeCode,
    string SubjectName,
    int? SubjectType,
    int? UserType,
    string? FieldName,
    bool GrantOption,
    string? Grantor);
