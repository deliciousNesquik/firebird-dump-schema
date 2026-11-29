using System.Globalization;
using System.Text.RegularExpressions;

namespace FbDump;

/// <summary>
/// GRANT statements from raw <see cref="PrivilegeRow"/>s, grouped per subject object — the owner's
/// implicit rights and the role memberships the engine wrote itself left out. Facts of
/// <c>RDB$USER_PRIVILEGES</c> this relies on:
/// <list type="bullet">
/// <item>tables and views are one namespace, <see cref="GrantNamespace.Relation"/>;</item>
/// <item>the DDL privileges of Firebird 3 and later (<c>GRANT CREATE TABLE …</c>, <c>RDB$OBJECT_TYPE</c>
/// 22–33) and <c>CREATE/ALTER/DROP DATABASE</c> (type 21) belong to the database, not to an object;</item>
/// <item>the owner's own privileges on an object are stored like any other grant. They are implicit and
/// come back with the object, so they are not written — except a Firebird 4 <c>DEFAULT</c> role
/// membership (<c>RDB$FIELD_NAME = 'D'</c>), which is configuration and is written;</item>
/// <item>a role membership with an empty <c>RDB$GRANTOR</c> was written by the engine when the database
/// was created, not by a <c>GRANT</c>, and is not written either;</item>
/// <item><c>RDB$GRANTOR</c> is written as <c>GRANTED BY</c> whenever it is not the owner.</item>
/// </list>
/// What these tables cannot read is never guessed at: a grantee of an unknown kind costs a warning and
/// its statement here (a skipped row in <see cref="RenderDatabaseGrants"/>); a privilege code that makes
/// no sense for the namespace is ignored. Neither ever makes a wrong statement.
/// </summary>
public static partial class GrantRenderer
{
    /// <summary><c>RDB$USER_TYPE</c> of a user — the kind the owner rule and <c>PUBLIC</c> key on.</summary>
    const int UserType = 8;
    const string Public = "PUBLIC";

    const char MemberCode = 'M';
    const char ExecuteCode = 'X';
    const char UsageCode = 'G';

    /// <summary><c>RDB$FIELD_NAME</c> of a <c>DEFAULT</c> role membership.</summary>
    const string DefaultMarker = "D";

    // RDB$USER_TYPE of a grantee -> the keyword before its name. Explicit keywords keep a user and a
    // role of the same name apart when the script is replayed.
    private static readonly Dictionary<int, string> GranteeKeyword = new()
    {
        [UserType] = "USER ", [13] = "ROLE ", [5] = "PROCEDURE ", [2] = "TRIGGER ", [1] = "VIEW ",
        [15] = "FUNCTION ", [18] = "PACKAGE ", [12] = "GROUP ",
    };

    // The order the grantee kinds are written in. A kind that is not here is unknown: it sorts last,
    // and is not written.
    private static readonly Dictionary<int, int> GranteeOrder = new()
    {
        [UserType] = 0, [13] = 1, [12] = 2, [1] = 3, [2] = 4, [5] = 5, [15] = 6, [18] = 7,
    };
    const int UnknownGranteeRank = 99;

    // The keyword between ON and the subject, per namespace; a relation has none.
    private static readonly Dictionary<string, string> OnKeyword = new()
    {
        [GrantNamespace.Relation] = "", [GrantNamespace.Procedure] = "PROCEDURE ", [GrantNamespace.Function] = "FUNCTION ",
        [GrantNamespace.Package] = "PACKAGE ", [GrantNamespace.Exception] = "EXCEPTION ", [GrantNamespace.Generator] = "SEQUENCE ",
    };

    // The privileges of a relation in the order they are written, and their names.
    private static readonly char[] TablePrivileges = ['S', 'I', 'U', 'D', 'R'];
    private static readonly Dictionary<char, string> PrivilegeName = new()
    {
        ['S'] = "SELECT", ['I'] = "INSERT", ['U'] = "UPDATE", ['D'] = "DELETE", ['R'] = "REFERENCES",
    };

    // The DDL privileges: the code is the verb and the subject type names the noun (GrantIndex.DdlNoun).
    // The database itself — subject type 21 — has verbs of its own.
    private static readonly Dictionary<char, string> DdlVerb = new() { ['C'] = "CREATE", ['L'] = "ALTER ANY", ['O'] = "DROP ANY" };
    private static readonly Dictionary<char, string> DatabaseVerb = new() { ['C'] = "CREATE DATABASE", ['L'] = "ALTER DATABASE", ['O'] = "DROP DATABASE" };

    // An identifier Firebird takes as it is: a capital letter, then capitals, digits, underscore, dollar.
    // Anchored at the very end — a name that ends in a newline is not plain, and gets quoted.
    [GeneratedRegex(@"\A[A-Z][A-Z0-9_$]*\z")]
    private static partial Regex PlainIdent();

