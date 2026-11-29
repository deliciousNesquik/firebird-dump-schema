namespace FbDump;

/// <summary>
/// How a string literal is spelled in a statement — a comment, an exception message, an entry point, a
/// collation's attributes.
/// </summary>
internal static class Literal
{
    /// <summary>
    /// The text in single quotes with a quote inside doubled — the only escaping. A line break and a
    /// double hyphen stay as they are: inside the literal they are the text's own characters.
    /// </summary>
    public static string Quote(string text) => "'" + text.Replace("'", "''") + "'";
}
