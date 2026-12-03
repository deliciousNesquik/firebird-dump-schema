using System.Globalization;
using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// One row of a catalog query, complete: the values the result set carried, by column name. The
/// accessors return null for a NULL and refuse a column the query did not select — a missing column
/// is a mistake in the query, not a value. <see cref="Text"/> is where the catalog's text is decided:
/// raw BLOB bytes are decoded strictly in the connection's character set, so bytes that are not text in
/// it raise <see cref="CatalogCharsetException"/> instead of becoming replacement characters.
/// </summary>
public sealed class CatalogRow
{
    readonly string charset;
    readonly Encoding strict;
    readonly IReadOnlyDictionary<string, object?> values;

    /// <param name="charset">The connection's character set, as <see cref="Settings.Charset"/> names it — for messages.</param>
    /// <param name="strict">Its encoding, refusing what it cannot decode.</param>
    /// <param name="values">Column name → value; null is a NULL.</param>
    internal CatalogRow(string charset, Encoding strict, IReadOnlyDictionary<string, object?> values)
    {
        this.charset = charset;
        this.strict = strict;
        this.values = values;
    }

    /// <param name="cells">Column name → value, in query order; null is a NULL.</param>
    internal CatalogRow(string charset, Encoding strict, params (string Column, object? Value)[] cells)
        : this(charset, strict, cells.ToDictionary(cell => cell.Column, cell => cell.Value, StringComparer.OrdinalIgnoreCase))
    {
    }

    /// <summary>
    /// Whether the query selected the column at all. A NULL is a selected column: the accessors' null
    /// says that; this says whether there is a column to ask about.
    /// </summary>
    public bool Has(string column) => values.ContainsKey(column);

    /// <summary>
    /// The text of a column: a string the provider decoded as it is, raw BLOB bytes decoded strictly
    /// in the connection's character set; null for a NULL.
    /// </summary>
    /// <exception cref="CatalogCharsetException">The bytes are not text in the connection's character set.</exception>
    /// <exception cref="InvalidOperationException">The column is neither text nor a BLOB.</exception>
    /// <exception cref="ArgumentException">The query did not select the column.</exception>
    public string? Text(string column)
    {
        var value = Get(column);
        return value switch
        {
            null => null,
            string text => text,
            byte[] bytes => Decode(column, bytes),
            _ => throw new InvalidOperationException($"column {Layout.Quote(column)} is {value.GetType().Name}, not text"),
        };
    }

    string Decode(string column, byte[] bytes)
    {
        try
        {
            return strict.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new CatalogCharsetException(charset, column, ex);
        }
    }

    /// <exception cref="ArgumentException">The query did not select the column.</exception>
    public short? Short(string column) => Get(column) is { } value ? Convert.ToInt16(value, CultureInfo.InvariantCulture) : null;

    /// <exception cref="ArgumentException">The query did not select the column.</exception>
    public int? Int(string column) => Get(column) is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : null;

    /// <exception cref="ArgumentException">The query did not select the column.</exception>
    public long? Long(string column) => Get(column) is { } value ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;

    /// <summary>The raw bytes of a BLOB column; null for a NULL.</summary>
    /// <exception cref="InvalidOperationException">The column is not a BLOB.</exception>
    /// <exception cref="ArgumentException">The query did not select the column.</exception>
    public byte[]? Bytes(string column) => Get(column) switch
    {
        null => null,
        byte[] bytes => bytes,
        var value => throw new InvalidOperationException($"column {Layout.Quote(column)} is {value.GetType().Name}, not bytes"),
    };

    object? Get(string column) => values.TryGetValue(column, out var value)
        ? value
        : throw new ArgumentException(
            $"no column {Layout.Quote(column)} in the row; it has {string.Join(", ", values.Keys.OrderBy(name => name, StringComparer.Ordinal))}");
}

/// <summary>
/// A text value of the catalog is not text in the connection's character set: raw bytes that do not
/// decode. The trigger of the fallback character set — a collection that raises it is re-read through
/// a second connection (<c>--fallback-charset</c>).
/// </summary>
public sealed class CatalogCharsetException : Exception
{
    internal CatalogCharsetException(string charset, string column, DecoderFallbackException inner)
        : base($"column {Layout.Quote(column)} is not {charset} text: {inner.Message}", inner)
    {
        Column = column;
    }

    /// <summary>The column the value came from, as the query names it.</summary>
    public string Column { get; }
}
