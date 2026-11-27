using System.Text;

namespace FbDump;

/// <summary>
/// An object category, in canonical dump order — the declaration order is the order of a full
/// dump and of the numbered preset. The snake_case canonical string is the value substituted for
/// the <c>{type}</c> template placeholder (and the manifest key in later tasks). Port of
/// <c>fb_dump/layout.py::CATEGORY_KEYS</c>.
/// </summary>
public enum CategoryKey
{
    Role = 0,
    Collation,
    ExternalFunction,
    Generator,
    Exception,
    Domain,
    Table,
    Index,
    Function,
    View,
    Procedure,
    Package,
    Trigger,
}

/// <summary>
/// Which directory each category lands in and how files are named — data, not code: a tree
/// carries its effective layout in the manifest, so it is self-describing. Port of
/// <c>fb_dump/layout.py::Layout</c>.
/// </summary>
/// <param name="Dirs">Category → tree-relative POSIX directory, "" meaning the tree root.</param>
/// <param name="FileTemplate">File-name template; <c>{name}</c> and <c>{type}</c> are filled by <see cref="PathFor"/>.</param>
/// <param name="FileOverrides">Optional per-category file-name template overrides.</param>
/// <param name="DatabaseFile">Database-level file (dialect, database grants).</param>
public sealed record Layout(
    IReadOnlyDictionary<CategoryKey, string> Dirs,
    string FileTemplate = "{name}.sql",
    IReadOnlyDictionary<CategoryKey, string>? FileOverrides = null,
    string DatabaseFile = "DATABASE.sql")
{
    /// <summary>Canonical snake_case keys in dump order; <c>CategoryKeys[(int)key]</c> is the <c>{type}</c> value.</summary>
    public static readonly string[] CategoryKeys =
    {
        "role", "collation", "external_function", "generator", "exception", "domain",
        "table", "index", "function", "view", "procedure", "package", "trigger",
    };

    // The preset directory tables, exactly as in fb_dump/layout.py:44-64.
    private static readonly (CategoryKey Key, string Dir)[] PlainTable =
    {
        (CategoryKey.Role, "ROLES"),
        (CategoryKey.Collation, "COLLATIONS"),
        (CategoryKey.ExternalFunction, "EXTERNAL_FUNCTIONS"),
        (CategoryKey.Generator, "GENERATORS"),
        (CategoryKey.Exception, "EXCEPTIONS"),
        (CategoryKey.Domain, "DOMAINS"),
        (CategoryKey.Table, "TABLES"),
        (CategoryKey.Index, "INDICES"),
        (CategoryKey.Function, "FUNCTIONS"),
        (CategoryKey.View, "VIEWS"),
        (CategoryKey.Procedure, "PROCEDURES"),
        (CategoryKey.Package, "PACKAGES"),
        (CategoryKey.Trigger, "TRIGGERS"),
    };

    // Static initializers run in declaration order: the dir tables first, then the preset layouts.
    private static readonly Dictionary<CategoryKey, string> PlainDirs =
        PlainTable.ToDictionary(p => p.Key, p => p.Dir);

    private static readonly Dictionary<CategoryKey, string> NumberedDirs = PlainTable
        .Select((p, i) => (p.Key, Dir: $"{i + 1:D2}_{p.Dir}"))
        .ToDictionary(p => p.Key, p => p.Dir);

    private static readonly Dictionary<CategoryKey, string> FlatDirs = Enum
        .GetValues<CategoryKey>()
        .ToDictionary(k => k, _ => "");

    private static readonly Layout Numbered = new(NumberedDirs);
    private static readonly Layout Plain = new(PlainDirs);
    private static readonly Layout Flat = new(FlatDirs, "{name}.{type}.sql");

    /// <summary>One of the built-in layouts: <c>numbered</c>, <c>plain</c> or <c>flat</c>.</summary>
    public static Layout Preset(string name) => name switch
    {
        "numbered" => Numbered,
        "plain" => Plain,
        "flat" => Flat,
        _ => throw new ArgumentException(
            $"unknown layout preset '{name}'; choose from numbered, plain, flat", nameof(name)),
    };

    /// <summary>Tree-relative path (POSIX separators) of the file for object <paramref name="name"/> of category <paramref name="key"/>.</summary>
    public string PathFor(CategoryKey key, string name)
    {
        var template = FileOverrides is not null && FileOverrides.TryGetValue(key, out var perCategory)
            ? perCategory
            : FileTemplate;
        var filename = FillTemplate(template, SafeComponent(name), CategoryKeys[(int)key]);
        var directory = Dirs[key];
        return directory.Length == 0 ? filename : $"{directory}/{filename}";
    }

    /// <summary>
    /// Makes an object name safe as a single file-name component. Firebird identifiers are usually
    /// <c>[A-Z0-9_$]</c>, but quoted identifiers may contain anything: path separators and characters
    /// Windows rejects become <c>_</c>, trailing dots/spaces are dropped, and Windows reserved device
    /// names get a <c>_</c> suffix so <c>CON.sql</c> never has to be created. Port of
    /// <c>fb_dump/layout.py::safe_component</c>.
    /// </summary>
    public static string SafeComponent(string name)
    {
        var stripped = StripEnds(name);
        var sb = new StringBuilder(stripped.Length);
        foreach (var ch in stripped)
            sb.Append(UnsafeChars.Contains(ch) || ch < ' ' ? '_' : ch);
        var safe = sb.ToString().TrimEnd('.', ' ');
        if (safe.Length == 0)
            return "_";
        var stemEnd = safe.IndexOf('.');
        var stem = stemEnd < 0 ? safe : safe[..stemEnd];
        if (ReservedStems.Contains(stem.ToUpperInvariant()))
            safe += "_";
        return safe;
    }

    /// <summary>
    /// Substitutes <c>{name}</c> and <c>{type}</c> in a single pass over the template, with Python
    /// <c>str.format</c> semantics (<c>fb_dump/layout.py:104</c>): doubled braces are literal braces,
    /// and substituted values are emitted verbatim — never re-scanned, so a name containing
    /// <c>{type}</c> is not substituted a second time.
    /// </summary>
    private static string FillTemplate(string template, string name, string type)
    {
        var sb = new StringBuilder(template.Length);
        for (var i = 0; i < template.Length; i++)
        {
            var brace = template[i];
            if (brace != '{' && brace != '}')
            {
                sb.Append(brace);
            }
            else if (i + 1 < template.Length && template[i + 1] == brace)
            {
                sb.Append(brace); // "{{"/"}}" escapes to a literal brace
                i++;
            }
            else if (brace == '}')
            {
                sb.Append(brace); // lone '}' — template validation rejects it anyway
            }
            else
            {
                var close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    sb.Append(brace); // unterminated '{' — template validation rejects it anyway
                    continue;
                }
                var field = template[(i + 1)..close];
                sb.Append(field switch
                {
                    "name" => name,
                    "type" => type,
                    // Unknown fields stay literal (Python raises KeyError; validation rejects them anyway).
                    _ => template[i..(close + 1)],
                });
                i = close;
            }
        }
        return sb.ToString();
    }

    // Windows rejects these in a file name; port of fb_dump/layout.py:68 _UNSAFE_CHARS.
    private const string UnsafeChars = "/\\:*?\"<>|";

    // Windows reserves the stem (the part before the first '.'), so CON.LOG is off-limits too;
    // port of fb_dump/layout.py:71-72 _RESERVED_STEMS.
    private static readonly HashSet<string> ReservedStems = new()
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    // Python's str.strip() also treats U+001C..U+001F as whitespace, .NET's char.IsWhiteSpace does
    // not — the ends are trimmed with Python's set so the port matches layout.py:87 exactly.
    private static string StripEnds(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && IsPythonSpace(value[start]))
            start++;
        while (end > start && IsPythonSpace(value[end - 1]))
            end--;
        return value[start..end];
    }

    private static bool IsPythonSpace(char c) =>
        char.IsWhiteSpace(c) || (c >= '\u001c' && c <= '\u001f');
}
