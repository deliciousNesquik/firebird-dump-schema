using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
/// Invalid layout specification: an unknown preset, a file that is not TOML or not a valid layout,
/// a manifest written by a newer fb-dump. The one type for every layout refusal, like Python's single
/// <c>fb_dump/layout.py::LayoutError</c>; the CLI maps it to the usage exit code.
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

    public const string DefaultPreset = "numbered";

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

    // The built-in layouts, named in the order error messages list them (fb_dump/layout.py:60-64 PRESETS).
    private static readonly (string Name, Layout Layout)[] Presets =
    [
        ("numbered", Numbered),
        ("plain", Plain),
        ("flat", Flat),
    ];

    private static readonly string PresetNames = string.Join(", ", Presets.Select(p => p.Name));

    // ---- loading a layout: a preset name, TOML text, a file, or a tree's manifest ----

    /// <summary>One of the built-in layouts: <c>numbered</c>, <c>plain</c> or <c>flat</c>.</summary>
    /// <exception cref="LayoutException"><paramref name="name"/> is not a built-in preset.</exception>
    public static Layout Preset(string name) =>
        TryPreset(name, out var layout)
            ? layout
            : throw new LayoutException($"unknown layout preset {PythonRepr.Of(name)}; choose from {PresetNames}");

    /// <summary>
    /// Parses and validates a TOML layout document — the format described at the top of
    /// <c>fb_dump/layout.py</c>: every key optional, starting from the <c>numbered</c> preset.
    /// <paramref name="source"/> only names the text in error messages.
    /// </summary>
    /// <exception cref="LayoutException">The text is not TOML this fb-dump reads, or not a valid layout.</exception>
    public static Layout FromToml(string toml, string source)
    {
        if (toml.StartsWith('\uFEFF'))
        {
            // tomllib.loads() refuses a byte-order mark; only the file readers strip one (see ReadText).
            throw new LayoutException($"{source}: Unexpected byte order mark (at line 1, column 1)");
        }

        IDictionary<string, object> data;
        try
        {
            data = TomlDocument.Parse(toml);
        }
        catch (TomlDocumentException ex)
        {
            throw new LayoutException($"{source}: {ex.Description}", ex);
        }
        return FromDict(data, source);
    }

    /// <summary><paramref name="spec"/> is a preset name or a path to a TOML layout file.</summary>
    /// <exception cref="LayoutException"><paramref name="spec"/> is neither, or the file is not a valid layout.</exception>
    public static Layout Load(string spec)
    {
        if (TryPreset(spec, out var preset))
        {
            return preset;
        }
        if (!File.Exists(spec))
        {
            throw new LayoutException($"layout {PythonRepr.Of(spec)} is neither a preset ({PresetNames}) nor an existing file");
        }
        return FromToml(ReadText(spec), spec);
    }

    /// <summary>The layout recorded in an existing tree, or null if the tree has no manifest.</summary>
    /// <exception cref="LayoutException">The manifest exists but is not a layout this fb-dump reads.</exception>
    public static Layout? LoadManifest(string treeDir)
    {
        var manifest = Path.Combine(treeDir, ManifestName);
        return File.Exists(manifest) ? FromToml(ReadText(manifest), manifest) : null;
    }

    private static bool TryPreset(string? name, [NotNullWhen(true)] out Layout? layout)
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

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    // layout.py reads layout files in text mode (Path.read_text(encoding="utf-8-sig")): a leading
    // byte-order mark is dropped, "\r\n" and a lone "\r" both arrive as "\n", and anything else that is
    // not valid UTF-8 is a refusal (Python: UnicodeDecodeError → LayoutError). Only the file readers
    // translate newlines; FromToml keeps tomllib.loads() semantics and refuses a lone "\r" itself.
    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var start = bytes.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;
        try
        {
            return Utf8Strict.GetString(bytes, start, bytes.Length - start)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n');
        }
        catch (DecoderFallbackException ex)
        {
            throw new LayoutException($"{path}: not valid UTF-8: {ex.Message}", ex);
        }
    }

    // ---- validation: port of fb_dump/layout.py:185-271 ----
    // `data` is the parsed document, as tomllib would hand Python a dict: tables are dictionaries
    // in document order, scalars are string / long / double / bool. TOML has no null.

    private static readonly HashSet<string> AllowedKeys = new() { "version", "base", "file", "database", "dirs", "files" };

    private static Layout FromDict(IDictionary<string, object> data, string source)
    {
        var unknown = data.Keys.Where(key => !AllowedKeys.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new LayoutException($"{source}: unknown keys: {string.Join(", ", unknown)}");
        }

        var version = data.TryGetValue("version", out var versionValue) ? versionValue : (long)LayoutVersion;
        if (!IsLayoutVersion(version))
        {
            throw new LayoutException(
                $"{source}: layout version {PythonRepr.Of(version)} is not supported by this fb-dump (expected {LayoutVersion})");
        }

        // Python's from_dict also takes base=None for "no preset at all" — reachable only from its own
        // preset(), which builds the layouts this port keeps as static records. TOML has no null.
        var baseValue = data.TryGetValue("base", out var b) ? b : DefaultPreset;
        if (baseValue is not string baseName || !TryPreset(baseName, out var baseLayout))
        {
            throw new LayoutException($"{source}: unknown base preset {PythonRepr.Of(baseValue)}; choose from {PresetNames}");
        }

        // Preset defaults, then the document's own values.
        var dirs = new Dictionary<CategoryKey, string>(baseLayout.Dirs);
        var files = new OrderedDictionary<CategoryKey, string>();
        var file = (object?)baseLayout.FileTemplate;
        var database = (object?)baseLayout.DatabaseFile;

        if (data.TryGetValue("dirs", out var dirsNode))
        {
            foreach (var (key, value) in StrTable(dirsNode, $"{source}: [dirs]"))
            {
                dirs[key] = value;
            }
            // Every category, inherited ones included, in canonical order — as the preset's table lists them.
            for (var i = 0; i < CategoryKeys.Length; i++)
            {
                dirs[(CategoryKey)i] = NormalizeDir(dirs[(CategoryKey)i], $"{source}: dirs.{CategoryKeys[i]}");
            }
        }
        if (data.TryGetValue("files", out var filesNode))
        {
            // Document order is kept: the manifest writes [files] back in it.
            foreach (var (key, value) in StrTable(filesNode, $"{source}: [files]"))
            {
                files[key] = value;
            }
        }
        if (data.TryGetValue("file", out var fileNode))
        {
            file = fileNode;
        }
        if (data.TryGetValue("database", out var databaseNode))
        {
            database = databaseNode;
        }

        var fileTemplate = CheckTemplate(file, $"{source}: file");
        foreach (var (key, value) in files)
        {
            CheckTemplate(value, $"{source}: files.{CategoryKeys[(int)key]}");
        }
        if (database is not string databaseFile || databaseFile.Length == 0 || Unsafe(databaseFile)
            || databaseFile.Contains('/') || databaseFile.Contains('\\') || databaseFile.Trim('.', ' ') != databaseFile)
        {
            throw new LayoutException($"{source}: database must be a plain file name without {UnsafeList}");
        }
        return new Layout(dirs, fileTemplate, files.Count == 0 ? null : files, databaseFile);
    }

    // Python compares `version != LAYOUT_VERSION`, and in Python 1 == 1.0 == True: the float and the
    // boolean pass exactly like the integer does (layout.py:190).
    private static bool IsLayoutVersion(object? value) => value switch
    {
        long n => n == LayoutVersion,
        double d => d == LayoutVersion,
        bool b => b,
        _ => false,
    };

    // layout.py:225-235: the [dirs] / [files] table must map known category keys to strings.
    private static List<KeyValuePair<CategoryKey, string>> StrTable(object? value, string where)
    {
        if (value is not IDictionary<string, object> table)
        {
            throw new LayoutException($"{where} must be a table");
        }
        var entries = new List<KeyValuePair<CategoryKey, string>>(table.Count);
        foreach (var (key, item) in table)
        {
            var index = Array.IndexOf(CategoryKeys, key);
            if (index < 0)
            {
                throw new LayoutException($"{where}: unknown category {PythonRepr.Of(key)}; known: {string.Join(", ", CategoryKeys)}");
            }
            if (item is not string text)
            {
                throw new LayoutException($"{where}: {key} must be a string");
            }
            entries.Add(new((CategoryKey)index, text));
        }
        return entries;
    }

    // layout.py:238-239: a name must not carry what Windows rejects, nor control characters.
    private static bool Unsafe(string text) => text.Any(c => c < ' ' || UnsafeNoSeparator.Contains(c));

    // layout.py:242-247: separators become "/", "." and empty parts drop; the result stays inside the tree.
    private static string NormalizeDir(string value, string where)
    {
        var parts = value.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        if (value.StartsWith('/') || value.StartsWith('\\')
            || parts.Any(p => p == ".." || Unsafe(p) || p.Trim('.', ' ') != p))
        {
            throw new LayoutException(
                $"{where}: directory must be relative to the tree, without '..', drive letters or {UnsafeList}");
        }
        return string.Join("/", parts);
    }

    // layout.py:250-271: a file-name template takes the bare {name} and {type} placeholders and
    // nothing else that could leave the directory. Returns the template once it passes.
    private static string CheckTemplate(object? template, string where)
    {
        if (template is not string text || text.Length == 0)
        {
            throw new LayoutException($"{where} must be a non-empty string");
        }

        // Python walks the template with string.Formatter().parse(); this is the same walk. Doubled
        // braces are literal braces, so braces alone are safe; everything outside the fields is the literal.
        var fields = new HashSet<string>();
        var literal = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c != '{' && c != '}')
            {
                literal.Append(c);
                i++;
                continue;
            }
            var doubled = i + 1 < text.Length && text[i + 1] == c;
            if (c == '}' && !doubled)
            {
                throw new LayoutException($"{where}: Single '}}' encountered in format string");
            }
            if (doubled)
            {
                literal.Append(c);
                i += 2;
                continue;
            }

            // A replacement field: {name}, optionally with a conversion "!" or a format spec ":".
            var end = i + 1;
            while (end < text.Length && text[end] is not ('}' or ':' or '!'))
            {
                if (text[end] == '{')
                {
                    throw new LayoutException($"{where}: unexpected '{{' in field name");
                }
                end++;
            }
            if (end >= text.Length)
            {
                throw new LayoutException($"{where}: {(end == i + 1
                    ? "Single '{' encountered in format string"
                    : "expected '}' before end of string")}");
            }
            var name = text[(i + 1)..end];
            fields.Add(name);
            var decorated = false;
            if (text[end] == '!')
            {
                if (end + 1 >= text.Length)
                {
                    throw new LayoutException($"{where}: end of string while looking for conversion specifier");
                }
                end += 2;
                decorated = true;
                if (end < text.Length && text[end] is not ('}' or ':'))
                {
                    throw new LayoutException($"{where}: expected ':' after conversion specifier");
                }
            }
            if (end < text.Length && text[end] == ':')
            {
                var specStart = end + 1;
                end = SpecEnd(text, specStart, where);
                decorated |= end > specStart; // an empty spec is falsy for layout.py:260
            }
            if (end >= text.Length || text[end] != '}')
            {
                throw new LayoutException($"{where}: unmatched '{{' in format spec");
            }
            i = end + 1;
            if (decorated)
            {
                throw new LayoutException($"{where}: placeholders take no format spec or conversion ({{{name}}} only)");
            }
        }

        var literalText = literal.ToString();
        if (literalText.Contains('/') || literalText.Contains('\\'))
        {
            throw new LayoutException($"{where}: template must not contain path separators (use [dirs])");
        }
        if (Unsafe(literalText))
        {
            throw new LayoutException($"{where}: template must not contain {UnsafeList} or control characters");
        }
        if (!fields.Contains("name"))
        {
            throw new LayoutException($"{where}: template must contain {{name}}");
        }
        var unknownFields = fields.Where(f => f != "name" && f != "type").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (unknownFields.Count > 0)
        {
            throw new LayoutException($"{where}: unknown placeholders {string.Join(", ", unknownFields)}; allowed: {{name}}, {{type}}");
        }
        return text;
    }

    // The index of the '}' closing a format spec that starts at `start`; nested braces balance.
    private static int SpecEnd(string text, int start, string where)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && depth-- == 0)
            {
                return i;
            }
        }
        throw new LayoutException($"{where}: unmatched '{{' in format spec");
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

    // A value as a TOML basic string. The quote, the backslash, the control characters and DEL have to be
    // escaped; every other character is written as it is.
    private static string Quote(string value)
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
                // An empty format spec is the bare placeholder for str.format ("{name:}" is "{name}"),
                // and validation lets that one through (layout.py:260: `if spec or conversion`).
                if (field.EndsWith(':'))
                {
                    field = field[..^1];
                }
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

    // The same set without the two separators, which callers check where they belong: in a directory
    // they are the nesting syntax, in a template or a file name they are refused outright (layout.py:69).
    private static readonly string UnsafeNoSeparator = new(UnsafeChars.Where(c => c is not ('/' or '\\')).ToArray());

    // How layout.py:70 spells the set in its messages.
    private const string UnsafeList = ": * ? \" < > |";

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
