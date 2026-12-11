namespace FirebirdDumpSchema;

/// <summary>
/// A command line, parsed. A null string means the option was not given — or was given an empty
/// value, which counts the same. <see cref="Names"/> are the object names in the order given.
/// <see cref="Help"/> and <see cref="Version"/> are set when the command line asks for the usage text
/// or the version; the parse stops there, so the other members are not meaningful.
/// </summary>
/// <param name="Database">The database to dump: an alias, a path or HOST:ALIAS_OR_PATH.</param>
/// <param name="User">The user to connect as, or null to let the client decide.</param>
/// <param name="Role">The SQL role to connect with, or null.</param>
/// <param name="Charset">The connection character set as given; <see cref="Config"/> normalizes it.</param>
/// <param name="FallbackCharset">
/// A second character set to re-read a collection that does not decode as <paramref name="Charset"/>, or null.
/// </param>
/// <param name="Isolation">One of the offered isolation levels, as given.</param>
/// <param name="ConfigPath">The config file named by <c>--config</c>, or null: the file is then the project's own, found walking up from the current directory — or there is none.</param>
/// <param name="OutDir">The directory the tree is written to; null sends the script to stdout.</param>
/// <param name="Layout">A preset name or a path to a TOML layout file.</param>
/// <param name="PrintLayout">Print the effective layout as TOML instead of dumping.</param>
/// <param name="AllowPartial">Full dump: write the output although some objects could not be dumped.</param>
/// <param name="Force">Write into a directory that would otherwise be refused.</param>
/// <param name="Type">The object type of <see cref="Names"/>, the filter of <see cref="List"/>, or the
/// type a full dump narrows itself to; null for every type.</param>
/// <param name="Include">The include patterns, in the order given; empty when none.</param>
/// <param name="Exclude">The exclude patterns, in the order given; empty when none.</param>
/// <param name="List">Print "type&lt;TAB&gt;name" per object instead of dumping.</param>
/// <param name="Quiet">Errors only.</param>
/// <param name="Verbose">Debug output.</param>
/// <param name="Names">The objects to export; empty for a full dump.</param>
public sealed record Args(
    string? Database,
    string? User,
    string? Role,
    string? Charset,
    string? FallbackCharset,
    string? Isolation,
    string? ConfigPath,
    string? OutDir,
    string? Layout,
    bool PrintLayout,
    bool AllowPartial,
    bool Force,
    string? Type,
    IReadOnlyList<string> Include,
    IReadOnlyList<string> Exclude,
    bool List,
    bool Quiet,
    bool Verbose,
    IReadOnlyList<string> Names)
{
    /// <summary>The command line asked for the usage text (<c>-h</c>, <c>--help</c>).</summary>
    public bool Help { get; init; }

    /// <summary>The command line asked for the version (<c>--version</c>).</summary>
    public bool Version { get; init; }
}

/// <summary>
/// The command line cannot be used as it stands: an option cannot be read — it names none, lacks its
/// value, or was given one it takes none — or the options break a rule of combination. The CLI reports
/// it and exits with the usage code. <see cref="ArgParser"/> throws it for the former,
/// <see cref="ArgValidator"/> for the latter.
/// </summary>
public sealed class UsageException(string message) : Exception(message);
