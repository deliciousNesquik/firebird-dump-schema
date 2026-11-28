using System.Globalization;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace FbDump;

/// <summary>
/// Reads a layout and validates it: from TOML text, from a file, or from the manifest of an existing
/// tree. <see cref="Layout"/> is the value; this is everything that turns text into one. A layout that
/// is not valid is refused with a <see cref="LayoutException"/>, never guessed at.
/// </summary>
public static class LayoutLoader
{
    /// <summary>
    /// Parses and validates a TOML layout document: every key optional, starting from the
    /// <c>numbered</c> preset. <paramref name="source"/> only names the text in error messages.
    /// </summary>
    /// <exception cref="LayoutException">The text is not valid TOML, or not a valid layout.</exception>
    public static Layout FromToml(string toml, string source) => FromDict(LayoutToml.Parse(toml, source), source);

    /// <summary><paramref name="spec"/> is a preset name or a path to a TOML layout file.</summary>
    /// <exception cref="LayoutException"><paramref name="spec"/> is neither, or the file is not a valid layout.</exception>
    public static Layout Load(string spec)
    {
        if (Layout.TryPreset(spec, out var preset))
        {
            return preset;
        }
        if (!File.Exists(spec))
        {
            throw new LayoutException($"layout \"{spec}\" is neither a preset ({Layout.PresetNames}) nor an existing file");
        }
        return FromToml(ReadText(spec), spec);
    }

    /// <summary>The layout recorded in an existing tree, or null if the tree has no manifest.</summary>
    /// <exception cref="LayoutException">The manifest exists but is not a layout this fb-dump reads.</exception>
    public static Layout? LoadManifest(string treeDir)
    {
        var manifest = Path.Combine(treeDir, Layout.ManifestName);
        return File.Exists(manifest) ? FromToml(ReadText(manifest), manifest) : null;
    }

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    // A file is read as UTF-8: a leading byte-order mark is dropped, "\r\n" and a lone "\r" both arrive
    // as "\n" (text mode), and anything that is not valid UTF-8 is a refusal. Only the file readers
    // translate newlines; handed a lone "\r" itself, the parser refuses it.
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

    // ---- validation ----
    // `data` is the parsed document: tables are dictionaries in document order, scalars are string /
    // long / double / bool (date-times keep the reader's own type). TOML has no null.

    private static readonly HashSet<string> AllowedKeys = new() { "version", "base", "file", "database", "dirs", "files" };

    private static Layout FromDict(IDictionary<string, object> data, string source)
    {
        var unknown = data.Keys.Where(key => !AllowedKeys.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new LayoutException($"{source}: unknown keys: {string.Join(", ", unknown)}");
        }

        // The version the document names, or the current one; it has to be the integer 1. A manifest
        // from another version is refused, never guessed at.
        var version = data.TryGetValue("version", out var declared) ? declared : (long)Layout.LayoutVersion;
        if (version is not long number || number != Layout.LayoutVersion)
        {
            throw new LayoutException(
                $"{source}: layout version must be the integer {Layout.LayoutVersion.ToString(CultureInfo.InvariantCulture)}, not {Describe(version)}");
        }

        var baseValue = data.TryGetValue("base", out var b) ? b : Layout.DefaultPreset;
        if (baseValue is not string baseName || !Layout.TryPreset(baseName, out var baseLayout))
        {
            throw new LayoutException($"{source}: unknown base preset {Describe(baseValue)}; choose from {Layout.PresetNames}");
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
            for (var i = 0; i < Layout.CategoryKeys.Length; i++)
            {
                dirs[(CategoryKey)i] = NormalizeDir(dirs[(CategoryKey)i], $"{source}: dirs.{Layout.CategoryKeys[i]}");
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
            CheckTemplate(value, $"{source}: files.{Layout.CategoryKeys[(int)key]}");
        }
        if (database is not string databaseFile || databaseFile.Length == 0 || Unsafe(databaseFile)
            || databaseFile.Contains('/') || databaseFile.Contains('\\') || databaseFile.Trim('.', ' ') != databaseFile)
        {
            throw new LayoutException($"{source}: database must be a plain file name without {UnsafeList}");
        }
        return new Layout(dirs, fileTemplate, files.Count == 0 ? null : files, databaseFile);
    }

    // The [dirs] / [files] table must map known category keys to strings.
    private static List<KeyValuePair<CategoryKey, string>> StrTable(object? value, string where)
    {
        if (value is not IDictionary<string, object> table)
        {
            throw new LayoutException($"{where} must be a table");
        }
        var entries = new List<KeyValuePair<CategoryKey, string>>(table.Count);
        foreach (var (key, item) in table)
        {
            var index = Array.IndexOf(Layout.CategoryKeys, key);
            if (index < 0)
            {
                throw new LayoutException($"{where}: unknown category \"{key}\"; known: {string.Join(", ", Layout.CategoryKeys)}");
            }
            if (item is not string text)
            {
                throw new LayoutException($"{where}: {key} must be a string");
            }
            entries.Add(new((CategoryKey)index, text));
        }
        return entries;
    }

    // A name must not carry what Windows rejects, nor control characters.
    private static bool Unsafe(string text) => text.Any(c => c < ' ' || UnsafeNoSeparator.Contains(c));

    // Separators become "/", "." and empty parts drop; the result stays inside the tree.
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

    // A file-name template takes the bare {name} and {type} placeholders and nothing else that could
    // leave the directory. Returns the template once it passes.
    private static string CheckTemplate(object? template, string where)
    {
        if (template is not string text || text.Length == 0)
        {
            throw new LayoutException($"{where} must be a non-empty string");
        }

        // Doubled braces are literal braces, so braces alone are safe; everything outside the fields is
        // the literal.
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
                decorated |= end > specStart; // an empty spec does not count as one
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

    // The same set without the two separators, which callers check where they belong: in a directory
    // they are the nesting syntax, in a template or a file name they are refused outright.
    private static readonly string UnsafeNoSeparator = new(Layout.UnsafeChars.Where(c => c is not ('/' or '\\')).ToArray());

    // How the messages spell the set.
    private const string UnsafeList = ": * ? \" < > |";

    // A value as a message names it: a string in double quotes, numbers and booleans as written, a
    // container or a date by what it is.
    private static string Describe(object? value) => value switch
    {
        string text => $"\"{text}\"",
        bool flag => flag ? "true" : "false",
        long number => number.ToString(CultureInfo.InvariantCulture),
        double number => PlainNumber(number),
        TomlTable => "a table",
        TomlArray => "an array",
        TomlTableArray => "an array of tables",
        TomlDateTime => "a date or time",
        _ => value?.ToString() ?? "null",
    };

    private static string PlainNumber(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        // 1.0 prints as "1"; it must not read as the integer.
        return text.IndexOfAny(['.', 'E', 'e', 'N', 'n', 'I', 'i']) < 0 ? text + ".0" : text;
    }

}
