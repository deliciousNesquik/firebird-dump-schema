using System.Globalization;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace FirebirdDumpSchema;

/// <summary>
/// The values of the optional per-project config file, `fb-dump.toml`: connection defaults where the
/// environment is too session-global and the flags are too long. Every member is null when the key
/// was not in the file — the file never overrides the flags or the environment, it only fills what
/// they leave. The password has no member: a file that is meant to be committed cannot carry one.
/// </summary>
/// <param name="Database">The database to dump: a file path, a host:alias or a host/port:alias.</param>
/// <param name="User">The user to connect as, or null.</param>
/// <param name="Role">The SQL role to assume, or null.</param>
/// <param name="Charset">The character set of the dump files; <see cref="Config"/> normalizes it.</param>
/// <param name="FallbackCharset">A second character set for mixed-encoding metadata, or null.</param>
/// <param name="Isolation">The transaction isolation of the catalog read; <see cref="Config"/> validates it.</param>
/// <param name="Layout">A layout preset name, or a path to a TOML layout file — relative paths resolved against the config file's own directory at load time.</param>
public sealed record FileConfig(
    string? Database,
    string? User,
    string? Role,
    string? Charset,
    string? FallbackCharset,
    string? Isolation,
    string? Layout)
{
    /// <summary>Whether any key was given at all: the file's presence alone changes nothing.</summary>
    public bool Active => Database is not null || User is not null || Role is not null
        || Charset is not null || FallbackCharset is not null || Isolation is not null || Layout is not null;
}

/// <summary>
/// The optional per-project config file, `fb-dump.toml`: found by walking up from the current
/// directory the way git finds its repository, or named by `--config` — where a missing file is an
/// error, never a silent fallback. The file is read strictly: valid TOML first (the parser's verdict
/// with the line and the column), then every key known and every value a string, the password key
/// refused with the pointer to `ISC_PASSWORD` — a file that is meant to be committed cannot carry
/// one. What it holds fills the gaps the flags and the environment leave; nothing more.
/// </summary>
public static class ConfigFile
{
    public const string FileName = "fb-dump.toml";

    /// <summary>The config file of the current directory's project, or null when there is none.</summary>
    public static string? Locate() => Locate(Directory.GetCurrentDirectory());

    /// <summary>
    /// Walks up from <paramref name="start"/> looking for the config file — the walk stops at the
    /// file system's root — and returns its path, or null when no directory on the way has one.
    /// </summary>
    public static string? Locate(string start)
    {
        var dir = start;
        while (true)
        {
            var candidate = Path.Combine(dir, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            var parent = Directory.GetParent(dir);
            if (parent is null)
            {
                return null;
            }
            dir = parent.FullName;
        }
    }

    /// <summary>
    /// Reads and validates the config file at <paramref name="path"/>: valid TOML, every key known,
    /// every value a string. A relative <c>layout</c> that is not a preset name resolves against the
    /// config file's own directory.
    /// </summary>
    /// <exception cref="ConfigException">
    /// The file does not exist, is not valid TOML, carries an unknown key or the password key, a
    /// value that is not a string, or a layout this fb-dump cannot read.
    /// </exception>
    public static FileConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ConfigException($"the config file {Layout.Quote(path)} does not exist");
        }
        return FromToml(ReadText(path), path);
    }

    internal static FileConfig FromToml(string toml, string source)
    {
        IDictionary<string, object> document;
        try
        {
            document = LayoutToml.Parse(toml, source);
        }
        catch (LayoutException ex)
        {
            throw new ConfigException(ex.Message);
        }

        // The password key is its own refusal, before the unknown-key list: it is the one key a user
        // might reasonably try, and the answer is not "unknown" but "wrong file for it".
        if (document.ContainsKey("password"))
        {
            throw new ConfigException($"{source}: the password has no config key — it cannot live in a "
                + "file that is meant to be committed; set ISC_PASSWORD, or answer the prompt");
        }
        var unknown = document.Keys.Where(key => !Keys.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new ConfigException($"{source}: unknown keys: {string.Join(", ", unknown.Select(Layout.Quote))}");
        }

        string? Text(string key)
        {
            if (!document.TryGetValue(key, out var value))
            {
                return null;
            }
            if (value is not string text)
            {
                throw new ConfigException($"{source}: {key} must be a string, not {Describe(value)}");
            }
            return text;
        }

        var layout = Text("layout");
        if (layout is { } spec && !Layout.TryPreset(spec, out _) && !Path.IsPathRooted(spec))
        {
            var beside = Path.Combine(Path.GetDirectoryName(source) ?? "", spec);
            if (File.Exists(beside))
            {
                // A relative path in the file belongs to the file's directory: the config travels
                // with the project, and so does the layout it names.
                layout = beside;
            }
        }
        return new FileConfig(Text("database"), Text("user"), Text("role"), Text("charset"),
            Text("fallback-charset"), Text("isolation"), layout);
    }

    /// <summary>The seven keys the file takes; anything else is an unknown key.</summary>
    internal static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    { "database", "user", "role", "charset", "fallback-charset", "isolation", "layout" };

    // A file is read as UTF-8: a leading byte-order mark is dropped, "\r\n" and a lone "\r" both
    // arrive as "\n", and anything that is not valid UTF-8 is a refusal — the same reader the layout
    // loader uses, for the same reason.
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
            throw new ConfigException($"{path}: not valid UTF-8: {CatalogText.OneLine(ex.Message)}");
        }
    }

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    // A value as a message names it: a string as a quoted TOML string — quotes, backslashes and
    // control characters escaped; numbers and booleans as written; a container or a date by what it is.
    private static string Describe(object? value) => value switch
    {
        string text => Layout.Quote(text),
        bool flag => flag ? "true" : "false",
        long number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        double number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        TomlTable => "a table",
        TomlArray => "an array",
        TomlTableArray => "an array of tables",
        TomlDateTime => "a date or time",
        _ => value?.ToString() ?? "null",
    };
}
