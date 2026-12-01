namespace FbDump;

/// <summary>
/// <c>--list</c>'s data, before the CLI prints it (Phase 4 wires the printing): every object the dump
/// writes, as its category's canonical snake_case key (<see cref="Layout.CategoryKeys"/>) and its name —
/// the walk's order (<see cref="Categories.Of"/>), categories canonical and names ordinal, which is the
/// order <c>--list</c> prints.
/// </summary>
public static class ListCommand
{
    /// <summary>Every listable object of the snapshot, as its type key and its name.</summary>
    public static IReadOnlyList<(string Type, string Name)> Objects(CatalogSnapshot snapshot)
    {
        var pairs = new List<(string Type, string Name)>();
        foreach (var entry in Categories.Of(snapshot))
        {
            pairs.Add((Layout.CategoryKeys[(int)entry.Key], entry.Name));
        }
        return pairs;
    }
}
