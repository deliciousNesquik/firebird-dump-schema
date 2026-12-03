using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Catalog rows built by hand — what a collection's query hands its mapper — so a mapping rule is
/// pinned without a connection: a row is its column names and values, a CHAR column the padded string
/// the provider returns, a BLOB its raw bytes.
/// </summary>
internal static class CatalogRows
{
    /// <summary>UTF-8 refusing what it cannot decode: what a connection with the default charset reads text with.</summary>
    public static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    /// <summary>A row of a query run on a UTF8 connection: the cells in query order, null for a NULL.</summary>
    public static CatalogRow Row(params (string Column, object? Value)[] cells) => new("UTF8", Utf8, cells);

    /// <summary>The raw bytes of a text BLOB holding <paramref name="text"/>.</summary>
    public static byte[] Blob(string text) => Utf8.GetBytes(text);

    /// <summary>A CHAR column's value: the text padded with blanks to the column's length.</summary>
    public static string Char(string text, int length = 31) => text.PadRight(length);

    /// <summary>
    /// A row of <c>RDB$FIELD_DIMENSIONS</c> as its query hands it over: a field's name in
    /// <c>RDB$FIELDS</c>, a dimension — counted from 0, live — and its lower and upper bound (INTEGER).
    /// </summary>
    public static CatalogRow Dimension(string field, int dimension, int lower, int upper) =>
        Row(("RDB$FIELD_NAME", Char(field)), ("RDB$DIMENSION", (short)dimension), ("RDB$LOWER_BOUND", lower), ("RDB$UPPER_BOUND", upper));
}
