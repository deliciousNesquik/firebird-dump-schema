namespace FirebirdDumpSchema;

/// <summary>
/// The namespaces a privilege subject lives in — the names the object categories go by, so a category
/// asks the <see cref="GrantIndex"/> for its grants under its own name.
/// </summary>
public static class GrantNamespace
{
    /// <summary>Tables and views: the catalog keeps the privileges of both (<c>RDB$OBJECT_TYPE</c> 0 and 1) in one namespace.</summary>
    public const string Relation = "relation";
    public const string Procedure = "procedure";
    public const string Function = "function";
    public const string Package = "package";
    public const string Exception = "exception";
    /// <summary>Generators — the privilege on them is <c>USAGE ON SEQUENCE</c>.</summary>
    public const string Generator = "generator";
    public const string Role = "role";
}

/// <summary>
/// Privileges bucketed by (namespace, subject name), the database-level ones apart — in the order the
/// catalog returned them, within a bucket and across. <see cref="ForObject"/> records what was handed
/// out, so the caller can report the privileges whose subject never made it into the dump (system
/// objects). A row whose subject type is unknown or could not be read is <see cref="Unmapped"/>, never
/// lost: nothing here throws.
/// </summary>
public sealed class GrantIndex
{
    /// <summary><c>RDB$OBJECT_TYPE</c> of the database privileges — <c>CREATE DATABASE</c>, <c>ALTER DATABASE</c>, <c>DROP DATABASE</c>: of the database, not of an object.</summary>
    internal const int DatabaseType = 21;

    // RDB$OBJECT_TYPE of a privilege subject -> the namespace it shares with the categories.
    private static readonly Dictionary<int, string> SubjectNamespace = new()
    {
        [0] = GrantNamespace.Relation, [1] = GrantNamespace.Relation, [5] = GrantNamespace.Procedure,
        [15] = GrantNamespace.Function, [18] = GrantNamespace.Package, [7] = GrantNamespace.Exception,
        [14] = GrantNamespace.Generator, [13] = GrantNamespace.Role,
    };

    /// <summary>
    /// <c>RDB$OBJECT_TYPE</c> of the DDL privileges of Firebird 3 and later (<c>GRANT CREATE TABLE …</c>)
    /// and the noun each is written with. They belong to the database, not to an object.
    /// </summary>
    internal static readonly Dictionary<int, string> DdlNoun = new()
    {
        [22] = "TABLE", [23] = "VIEW", [24] = "PROCEDURE", [25] = "FUNCTION", [26] = "PACKAGE",
        [27] = "SEQUENCE", [28] = "DOMAIN", [29] = "EXCEPTION", [30] = "ROLE",
        [31] = "CHARACTER SET", [32] = "COLLATION", [33] = "FILTER",
    };

    // Tuple equality is ordinal for the strings, which is what names are compared by everywhere.
    readonly Dictionary<(string Namespace, string Name), List<PrivilegeRow>> objects = new();
    readonly HashSet<(string Namespace, string Name)> consumed = new();
    readonly List<PrivilegeRow> database = new();
    readonly List<PrivilegeRow> unmapped = new();

    public GrantIndex(IEnumerable<PrivilegeRow> privileges)
    {
        foreach (var p in privileges)
        {
            if (p.SubjectType is not int subjectType)
            {
                unmapped.Add(p);
            }
            else if (subjectType == DatabaseType || DdlNoun.ContainsKey(subjectType))
            {
                database.Add(p);
            }
            else if (SubjectNamespace.TryGetValue(subjectType, out var ns))
            {
                if (!objects.TryGetValue((ns, p.SubjectName), out var rows))
                {
                    objects[(ns, p.SubjectName)] = rows = new();
                }
                rows.Add(p);
            }
            else
            {
                unmapped.Add(p);
            }
        }
    }

    /// <summary>The privileges of the database itself: the DDL ones (<c>GRANT CREATE TABLE …</c>) and <c>CREATE/ALTER/DROP DATABASE</c>.</summary>
    public IReadOnlyList<PrivilegeRow> Database => database;

    /// <summary>The privileges whose subject type is unknown or could not be read — nothing was done with them.</summary>
    public IReadOnlyList<PrivilegeRow> Unmapped => unmapped;

    /// <summary>
    /// The privileges on <paramref name="name"/> in the namespace <paramref name="ns"/>, in catalog order;
    /// none when the object has none. Asking is recorded: the object counts as written to, whether or not
    /// it had a privilege.
    /// </summary>
    public IReadOnlyList<PrivilegeRow> ForObject(string ns, string name)
    {
        consumed.Add((ns, name));
        return objects.TryGetValue((ns, name), out var rows) ? rows : Array.Empty<PrivilegeRow>();
    }

    /// <summary>
    /// Every (namespace, subject name) that holds privileges and was never asked for with
    /// <see cref="ForObject"/> — the system objects, typically — sorted by namespace, then name, ordinally.
    /// </summary>
    public IReadOnlyList<(string Namespace, string Name)> Unconsumed() =>
        objects.Keys
            .Where(key => !consumed.Contains(key))
            .OrderBy(key => key.Namespace, StringComparer.Ordinal)
            .ThenBy(key => key.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Marks every privilege whose subject is one of the pairs as consumed, silently: the privileges
    /// of an object the selection filtered out are the user's own decision, and the system-objects
    /// line has nothing to say about them.
    /// </summary>
    internal void Forget(IEnumerable<(string Namespace, string Name)> subjects)
    {
        foreach (var subject in subjects)
        {
            consumed.Add(subject);
        }
    }
}
