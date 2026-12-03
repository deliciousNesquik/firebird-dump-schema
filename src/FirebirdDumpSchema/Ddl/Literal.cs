namespace FirebirdDumpSchema;

/// <summary>
/// How a string literal is spelled in a statement — a comment, an exception message, an entry point, a
/// collation's attributes.
/// </summary>
internal static class Literal
{
    /// <summary>
    /// The text in single quotes with a quote inside doubled — the only escaping — and its line breaks
    /// made LF (<see cref="Source.LineFeeds"/>): no <c>\r</c> is written. A CRLF in a script is read by
    /// isql as one LF before the engine sees the literal, so LF is what an applied script stores for
    /// either spelling; a lone CR would be stored as a CR, and is the one the rule normalizes.
    /// </summary>
    public static string Quote(string text) => "'" + Source.LineFeeds(text).Replace("'", "''") + "'";
}
