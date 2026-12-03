using System.Data;
using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// The catalog connection of a run: the attachment, the read-only transaction opened with it, and
/// nothing streaming. <see cref="Fetch"/> runs a query on that one transaction and materializes every
/// row before it returns, so the result is whole whatever happens to the connection afterwards.
/// <see cref="Dispose"/> rolls the transaction back — read-only, there is nothing to keep — and lets
/// the attachment go.
/// </summary>
public sealed class CatalogConnection : IDisposable
{
    readonly IDbConnection connection;
    readonly IDbTransaction transaction;
    // The connection's encoding refusing what it cannot decode: what raw BLOB bytes are read as.
    readonly Encoding strict;
    bool disposed;

    internal CatalogConnection(IDbConnection connection, IDbTransaction transaction, string charset, Encoding encoding)
    {
        this.connection = connection;
        this.transaction = transaction;
        Charset = charset;
        Encoding = encoding;
        strict = CatalogConnectionFactory.Strict(encoding);
    }

    /// <summary>The character set of the attachment, as <see cref="Settings.Charset"/> names it.</summary>
    public string Charset { get; }

    /// <summary>
    /// The encoding of the attachment's character set — what the bytes this connection reads decode with.
    /// </summary>
    public Encoding Encoding { get; }

    /// <summary>
    /// Runs <paramref name="sql"/> on the transaction of the run and returns every row it yields,
    /// complete. Internal: the catalog's SQL is the reader's (<see cref="Queries"/>), and nothing outside
    /// this folder fetches — a consumer of the snapshot reads records. A BLOB column — text or binary — is captured as its raw bytes, before the provider
    /// decodes it: the provider never fails on undecodable bytes, it substitutes, and <see cref="CatalogRow.Text"/>
    /// is where the text of a BLOB is decoded, strictly. Every other column is captured as the provider's
    /// value (a VARCHAR as its string, an INTEGER as an int); a NULL as null. The columns are looked up
    /// by the names the query gives them, without regard to case — ordinal still, never culture-aware.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The connection has been disposed.</exception>
    internal IReadOnlyList<CatalogRow> Fetch(string sql)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        using var reader = command.ExecuteReader();
        var count = reader.FieldCount;
        var names = new string[count];
        var blobs = new bool[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = reader.GetName(i);
            // Two columns of one name would silently overwrite each other; the query has to alias one.
            if (i > 0 && names.Take(i).Contains(names[i], StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"column {Layout.Quote(names[i])} is selected twice; alias one of them");
            }
            // A text BLOB reports the .NET type string like a VARCHAR does; the provider's type name is what
            // tells them apart.
            blobs[i] = reader.GetFieldType(i) == typeof(byte[])
                || reader.GetDataTypeName(i).StartsWith("BLOB", StringComparison.Ordinal);
        }
        var rows = new List<CatalogRow>();
        while (reader.Read())
        {
            var values = new Dictionary<string, object?>(count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < count; i++)
            {
                values[names[i]] = reader.IsDBNull(i) ? null : blobs[i] ? ReadBytes(reader, i) : reader.GetValue(i);
            }
            rows.Add(new CatalogRow(Charset, strict, values));
        }
        return rows;
    }

    // A BLOB's bytes, whole. The reader is asked for the length first, then for the bytes — the ADO.NET way,
    // the same for the provider and for a test double.
    static byte[] ReadBytes(IDataReader reader, int i)
    {
        var length = checked((int)reader.GetBytes(i, 0, null, 0, 0));
        var bytes = new byte[length];
        reader.GetBytes(i, 0, bytes, 0, length);
        return bytes;
    }

    /// <summary>
    /// Ends the run's connection: the transaction is rolled back, then it and the attachment are
    /// disposed. A rollback that fails is not an error — read-only, it has nothing to protect, and the
    /// attachment's disposal releases whatever the server still holds — and neither is a transaction
    /// disposal that fails: it retries the same release. Neither keeps the attachment from being
    /// disposed. Calling this again does nothing.
    /// </summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            transaction.Rollback();
        }
        catch (Exception)
        {
            // Nothing to protect: the disposal below is what ends the transaction.
        }
        finally
        {
            try
            {
                transaction.Dispose();
            }
            catch (Exception)
            {
                // The same release tried once more; a second failure protects nothing either.
            }
            finally
            {
                // Whatever became of the transaction, the attachment is let go of.
                connection.Dispose();
            }
        }
    }
}
