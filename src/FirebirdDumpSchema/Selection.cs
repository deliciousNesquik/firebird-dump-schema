namespace FirebirdDumpSchema;

/// <summary>
/// The <c>--type</c> table: every category of the walk under its key and under the aliases 1.x took —
/// <c>external-function</c>, <c>external_function</c> and <c>udf</c> for the external functions,
/// <c>sequence</c> for a generator, <c>proc</c> for a procedure. The table is exact and ordinal: a
/// case-changed alias is no alias (the parser refuses it before this lookup runs), and <see
/// cref="Names"/> — what <c>--type</c> accepts, what the usage and a refusal list — is every accepted
/// string sorted ordinally. Ported from 1.x's categories.py registry.
/// </summary>
public static class CategoryAliases
{
    // The key with the spellings it answers, the key first — a category is always its own type.
    static readonly (CategoryKey Key, string[] Aliases)[] Groups =
    [
        (CategoryKey.Role, ["role"]),
        (CategoryKey.Collation, ["collation"]),
        (CategoryKey.ExternalFunction, ["external-function", "external_function", "udf"]),
        (CategoryKey.Generator, ["generator", "sequence"]),
        (CategoryKey.Exception, ["exception"]),
        (CategoryKey.Domain, ["domain"]),
        (CategoryKey.Table, ["table"]),
        (CategoryKey.Index, ["index"]),
        (CategoryKey.Function, ["function"]),
        (CategoryKey.View, ["view"]),
        (CategoryKey.Procedure, ["procedure", "proc"]),
        (CategoryKey.Package, ["package"]),
        (CategoryKey.Trigger, ["trigger"]),
    ];

    static readonly Dictionary<string, CategoryKey> ByAlias = Groups
        .SelectMany(group => group.Aliases.Select(alias => (Alias: alias, group.Key)))
        .ToDictionary(pair => pair.Alias, pair => pair.Key, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="alias"/> names a category; its key through <paramref name="key"/>.</summary>
    public static bool TryParse(string alias, out CategoryKey key) => ByAlias.TryGetValue(alias, out key);

    // Derived from Groups, never spelled beside it: the parser's choices are this table's, so a new
    // alias or key cannot drift apart from what --type accepts (ArgsTests pin the agreement).
    /// <summary>Every accepted <c>--type</c> value, sorted ordinally.</summary>
    public static readonly string[] Names =
        Groups.SelectMany(group => group.Aliases).OrderBy(alias => alias, StringComparer.Ordinal).ToArray();
}

/// <summary>
/// The names the command line asked for, resolved against the walk: <paramref name="Matches"/> are
/// the walk's entries they answer, and <paramref name="Missing"/> the names nothing answers. The
/// targeted export walks the matches in this order — the walk's own, categories canonical and names
/// ordinal within one, because <see cref="Categories.Of"/> sorted them already; a name that exists in
/// several categories matches several times, and one entry stands once however many spellings named
/// it. Matching is ordinal-ignore-case over the trimmed name (Firebird folds unquoted identifiers to
/// upper case), and a name found in several categories says so once on stderr — the categories
/// ordinally, keys as <c>--list</c> spells them.
/// </summary>
/// <param name="Matches">The entries the names answer, in the walk's order — never re-sorted.</param>
/// <param name="Missing">The given names with no match, each spelled as it was given.</param>
public sealed record Selection(IReadOnlyList<Categories.Entry> Matches, IReadOnlyList<string> Missing)
{
    /// <summary>
    /// The names against the snapshot's walk, narrowed to <paramref name="type"/> when one is given —
    /// a name that exists only outside the type is then missing like an unknown one.
    /// </summary>
    public static Selection Resolve(CatalogSnapshot snapshot, IReadOnlyList<string> names, CategoryKey? type)
    {
        // What was asked, name by name: the trimmed spelling is what matches and what the info line
        // quotes; the spelling as given is what a missing name comes back in.
        var asked = names.Select(name => name.Trim()).ToList();
        var spellings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // trimmed → first
        foreach (var trimmed in asked)
        {
            spellings.TryAdd(trimmed, trimmed);
        }

        var matches = new List<Categories.Entry>();
        var categories = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); // name → its keys
        foreach (var entry in Categories.Of(snapshot))
        {
            if (type is { } wanted && entry.Key != wanted)
            {
                continue;
            }
            if (!spellings.TryGetValue(entry.Name, out var name))
            {
                continue;
            }
            matches.Add(entry);
            if (!categories.TryGetValue(name, out var keys))
            {
                keys = [];
                categories.Add(name, keys);
            }
            var key = Layout.CategoryKeys[(int)entry.Key];
            if (!keys.Contains(key))
            {
                keys.Add(key);
            }
        }

        // One line per name that hit several categories, in the order the names were given — the
        // repeats resolved to entries already collected and stay silent, like 1.x's.
        foreach (var (name, keys) in categories.OrderBy(pair => asked.IndexOf(pair.Key)))
        {
            if (keys.Count > 1)
            {
                keys.Sort(StringComparer.Ordinal);
                Log.Info($"\"{name}\" matched several categories: {string.Join(", ", keys)}");
            }
        }

        // Every given occurrence that answered nothing — repeats included, spelled as given.
        var found = new HashSet<string>(categories.Keys, StringComparer.OrdinalIgnoreCase);
        var missing = names.Where((_, i) => !found.Contains(asked[i])).ToList();
        return new Selection(matches, missing);
    }
}