    /// <summary>
    /// An identifier as Firebird needs it in dialect 3: a plain one — <c>[A-Z][A-Z0-9_$]*</c> — as it is,
    /// unless <paramref name="isKeyword"/> says it is a reserved word; anything else in double quotes, a
    /// quote inside doubled. The keyword test is asked about plain names only: a name that needs quotes
    /// is never mistaken for a keyword.
    /// </summary>
    public static string QuoteIdent(string name, Func<string, bool>? isKeyword = null) =>
        PlainIdent().IsMatch(name) && !(isKeyword?.Invoke(name) ?? false)
            ? name
            : "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// The GRANT statements for one subject, in the order they are written. Privileges merge into one
    /// statement per grantee, grantor, grant option and — for a role — membership kind.
    /// </summary>
    /// <param name="privileges">The privileges on the subject, as <see cref="GrantIndex.ForObject"/> hands them out.</param>
    /// <param name="ns">The subject's namespace, one of <see cref="GrantNamespace"/>.</param>
    /// <param name="subject">The subject's name as the script carries it: already quoted (<see cref="QuoteIdent"/>).</param>
    /// <param name="owner">
    /// The subject's owner. The owner's own privileges on it are implicit and left out. Null when the
    /// owner is unknown: nothing is left out, and no <c>GRANTED BY</c> is written.
    /// </param>
    /// <param name="isKeyword">Tells a reserved word; null when every plain name is taken as it is.</param>
    public static IReadOnlyList<string> RenderGrants(IEnumerable<PrivilegeRow> privileges, string ns, string subject,
        string? owner = null, Func<string, bool>? isKeyword = null)
    {
        var groups = new Dictionary<GroupKey, List<PrivilegeRow>>();
        foreach (var p in privileges)
        {
            if (p.UserType is not int userType)
            {
                Log.Warning($"Privilege on {subject} with an unreadable grantee type was not dumped");
                continue;
            }
            if (ns == GrantNamespace.Role && string.IsNullOrEmpty(p.Grantor))
            {
                // No GRANT can leave RDB$GRANTOR empty: the engine writes these rows itself while creating
                // the database (RDB$ADMIN for SYSDBA and for whoever created it). Dumping them makes an
                // empty database look like it has a schema, and applying the dump adds a second, redundant
                // row for each of them — so a dump of the restored database differs from the dump it came
                // from, and grows on every round.
                continue;
            }
            var marker = ns == GrantNamespace.Role ? p.FieldName ?? "" : "";
            if (owner is not null && userType == UserType && p.UserName == owner && marker != DefaultMarker)
            {
                continue; // implicit owner rights
            }
            var key = new GroupKey(userType, p.UserName, p.GrantOption, marker, p.Grantor ?? "");
            if (!groups.TryGetValue(key, out var rows))
            {
                groups[key] = rows = new();
            }
            rows.Add(p);
        }

        var stmts = new List<string>();
        // By grantee kind, then name, then the rest — names ordinally.
        var ordered = groups
            .OrderBy(entry => Rank(entry.Key.UserType))
            .ThenBy(entry => entry.Key.UserName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.WithGrant)
            .ThenBy(entry => entry.Key.Marker, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.Grantor, StringComparer.Ordinal);
        foreach (var (key, privs) in ordered)
        {
            var grantee = Grantee(key.UserType, key.UserName, isKeyword);
            if (grantee is null)
            {
                // Invariant digits: the type is a number, and this line is written like any other.
                var type = key.UserType.ToString(CultureInfo.InvariantCulture);
                Log.Warning($"Privilege on {subject} for grantee {Layout.Quote(key.UserName)} of unknown type {type} was not dumped");
                continue;
            }
            var by = GrantedBy(key.Grantor, owner, isKeyword);

            if (ns == GrantNamespace.Role)
            {
                if (!privs.Any(p => p.PrivilegeCode == MemberCode))
                {
                    continue;
                }
                var defaultRole = key.Marker == DefaultMarker ? "DEFAULT " : "";
                var adminOption = key.WithGrant ? " WITH ADMIN OPTION" : "";
                stmts.Add($"GRANT {defaultRole}{subject} TO {grantee}{adminOption}{by}");
                continue;
            }

            var grantOption = key.WithGrant ? " WITH GRANT OPTION" : "";
            if (ns == GrantNamespace.Relation)
            {
                var parts = new List<string>();
                foreach (var code in TablePrivileges)
                {
                    var items = privs.Where(p => p.PrivilegeCode == code).ToList();
                    if (items.Count == 0)
                    {
                        continue;
                    }
                    // All on columns: the columns are named. One on the whole table: the table-level
                    // privilege covers the others, and only it is written.
                    parts.Add(items.All(OnColumn)
                        ? $"{PrivilegeName[code]} ({string.Join(", ", items.Select(p => QuoteIdent(p.FieldName!, isKeyword)).Distinct().Order(StringComparer.Ordinal))})"
                        : PrivilegeName[code]);
                }
                if (parts.Count > 0)
                {
                    stmts.Add($"GRANT {string.Join(", ", parts)} ON {subject} TO {grantee}{grantOption}{by}");
                }
            }
            else if (ns is GrantNamespace.Procedure or GrantNamespace.Function or GrantNamespace.Package)
            {
                if (privs.Any(p => p.PrivilegeCode == ExecuteCode))
                {
                    stmts.Add($"GRANT EXECUTE ON {OnKeyword[ns]}{subject} TO {grantee}{grantOption}{by}");
                }
            }
            else if (ns is GrantNamespace.Exception or GrantNamespace.Generator)
            {
                if (privs.Any(p => p.PrivilegeCode == UsageCode))
                {
                    stmts.Add($"GRANT USAGE ON {OnKeyword[ns]}{subject} TO {grantee}{grantOption}{by}");
                }
            }
        }
        return stmts;
    }

