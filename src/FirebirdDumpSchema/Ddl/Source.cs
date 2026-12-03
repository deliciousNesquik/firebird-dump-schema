namespace FirebirdDumpSchema;

/// <summary>
/// How a stored source is written in a statement — the body of a routine or a trigger, the text of a
/// package, the select of a view, and the external clause of an external-engine routine: one spelling
/// for every generator, so the line breaks and the leading <c>AS</c> are treated alike everywhere.
/// Nothing in a source is escaped or spelled again: it is SQL text, not a literal.
/// </summary>
internal static class Source
{
    /// <summary>The keyword a stored trigger source begins with, and the one written in front of a body.</summary>
    public const string AsKeyword = "AS";

    /// <summary>
    /// A clause the script writes whole, as the catalog keeps it — a CHECK, a COMPUTED BY, a default's
    /// source, an index's expression or condition: its line breaks made ours (<see cref="LineFeeds"/>),
    /// then trimmed; null where nothing is left. Folded before the trim, so a clause that is breaks and
    /// blanks alone leaves nothing — and no <c>\r</c> reaches the script, whatever editor wrote it.
    /// </summary>
    public static string? Verbatim(string? text)
    {
        var folded = text is null ? null : LineFeeds(text).Trim();
        return folded is { Length: > 0 } verbatim ? verbatim : null;
    }

    /// <summary>
    /// The source as stored — a package's header or body, a view's select: trimmed, its line breaks made
    /// ours (<see cref="LineFeeds"/>); null where nothing is left.
    /// </summary>
    public static string? Stored(string? source)
    {
        var text = source?.Trim();
        return text is { Length: > 0 } stored ? LineFeeds(stored) : null;
    }

    /// <summary>
    /// The body of a PSQL routine or trigger: the source as stored, trimmed, its line breaks made ours,
    /// without one leading <c>AS</c> keyword where it carries one and the blanks after it; null where
    /// nothing is left.
    /// </summary>
    public static string? Body(string? source)
    {
        if (Stored(source) is not { } text)
        {
            return null;
        }
        if (Says(text, AsKeyword))
        {
            text = text[AsKeyword.Length..].TrimStart();
        }
        return text is { Length: > 0 } body ? body : null;
    }

    /// <summary>
    /// The text with its line breaks made ours: a CRLF and a lone CR become LF, and no <c>\r</c> is written
    /// whatever editor the script the engine stored was written in. The breaks belong to the author's
    /// platform, not to the text: made one here, two dumps of one database compare equal at the artifact,
    /// which is where the round-trip is judged — a normalization at the writer would let a CR-sourced dump
    /// and an LF-sourced one differ with nothing to see it.
    /// </summary>
    public static string LineFeeds(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>The external clause: <c>EXTERNAL NAME 'entry'\nENGINE engine</c> — or <c>EXTERNAL ENGINE engine</c> where nothing names an entry point.</summary>
    public static string External(string? entrypoint, string engine) =>
        Named(entrypoint) is { } named
            ? $"EXTERNAL NAME {Literal.Quote(named)}\nENGINE {engine}"
            : $"EXTERNAL ENGINE {engine}";

    /// <summary>The text where it names something — blanks name nothing — trimmed; null otherwise.</summary>
    public static string? Named(string? text) => text?.Trim() is { Length: > 0 } named ? named : null;

    /// <summary>
    /// Whether the text begins with the keyword, whatever its case, at a word boundary — the next
    /// character, where there is one, is no character of a name: the <c>AS</c> of a body ends at its
    /// own letters, and <c>WHEREHOUSE</c> is a column, not a clause.
    /// </summary>
    public static bool Says(string text, string keyword) =>
        text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
        && (text.Length == keyword.Length
            || !(char.IsLetterOrDigit(text[keyword.Length]) || text[keyword.Length] is '_' or '$'));
}
