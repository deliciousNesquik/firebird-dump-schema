namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Parses the committed tree golden (<c>livecheck.tree.txt</c>) into its files, in file order —
/// the one parser every golden test reads through. The tree golden is the writer's listing form:
/// each file opens with a <c>-- ===== path =====</c> header line, the content follows with its
/// trailing newline kept, and <see cref="Writer.Listing"/> over the parsed files gives the golden
/// back byte for byte (the listing test pins it). This replaces the two block-splitting field
/// initializers the tests used to carry — the same walk written twice (the Task 37 rider).
/// </summary>
internal static class GoldenTree
{
    /// <summary>The separator the tree writer puts before every file but the first: a newline,
    /// then the header's <c>-- ===== </c>. Splitting on it consumes each content's trailing
    /// newline except the last file's, which is why the first block keeps the prefix the later
    /// blocks lose and gets it stripped separately.</summary>
    private const string Separator = "\n-- ===== ";

    /// <summary>Every file of the tree golden, in its order — the first entry is DATABASE.sql,
    /// each content keeps its trailing newline.</summary>
    public static (string Path, string Content)[] Parse(string tree)
    {
        return tree
            .Split(Separator, StringSplitOptions.RemoveEmptyEntries)
            .Select((block, index) => index == 0 ? block["-- ===== ".Length..] : block)
            .Select(block =>
            {
                var end = block.IndexOf(" =====\n", StringComparison.Ordinal);
                return (Path: block[..end], Content: block[(end + " =====\n".Length)..]);
            })
            .ToArray();
    }
}
