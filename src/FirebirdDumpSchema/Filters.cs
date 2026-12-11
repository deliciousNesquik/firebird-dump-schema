using System.Text.RegularExpressions;

namespace FirebirdDumpSchema;

/// <summary>
/// The <c>--include</c>/<c>--exclude</c> patterns over the objects of the walk. An object is selected
/// when no include is given — or one matches it — and no exclude matches it: exclude always wins, and
/// the order the flags came in never matters. A pattern is a shell glob over the whole name, folded in
/// the invariant culture the way NAMEs fold: <c>*</c> is any run of characters, <c>?</c> one,
/// <c>[a-z]</c>/<c>[!a-z]</c> one inside or outside the set, <c>[*]</c> a literal star, everything else
/// literal. A pattern whose text before the first <c>/</c> is a value <c>--type</c> accepts scopes
/// itself to that category; anywhere else a slash is part of the name. The patterns translate to
/// anchored, culture-invariant, singleline, non-backtracking regular expressions — the last because a
/// glob of many stars must stay fast against hostile names. A pattern that matches nothing is warned
/// about once: silence would hide the typo that quietly leaves junk in the dump.
/// </summary>
/// <param name="Include">The compiled include patterns, in the order given.</param>
/// <param name="Exclude">The compiled exclude patterns, in the order given.</param>
public sealed record Filters(IReadOnlyList<Filters.Pattern> Include, IReadOnlyList<Filters.Pattern> Exclude)
{
    /// <summary>Whether any pattern is on the command line at all.</summary>
    public bool Active => Include.Count > 0 || Exclude.Count > 0;

    /// <summary>
    /// The patterns of the command line, compiled. An empty or blank pattern, an unclosed or empty
    /// character class and a reversed range are usage errors — refused before anything connects.
    /// </summary>
    public static Filters From(IReadOnlyList<string> include, IReadOnlyList<string> exclude) =>
        new(include.Select(Compile).ToList(), exclude.Select(Compile).ToList());

    /// <summary>
    /// The walk's entries the type and the patterns select: the type narrows the categories first,
    /// then the patterns have their say — exclude first, include second. Every pattern is tested
    /// against every entry of its run, and one that matches nothing is warned about once. What came
    /// back is the walk's own order, never re-sorted.
    /// </summary>
    public (IReadOnlyList<Categories.Entry> Kept, IReadOnlyList<Categories.Entry> Dropped, int Total) Select(
        CatalogSnapshot snapshot, CategoryKey? type)
    {
        var all = Categories.Of(snapshot);
        var typed = type is { } wanted ? all.Where(entry => entry.Key == wanted).ToList() : all.ToList();
        var (kept, droppedByPatterns) = Apply(typed);
        // Everything of the snapshot that did not stay: the type-narrowed entries alongside the
        // pattern-dropped ones — both are the selection's deliberate leave-behinds.
        var keptKeys = kept.Select(entry => (entry.Key, entry.Name)).ToHashSet();
        var dropped = all.Where(entry => !keptKeys.Contains((entry.Key, entry.Name))).ToList();
        return (kept, dropped, all.Count);
    }

    /// <summary>
    /// Splits the entries into kept and dropped by the rules above, and warns about the patterns that
    /// matched nothing — include side first, then exclude.
    /// </summary>
    public (IReadOnlyList<Categories.Entry> Kept, IReadOnlyList<Categories.Entry> Dropped) Apply(
        IReadOnlyList<Categories.Entry> entries)
    {
        var includeHits = new int[Include.Count];
        var excludeHits = new int[Exclude.Count];
        var kept = new List<Categories.Entry>();
        var dropped = new List<Categories.Entry>();
        foreach (var entry in entries)
        {
            if (Matched(Exclude, entry, excludeHits))
            {
                dropped.Add(entry);
                continue;
            }
            if (Include.Count > 0 && !Matched(Include, entry, includeHits))
            {
                dropped.Add(entry);
                continue;
            }
            kept.Add(entry);
        }
        for (var i = 0; i < Include.Count; i++)
        {
            if (includeHits[i] == 0)
            {
                Log.Warning($"--include {Layout.Quote(Include[i].Source)} matched no object");
            }
        }
        for (var i = 0; i < Exclude.Count; i++)
        {
            if (excludeHits[i] == 0)
            {
                Log.Warning($"--exclude {Layout.Quote(Exclude[i].Source)} matched no object");
            }
        }
        return (kept, dropped);

        // Whether any of the side's patterns matches the entry, counting the hits per pattern.
        static bool Matched(IReadOnlyList<Pattern> patterns, Categories.Entry entry, int[] hits)
        {
            var any = false;
            for (var i = 0; i < patterns.Count; i++)
            {
                if (patterns[i].Matches(entry.Key, entry.Name))
                {
                    hits[i]++;
                    any = true;
                }
            }
            return any;
        }
    }

    /// <summary>One compiled pattern: its spelling as given, its optional category scope, its regex.</summary>
    /// <param name="Source">The pattern as it was given, before the type prefix was split off.</param>
    /// <param name="Scope">The category the <c>type/</c> prefix scoped the pattern to, or null.</param>
    public sealed record Pattern(string Source, CategoryKey? Scope, Regex Regex)
    {
        internal bool Matches(CategoryKey key, string name) =>
            (Scope is null || Scope == key) && Regex.IsMatch(name);
    }

    /// <summary>
    /// Compiles one command-line pattern: the type prefix split off — a value <c>--type</c> accepts
    /// before the first slash — and the rest translated from the glob to a regex. An empty or blank
    /// pattern is a usage error here, not a silent full dump.
    /// </summary>
    internal static Pattern Compile(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new UsageException($"--include/--exclude expects a pattern, not {Layout.Quote(source)}");
        }
        var slash = source.IndexOf('/');
        CategoryKey? scope = null;
        var glob = source;
        if (slash > 0 && CategoryAliases.TryParse(source[..slash], out var scoped))
        {
            scope = scoped;
            glob = source[(slash + 1)..];
        }
        return new Pattern(source, scope, CompileGlob(glob, source));
    }

    // The glob as a regex: '*' any run, '?' one, [a-z]/[!a-z] a class, '[*]' a literal star, the rest
    // literal. An unclosed or empty class and a reversed range are usage errors; a class that the
    // regex engine refuses (an escape it cannot take) becomes one too, carrying the engine's words.
    static Regex CompileGlob(string glob, string source)
    {
        var sb = new System.Text.StringBuilder("^");
        var i = 0;
        while (i < glob.Length)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                    sb.Append(".*");
                    i++;
                    break;
                case '?':
                    sb.Append('.');
                    i++;
                    break;
                case '[':
                    {
                        var close = glob.IndexOf(']', i + 1);
                        if (close < 0)
                        {
                            throw new UsageException($"unclosed character class in {Layout.Quote(source)}");
                        }
                        var body = glob[(i + 1)..close];
                        if (body.Length == 0)
                        {
                            throw new UsageException($"empty character class in {Layout.Quote(source)}");
                        }
                        if (body[0] == '!')
                        {
                            body = "^" + body[1..];
                        }
                        sb.Append('[').Append(body).Append(']');
                        i = close + 1;
                        break;
                    }
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    i++;
                    break;
            }
        }
        sb.Append('$');
        try
        {
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                | RegexOptions.Singleline | RegexOptions.NonBacktracking);
        }
        catch (ArgumentException ex)
        {
            throw new UsageException($"bad pattern {Layout.Quote(source)}: {CatalogText.OneLine(ex.Message)}");
        }
    }
}
