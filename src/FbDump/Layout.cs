using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace FbDump;

/// <summary>
/// An object category, in canonical dump order — the declaration order is the order of a full
/// dump and of the numbered preset. The snake_case canonical string is the value substituted for
/// the <c>{type}</c> template placeholder and the key the category is written under in the manifest.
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
/// Invalid layout specification: an unknown preset, a file that is not TOML or not a valid layout,
/// a manifest written by a newer fb-dump. The one type for every layout refusal; the CLI maps it to
/// the usage exit code.
/// </summary>
public sealed class LayoutException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// The names a layout uses for its files when nobody names any. The record's constructor defaults to them,
/// and the manifest leaves them out.
/// </summary>
public static class LayoutDefaults
{
    /// <summary>The file-name template: one file per object, named after it.</summary>
    public const string FileTemplate = "{name}.sql";

    /// <summary>The database-level file (dialect, database grants).</summary>
    public const string DatabaseFile = "DATABASE.sql";
}

/// <summary>
/// Which directory each category lands in and how files are named — data, not code: a tree
/// carries its effective layout in the manifest (<see cref="ManifestName"/>), so it is self-describing.
/// <see cref="ToToml"/> writes that manifest. Two layouts are equal when their directories,
/// templates and database file are equal — the dictionary members by content, not by reference;
/// see <see cref="Equals(Layout?)"/>.
/// </summary>
/// <param name="Dirs">Category → tree-relative POSIX directory, "" meaning the tree root.</param>
/// <param name="FileTemplate">File-name template; <c>{name}</c> and <c>{type}</c> are filled by <see cref="PathFor"/>.</param>
/// <param name="FileOverrides">
/// Per-category file-name template overrides, in the order <see cref="ToToml"/> writes them.
/// Null (and an empty table) means none.
/// </param>
/// <param name="DatabaseFile">Database-level file (dialect, database grants).</param>
public sealed record Layout(
    IReadOnlyDictionary<CategoryKey, string> Dirs,
    string FileTemplate = LayoutDefaults.FileTemplate,
    IReadOnlyDictionary<CategoryKey, string>? FileOverrides = null,
    string DatabaseFile = LayoutDefaults.DatabaseFile)
{
    /// <summary>Written into every tree; also the marker that a directory belongs to fb-dump.</summary>
    public const string ManifestName = ".fb-dump.toml";

    /// <summary>Written into every manifest; a tree from a newer fb-dump is refused, never guessed at.</summary>
    public const int LayoutVersion = 1;

    /// <summary>
    /// The tree's top-level entries as this layout accounts them: the database file, and the first
    /// component of every directory that is not the tree root. What the writer's unowned-entries
    /// check starts from — everything else standing in the root has to be a file of the layout's
    /// (<see cref="OwnsRootFile"/>) or it is a stranger a full dump would delete.
    /// </summary>
    public IReadOnlySet<string> TopLevelEntries()
    {
        var entries = new HashSet<string>(StringComparer.Ordinal) { DatabaseFile };
        foreach (var directory in Dirs.Values)
        {
            if (directory.Length > 0)
            {
                entries.Add(directory.Split('/')[0]);
            }
        }
        return entries;
    }

    /// <summary>
    /// Whether a file standing in the tree root is this layout's: the database file always is;
    /// otherwise a category written in the root claims every file of its template's suffix, and a
    /// template without a suffix claims the root whole. Names compare by the letters, whatever the
    /// case: the tree must read the same on a filesystem that keeps no case apart (ADR-0002).
    /// </summary>
    public bool OwnsRootFile(string name)
    {
        if (name == DatabaseFile)
        {
            return true;
        }
        for (var i = 0; i < CategoryKeys.Length; i++)
        {
            if (Dirs[(CategoryKey)i].Length != 0)
            {
                continue;
            }
            var template = FileOverrides is not null && FileOverrides.TryGetValue((CategoryKey)i, out var perCategory)
                ? perCategory
                : FileTemplate;
            var suffix = Path.GetExtension(template);
            if (suffix.Length == 0
                || name.ToLowerInvariant().EndsWith(suffix.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public const string DefaultPreset = "numbered";

    /// <summary>Canonical snake_case keys in dump order; <c>CategoryKeys[(int)key]</c> is the <c>{type}</c> value.</summary>
    public static readonly string[] CategoryKeys =
    {
        "role", "collation", "external_function", "generator", "exception", "domain",
        "table", "index", "function", "view", "procedure", "package", "trigger",
    };

    // Where the plain preset puts each category, in canonical order; the numbered preset prefixes each
    // directory with its number in that order.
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

    // Static initializers run in declaration order: the dir tables first, then the preset layouts,
    // then the registry that names them.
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

    // The built-in layouts, named in the order error messages list them.
    private static readonly (string Name, Layout Layout)[] Presets =
    [
        ("numbered", Numbered),
        ("plain", Plain),
        ("flat", Flat),
    ];

    internal static readonly string PresetNames = string.Join(", ", Presets.Select(p => p.Name));

    // ---- the built-in layouts ----

    /// <summary>One of the built-in layouts: <c>numbered</c>, <c>plain</c> or <c>flat</c>.</summary>
    /// <exception cref="LayoutException"><paramref name="name"/> is not a built-in preset.</exception>
    public static Layout Preset(string name) =>
        TryPreset(name, out var layout)
            ? layout
            : throw new LayoutException($"unknown layout preset \"{name}\"; choose from {PresetNames}");

    internal static bool TryPreset(string? name, [NotNullWhen(true)] out Layout? layout)
    {
        foreach (var (presetName, preset) in Presets)
        {
            if (presetName == name)
            {
                layout = preset;
                return true;
            }
        }
        layout = null;
        return false;
    }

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
    /// The manifest of a tree — <c>.fb-dump.toml</c> — as text. The first line is <c>version = 1</c>;
    /// <c>file</c> and <c>database</c> follow when they differ from the defaults; then a
    /// <c>[dirs]</c> table in canonical order and, when there are overrides, a <c>[files]</c> table in
    /// the order the overrides were given. Every value is a TOML basic string.
    /// Deterministic: the same layout gives the same text, with LF line endings and one closing
    /// newline, on every platform and under every culture — and the loader reads it back as the same
    /// layout.
    /// It assumes a layout that <see cref="LayoutLoader"/> or a preset produced: a record built by hand
    /// throws if its <see cref="Dirs"/> lack a category, and directory values are written as they are
    /// held, not normalized.
    /// </summary>
    public string ToToml()
    {
        // Invariant digits, should the version ever stop being an integer.
        var lines = new List<string> { $"version = {LayoutVersion.ToString(CultureInfo.InvariantCulture)}" };
        if (FileTemplate != LayoutDefaults.FileTemplate)
        {
            lines.Add($"file = {Quote(FileTemplate)}");
        }
        if (DatabaseFile != LayoutDefaults.DatabaseFile)
        {
            lines.Add($"database = {Quote(DatabaseFile)}");
        }
        lines.Add("");
        lines.Add("[dirs]");
        for (var i = 0; i < CategoryKeys.Length; i++)
        {
            lines.Add($"{CategoryKeys[i]} = {Quote(Dirs[(CategoryKey)i])}");
        }
        if (FileOverrides is { Count: > 0 })
        {
            lines.Add("");
            lines.Add("[files]");
            // As stored, not in canonical order: the order is the user's, and the manifest has to come
            // back as it was written.
            foreach (var (key, value) in FileOverrides)
            {
                lines.Add($"{CategoryKeys[CategoryIndex(key)]} = {Quote(value)}");
            }
        }
        return string.Join("\n", lines) + "\n";
    }

    private static int CategoryIndex(CategoryKey key) =>
        (uint)key < (uint)CategoryKeys.Length ? (int)key : throw new InvalidOperationException($"{key} is not a category.");

    /// <summary>
    /// A value as a TOML basic string. The quote, the backslash, the control characters and DEL are
    /// escaped; Unicode line separators (U+0085, U+2028, U+2029) pass through as they are. The
    /// manifest writes its values this way, and a refusal names a value this way.
    /// </summary>
    internal static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\f': sb.Append("\\f"); break;
                case '\r': sb.Append("\\r"); break;
                case < ' ':
                case '\u007f':
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// Structural equality: the template, the database file, and both dictionaries by content and
    /// whatever their order. A targeted export compares the requested layout with the one recorded
    /// in the tree's manifest, so two separately built records have to recognise each other. Written
    /// by hand because a record's own equality compares the dictionaries by reference. Where "no
    /// overrides" could be null or an empty table, the two are one layout. The record synthesises
    /// <c>Equals(object)</c> and the <c>==</c>/<c>!=</c> operators on top of this one.
    /// </summary>
    public bool Equals(Layout? other) =>
        other is not null
        && FileTemplate == other.FileTemplate
        && DatabaseFile == other.DatabaseFile
        && SameEntries(Dirs, other.Dirs)
        && SameEntries(FileOverrides, other.FileOverrides);

    /// <summary>Consistent with <see cref="Equals(Layout?)"/>: equal layouts hash alike.</summary>
    public override int GetHashCode() =>
        HashCode.Combine(FileTemplate, DatabaseFile, EntriesHash(Dirs), EntriesHash(FileOverrides));

    // The same entries, whatever the order. Null and empty are the same table.
    private static bool SameEntries(IReadOnlyDictionary<CategoryKey, string>? left, IReadOnlyDictionary<CategoryKey, string>? right)
    {
        if (left is not { Count: > 0 })
        {
            return right is not { Count: > 0 };
        }
        if (right is null || left.Count != right.Count)
        {
            return false;
        }
        foreach (var (key, value) in left)
        {
            if (!right.ContainsKey(key) || right[key] != value)
            {
                return false;
            }
        }
        return true;
    }

    // A hash of the entries, whatever the order, so that equal layouts hash alike. Null and empty give 0.
    private static int EntriesHash(IReadOnlyDictionary<CategoryKey, string>? table)
    {
        var hash = 0;
        if (table is not null)
        {
            foreach (var (key, value) in table)
            {
                hash ^= HashCode.Combine((int)key, value);
            }
        }
        return hash;
    }

    /// <summary>
    /// Makes an object name safe as a single file-name component. Firebird identifiers are usually
    /// <c>[A-Z0-9_$]</c>, but quoted identifiers may contain anything: path separators and characters
    /// Windows rejects become <c>_</c>, trailing dots/spaces are dropped, and Windows reserved device
    /// names get a <c>_</c> suffix so <c>CON.sql</c> never has to be created.
    /// </summary>
    public static string SafeComponent(string name)
    {
        var stripped = name.Trim();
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
    /// Substitutes <c>{name}</c> and <c>{type}</c> in a single pass over the template: doubled braces
    /// are literal braces, and substituted values are emitted verbatim — never re-scanned, so a name
    /// containing <c>{type}</c> is not substituted a second time.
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
                // An empty format spec ("{name:}") is the bare placeholder, and validation lets that one through.
                if (field.EndsWith(':'))
                {
                    field = field[..^1];
                }
                sb.Append(field switch
                {
                    "name" => name,
                    "type" => type,
                    // Unknown fields stay literal; validation rejects them anyway.
                    _ => template[i..(close + 1)],
                });
                i = close;
            }
        }
        return sb.ToString();
    }

    // Windows rejects these in a file name — here for the file-name components, in LayoutLoader for the
    // values it validates.
    internal const string UnsafeChars = "/\\:*?\"<>|";

    // Windows reserves the stem (the part before the first '.'), so CON.LOG is off-limits too.
    private static readonly HashSet<string> ReservedStems = new()
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };
}
