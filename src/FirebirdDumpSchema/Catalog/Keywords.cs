namespace FirebirdDumpSchema;

/// <summary>
/// Whether an identifier is a keyword of Firebird: the lexicon of the 3.0, 4.0 and 5.0 engines, as data
/// (<see cref="KeywordData"/>). The DDL layers ask this before they write a plain name bare — a keyword
/// must be quoted — so the answer is the same on every server version. The full lexicon is used
/// deliberately, not the reserved words alone: quoting a non-reserved keyword is valid SQL, and it keeps
/// a name's spelling the same on every engine, present and future.
/// </summary>
public static class Keywords
{
    static readonly string[] words = Read();
    // The same words for a caller, who cannot change one: the wrapper, never the array the lookup reads.
    static readonly IReadOnlyList<string> all = Array.AsReadOnly(words);

    /// <summary>How many words the lexicon has.</summary>
    public static int Count => words.Length;

    /// <summary>Every word, sorted ordinally, read-only.</summary>
    public static IReadOnlyList<string> All => all;

    /// <summary>
    /// Whether <paramref name="identifier"/> is a keyword: compared ordinally, ignoring case — an
    /// unquoted identifier folds to upper case, so <c>user</c> is the reserved <c>USER</c> as well.
    /// </summary>
    public static bool IsKeyword(string identifier) =>
        Array.BinarySearch(words, identifier, StringComparer.OrdinalIgnoreCase) >= 0;

    // One word per line of the data, in its order: the file is sorted ordinally, which the binary search
    // relies on, and KeywordsTests check.
    static string[] Read() =>
        KeywordData.Words.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
