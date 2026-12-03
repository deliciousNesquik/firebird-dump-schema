using System.Text.RegularExpressions;

namespace FirebirdDumpSchema;

/// <summary>
/// How an identifier is spelled in a statement — the one spelling every layer writes, so the grants, the
/// types and the object definitions never differ about a name.
/// </summary>
internal static partial class Ident
{
    // An identifier Firebird takes as it is: a capital letter, then capitals, digits, underscore, dollar.
    // Anchored at the very end — a name that ends in a newline is not plain, and gets quoted.
    [GeneratedRegex(@"\A[A-Z][A-Z0-9_$]*\z")]
    private static partial Regex Plain();

    /// <summary>
    /// An identifier as Firebird needs it in dialect 3: a plain one — <c>[A-Z][A-Z0-9_$]*</c> — as it is,
    /// unless <paramref name="isKeyword"/> says it is a reserved word; anything else in double quotes, a
    /// quote inside doubled. The keyword test is asked about plain names only: a name that needs quotes
    /// is never mistaken for a keyword.
    /// </summary>
    public static string Quote(string name, Func<string, bool>? isKeyword = null) =>
        Plain().IsMatch(name) && !(isKeyword?.Invoke(name) ?? false)
            ? name
            : "\"" + name.Replace("\"", "\"\"") + "\"";
}
