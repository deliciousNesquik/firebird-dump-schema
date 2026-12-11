namespace FirebirdDumpSchema;

/// <summary>
/// <c>--list</c>'s data, before the CLI prints it (Phase 4 wires the printing): every object the dump
/// writes, as its category's canonical snake_case key (<see cref="Layout.CategoryKeys"/>) and its name —
/// the walk's order (<see cref="Categories.Of"/>), categories canonical and names ordinal, which is the
/// order <c>--list</c> prints. A type narrows the listing to that one category, its key as <c>--type</c>
/// parsed it.
/// </summary>
public static class ListCommand
{
    /// <summary>
    /// Every listable object of the snapshot, as its type key and its name; one category when
    /// <paramref name="type"/> is given, and only what the patterns keep — the listing is the dry run
    /// of the dump: the same selection, the same order.
    /// </summary>
    public static IReadOnlyList<(string Type, string Name)> Objects(CatalogSnapshot snapshot, CategoryKey? type = null, Filters? filters = null)
    {
        var entries = Categories.Of(snapshot);
        if (type is { } wanted)
        {
            entries = entries.Where(entry => entry.Key == wanted).ToList();
        }
        if (filters is { } active)
        {
            entries = active.Apply(entries).Kept;
        }
        var pairs = new List<(string Type, string Name)>();
        foreach (var entry in entries)
        {
            pairs.Add((Layout.CategoryKeys[(int)entry.Key], entry.Name));
        }
        return pairs;
    }
}
