namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The include/exclude patterns: a shell glob over the whole object name, folded in the invariant
/// culture the way NAMEs fold; an optional <c>type/</c> prefix scopes the pattern to one category;
/// exclude wins over include; a pattern that matches nothing is warned about once. The seams of the
/// policy are the compiled patterns themselves, so every test hands in its literals and inspects the
/// matches — no console is involved, and the warnings go through a <see cref="LogScope"/>.
/// </summary>
public class FiltersTests
{
    // Three entries to filter, the walk's shape: a table, a view and a procedure.
    private static IReadOnlyList<Categories.Entry> Entries() =>
    [
        new(CategoryKey.Table, "PAYROLL", _ => []),
        new(CategoryKey.View, "PAYROLL", _ => []),
        new(CategoryKey.Procedure, "TEMP_CALC", _ => []),
    ];

    private static Filters From(params string[] patterns)
    {
        var include = new List<string>();
        var exclude = new List<string>();
        foreach (var pattern in patterns)
        {
            (pattern.StartsWith('!') ? exclude : include).Add(pattern.TrimStart('!'));
        }
        return Filters.From(include, exclude);
    }

    [Fact]
    public void A_star_matches_and_the_case_folds_over_the_whole_name()
    {
        var filters = From("pay*");
        var (kept, _) = filters.Apply(Entries());
        Assert.Equal(["PAYROLL", "PAYROLL"], kept.Select(entry => entry.Name));
    }

    [Fact]
    public void The_pattern_is_anchored_and_the_metacharacters_mean_what_the_shell_says()
    {
        var anchored = From("PAY");           // not a prefix match: the whole name
        Assert.Single(anchored.Apply([new(CategoryKey.Table, "PAY", _ => [])]).Kept);
        Assert.Empty(anchored.Apply(Entries()).Kept);

        var oneChar = From("TEMP?CALC");      // ? is one character
        Assert.Contains(oneChar.Apply(Entries()).Kept, entry => entry.Name == "TEMP_CALC");

        var literalStar = From("PAY[*]");     // [*] is a literal *
        Assert.Contains(literalStar.Apply([new(CategoryKey.Table, "PAY*", _ => [])]).Kept, entry => entry.Name == "PAY*");
        Assert.DoesNotContain(literalStar.Apply([new(CategoryKey.Table, "PAYX", _ => [])]).Kept, entry => entry.Name == "PAYX");

        var negated = From("[!t]*");          // [!...] is the negated class
        Assert.Contains(negated.Apply(Entries()).Kept, entry => entry.Name == "PAYROLL");
        Assert.DoesNotContain(negated.Apply(Entries()).Kept, entry => entry.Name == "TEMP_CALC");
    }

    [Fact]
    public void A_type_scoped_pattern_only_hits_its_category()
    {
        var filters = From("table/PAY*");     // the table PAYROLL, not the view of the same name
        Assert.Equal([CategoryKey.Table], filters.Apply(Entries()).Kept.Select(entry => entry.Key));
    }

    [Fact]
    public void A_slash_outside_a_type_prefix_is_part_of_the_name()
    {
        var filters = From("A/B");
        Assert.Single(filters.Apply([new(CategoryKey.Table, "A/B", _ => [])]).Kept);
    }

    [Fact]
    public void Exclude_wins_over_include()
    {
        var filters = Filters.From(["TMP_*"], ["TMP_KEEP"]);
        var entries = new List<Categories.Entry>
        {
            new(CategoryKey.Table, "TMP_A", _ => []),
            new(CategoryKey.Table, "TMP_KEEP", _ => []),
            new(CategoryKey.Table, "OTHER", _ => []),
        };
        Assert.Equal(["TMP_A"], filters.Apply(entries).Kept.Select(entry => entry.Name));
    }

    [Fact]
    public void Include_without_exclude_is_an_allow_list()
    {
        var filters = From("OTHER");
        Assert.Equal(["OTHER"], filters.Apply(Entries3()).Kept.Select(entry => entry.Name));
    }

    [Fact]
    public void No_pattern_at_all_keeps_everything()
    {
        var filters = Filters.From([], []);
        Assert.Equal(3, filters.Apply(Entries()).Kept.Count);
        Assert.False(filters.Active);
    }

    [Fact]
    public void A_pattern_that_matches_nothing_is_warned_about_once()
    {
        using var log = new LogScope();
        var captured = new StringWriter();
        Log.SetWriter(captured);
        var filters = Filters.From(["PAY*", "NEVER*"], ["RDB$*"]);
        filters.Apply(Entries());
        var warnings = captured.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Contains("[WARNING]")).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("--include \"NEVER*\" matched no object", warnings[0]);
        Assert.Contains("--exclude \"RDB$*\" matched no object", warnings[1]);
    }

    [Fact]
    public void Cyrillic_folds_like_the_names_do()
    {
        var filters = From("договор*");
        Assert.Contains(filters.Apply([new(CategoryKey.Table, "ДОГОВОР_1", _ => [])]).Kept, entry => entry.Name == "ДОГОВОР_1");
    }

    [Fact]
    public void A_pathological_pattern_stays_fast()
    {
        var filters = From("a*a*a*a*a*a*a*a*a*a*b");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        filters.Apply([new(CategoryKey.Table, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", _ => [])]);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"the match took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_pattern_the_syntax_refuses_is_a_usage_error()
    {
        Assert.Throws<UsageException>(() => From("TMP["));       // an unclosed class
        Assert.Throws<UsageException>(() => From("[z-a]"));      // a reversed range
        Assert.Throws<UsageException>(() => Filters.From([""], []));   // empty
        Assert.Throws<UsageException>(() => Filters.From(["   "], [])); // blank
        Assert.Throws<UsageException>(() => Filters.From([], [""]));   // empty on the exclude side too
    }

    private static IReadOnlyList<Categories.Entry> Entries3() =>
    [
        new(CategoryKey.Table, "PAYROLL", _ => []),
        new(CategoryKey.View, "PAYROLL", _ => []),
        new(CategoryKey.Procedure, "OTHER", _ => []),
    ];
}
