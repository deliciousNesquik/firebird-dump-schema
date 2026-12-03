using System.Globalization;
using System.Text.RegularExpressions;

namespace FirebirdDumpSchema;

/// <summary>
/// How the catalog's text is read, and the two catalog clauses that are stored with a defect the Python
/// tool's library passed on — both patched in its <c>db.py</c>, ported here rule for rule.
/// <list type="bullet">
/// <item>Names are CHAR columns, padded with blanks to their length: the padding comes off, nothing else
/// does — a blank before or inside a quoted name is the name's. Sources, descriptions and messages are
/// BLOBs or VARCHARs and never padded: they are taken as stored.</item>
/// <item><c>RDB$SYSTEM_FLAG</c> is NULL in a database that started life on InterBase: NULL is a user
/// object, and so is 0; anything positive is the engine's.</item>
/// <item><c>RDB$DEFAULT_SOURCE</c> carries the clause as the parser saw it — <c>DEFAULT 5</c>, <c>=1</c>,
/// <c>= 'x'</c> — keyword and all. The keyword is cut, whatever its case and spacing; what is left,
/// trimmed, is the default; nothing left is no default.</item>
/// <item><c>RDB$COMPUTED_SOURCE</c> may carry a closing parenthesis that belongs to nothing (seen in
/// production as <c>(iif(...))\r\n)</c>). When the text has a parenthesis that closes more than was
/// opened and nothing but parentheses and blanks follow it, they are dropped with a warning; when
/// anything else follows, the expression is kept as stored, with a warning. Parentheses inside string
/// literals, quoted names and comments do not count.</item>
/// <item>A server message is one line of a diagnostic, whatever line breaks the provider joined its parts
/// with (<see cref="OneLine"/>): the one fold every warning about a failed read goes through.</item>
/// </list>
/// </summary>
internal static partial class CatalogText
{
    /// <summary>
    /// The text of a NOT NULL CHAR column without its padding. A NULL here is a broken catalog, not an
    /// empty name, and fails as one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The column is NULL.</exception>
    public static string Name(CatalogRow row, string column) =>
        Optional(row, column) ?? throw new InvalidOperationException($"column {column} of the catalog is NULL");

    /// <summary>The text of a nullable CHAR column without its padding; null when the column is.</summary>
    public static string? Optional(CatalogRow row, string column) => row.Text(column)?.TrimEnd(' ');

    /// <summary>The text of a BLOB or VARCHAR column exactly as stored; null when the column is NULL.</summary>
    public static string? Source(CatalogRow row, string column) => row.Text(column);

    /// <summary><c>RDB$SYSTEM_FLAG</c>: a user object's is 0 — or NULL, in a database born on InterBase.</summary>
    public static bool IsSystem(int? systemFlag) => systemFlag is > 0;

    /// <summary>
    /// A failure's message on one line: the provider joins the messages of one server answer with a line
    /// break, and a diagnostic is a <c>[TAG] message</c> line. The line breaks become single blanks.
    /// </summary>
    public static string OneLine(string message) =>
        string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    // The clause's leading keyword, whatever its case, the blanks around it and the sign used.
    [GeneratedRegex(@"\A\s*(?:=|DEFAULT\b)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex DefaultClause();

    /// <summary><c>RDB$DEFAULT_SOURCE</c> without its leading <c>=</c> or <c>DEFAULT</c>; null for none.</summary>
    public static string? Default(string? source) =>
        string.IsNullOrEmpty(source) ? null : DefaultClause().Replace(source, "", count: 1).Trim() is { Length: > 0 } value ? value : null;

    /// <summary>
    /// <c>RDB$COMPUTED_SOURCE</c> without a stray trailing parenthesis; null for none. <paramref name="name"/>
    /// names the expression's owner in the warnings.
    /// </summary>
    public static string? Computed(string? source, string name)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source;
        }
        if (FirstUnbalancedClosing(source) is not int cut)
        {
            return source;
        }
        if (source[cut..].AsSpan().IndexOfAnyExcept(") \t\r\n") >= 0)
        {
            Log.Warning($"computed expression of {name} has unbalanced parentheses and was dumped as stored; the result may not be applicable");
            return source;
        }
        Log.Warning(string.Create(CultureInfo.InvariantCulture,
            $"computed expression of {name} carries {source.Length - cut} stray character(s) after its last balanced parenthesis; they were dropped"));
        return source[..cut].TrimEnd();
    }

    // Where the first parenthesis that closes more than was opened starts, or null: everything in a
    // string literal, a quoted name or a comment is skipped, with a doubled quote inside one as an escape.
    static int? FirstUnbalancedClosing(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length;)
        {
            var ch = text[i];
            if (ch is '\'' or '"')
            {
                i = SkipQuoted(text, i);
                continue;
            }
            if (text.AsSpan(i).StartsWith("--"))
            {
                var newline = text.IndexOf('\n', i);
                i = newline < 0 ? text.Length : newline + 1;
                continue;
            }
            if (text.AsSpan(i).StartsWith("/*"))
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
                continue;
            }
            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                if (depth == 0)
                {
                    return i;
                }
                depth--;
            }
            i++;
        }
        return null;
    }

    // The position just past the literal or quoted name starting at <paramref name="start"/>.
    static int SkipQuoted(string text, int start)
    {
        var quote = text[start];
        var i = start + 1;
        while (i < text.Length)
        {
            if (text[i] == quote)
            {
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return text.Length;
    }
}
