namespace FirebirdDumpSchema;

/// <summary>
/// The columns the server's system tables have — the catalog's description of itself
/// (<see cref="Queries.CatalogColumns"/>). It is how the reader tells a Firebird 3 server from a
/// Firebird 4 one without asking for a version: a query naming a column runs only where the column is.
/// </summary>
public sealed class CatalogColumns
{
    readonly HashSet<(string Relation, string Column)> columns;

    /// <summary>The rows of <see cref="Queries.CatalogColumns"/>: a system table's name and one of its columns each.</summary>
    public CatalogColumns(IEnumerable<CatalogRow> rows)
    {
        columns = rows.Select(row => (Key(CatalogText.Name(row, "RDB$RELATION_NAME")), Key(CatalogText.Name(row, "RDB$FIELD_NAME")))).ToHashSet();
    }

    /// <summary>
    /// Whether the system table <paramref name="relation"/> has the column <paramref name="column"/> —
    /// both by their catalog names, in any case.
    /// </summary>
    public bool Has(string relation, string column) => columns.Contains((Key(relation), Key(column)));

    static string Key(string name) => name.ToUpperInvariant();
}
