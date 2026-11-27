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
        var filename = template
            .Replace("{name}", SafeComponent(name))
            .Replace("{type}", CategoryKeys[(int)key]);
        var directory = Dirs[key];
        return directory.Length == 0 ? filename : $"{directory}/{filename}";
    }

    // TODO(Task 6): real implementation — mirror fb_dump/layout.py::safe_component
    // (unsafe chars → '_', trailing dots/spaces dropped, Windows reserved stems get a '_' suffix).
    private static string SafeComponent(string name) => name;
}