    /// <summary>
    /// The database-level GRANTs — the DDL privileges and <c>CREATE/ALTER/DROP DATABASE</c> — in the order they
    /// are written: by subject type, privilege, grantee kind, grantee, grantor, whatever order the rows
    /// came in. A row these tables cannot read is counted and left out, without a warning: it has no
    /// object to name.
    /// </summary>
    /// <param name="owner">The database's owner: whoever else granted is written as <c>GRANTED BY</c>. Null writes no <c>GRANTED BY</c> at all.</param>
    /// <param name="isKeyword">Tells a reserved word; null when every plain name is taken as it is.</param>
    /// <returns>The statements, and how many privileges were not written.</returns>
    public static (IReadOnlyList<string> Stmts, int Skipped) RenderDatabaseGrants(IEnumerable<PrivilegeRow> privileges,
        string? owner = null, Func<string, bool>? isKeyword = null)
    {
        var stmts = new List<string>();
        var skipped = 0;
        var ordered = privileges
            .OrderBy(p => SortCode(p.SubjectType))
            .ThenBy(p => p.PrivilegeCode)
            .ThenBy(p => SortCode(p.UserType))
            .ThenBy(p => p.UserName, StringComparer.Ordinal)
            .ThenBy(p => p.Grantor ?? "", StringComparer.Ordinal);
        foreach (var p in ordered)
        {
            string? what;
            if (p.SubjectType == GrantIndex.DatabaseType)
            {
                what = DatabaseVerb.TryGetValue(p.PrivilegeCode, out var verb) ? verb : null;
            }
            else
            {
                what = p.SubjectType is int subjectType
                    && DdlVerb.TryGetValue(p.PrivilegeCode, out var verb)
                    && GrantIndex.DdlNoun.TryGetValue(subjectType, out var noun)
                        ? $"{verb} {noun}"
                        : null;
            }
            var grantee = p.UserType is int userType ? Grantee(userType, p.UserName, isKeyword) : null;
            if (what is null || grantee is null)
            {
                skipped++;
                continue;
            }
            var option = p.GrantOption ? " WITH GRANT OPTION" : "";
            stmts.Add($"GRANT {what} TO {grantee}{option}{GrantedBy(p.Grantor ?? "", owner, isKeyword)}");
        }
        return (stmts, skipped);
    }

    // Where an absent code sorts: before every real one. Zero sorts with it — no DDL subject type and no
    // grantee kind is 0, and a relation (subject type 0) is not a privilege of the database.
    static int SortCode(int? code) => code is int value && value != 0 ? value : -1;

    // The grantee as written after TO: PUBLIC bare, a keyword and the quoted name for a kind the table
    // knows, null for any other kind.
    static string? Grantee(int userType, string name, Func<string, bool>? isKeyword) =>
        userType == UserType && name == Public
            ? Public
            : GranteeKeyword.TryGetValue(userType, out var keyword) ? keyword + QuoteIdent(name, isKeyword) : null;

    // " GRANTED BY <grantor>" when the grantor is known and is not the owner: the owner's own grants say nothing.
    static string GrantedBy(string grantor, string? owner, Func<string, bool>? isKeyword) =>
        grantor.Length > 0 && owner is not null && grantor != owner ? $" GRANTED BY {QuoteIdent(grantor, isKeyword)}" : "";

    static bool OnColumn(PrivilegeRow p) => p.FieldName is { Length: > 0 };

    static int Rank(int userType) => GranteeOrder.TryGetValue(userType, out var rank) ? rank : UnknownGranteeRank;

    // One grantee group: the privileges of one subject for one grantee, from one grantor, with or without
    // the grant option and — for a role — of one membership kind (DEFAULT or not). It is the dictionary
    // key of RenderGrants, compared field by field.
    readonly record struct GroupKey(int UserType, string UserName, bool WithGrant, string Marker, string Grantor);
}
