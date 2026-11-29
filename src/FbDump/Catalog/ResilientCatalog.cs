using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FirebirdSql.Data.FirebirdClient;

namespace FbDump;

/// <summary>
/// The catalog of a run with the fallback character set (<c>--fallback-charset</c>). Every collection
/// is read on the primary connection, in the canonical order; one that fails there — text its
/// character set cannot decode, or the server failing the query because it cannot transliterate a
/// character into it — is re-read on a second connection with the fallback character set, and nothing
/// else is read there. The second connection is made for the first failure only — never when nothing
/// fails — and once for the rest of the run. Its rows come from another transaction, at another
/// moment: a warning says so whenever it happens, and <see cref="FallbackCollections"/> says which
/// collections they are. Without a fallback character set a failure is let out as it is. With one that
/// fails as well — its connection cannot be made, or cannot read the collection — the primary's failure
/// is what is let out, after a second warning: the fallback usually fails for the cause the primary did,
/// and its failure says less.
/// </summary>
public sealed class ResilientCatalog : IDisposable
{
    readonly CatalogConnection primary;
    readonly CatalogReader reader;

    // The settings of the fallback connection — the run's, with the fallback character set — or null
    // when there is none, and then nothing is ever re-read.
    readonly Settings? fallbackSettings;

    // The fallback connection and the reader over it, made together for the first collection the
    // primary cannot read.
    (CatalogConnection Connection, CatalogReader Reader)? fallbackConnection;
    IReadOnlyList<string> fallbackCollections = [];

    ResilientCatalog(CatalogConnection primary, Settings settings)
    {
        this.primary = primary;
        reader = new CatalogReader(primary);
        fallbackSettings = settings.FallbackCharset is { } charset ? settings with { Charset = charset } : null;
    }

    /// <summary>
    /// Opens the primary connection of the run — <see cref="CatalogConnectionFactory.Open"/>: read-only,
    /// NO WAIT, the isolation of the settings — and nothing else: the fallback connection is made when a
    /// collection needs it. A primary that cannot be opened is let out as it is, with nothing left to
    /// dispose.
    /// </summary>
    public static ResilientCatalog Open(Settings settings)
    {
        var primary = CatalogConnectionFactory.Open(settings);
        return new ResilientCatalog(primary, settings);
    }

    /// <summary>
    /// The collections that failed on the primary connection, in the order they failed: empty when
    /// nothing did, and before a read. Each was then re-read on the fallback connection, and is named
    /// here whether or not that re-read succeeded — a collection is recorded before the attempt — and
    /// one whose re-read failed as well ends the read with the primary's failure.
    /// </summary>
    public IReadOnlyList<string> FallbackCollections => fallbackCollections;

    /// <summary>
    /// Every collection, in the canonical order (<see cref="CatalogReader.Collections"/>): the whole
    /// catalog as one snapshot, whoever read each part of it. A collection the primary character set
    /// cannot read is read on the fallback connection instead, with a warning; one that fails on both
    /// ends the read with the primary's failure, after a second warning.
    /// </summary>
    /// <exception cref="CatalogCharsetException">Text of a collection is not text in the primary character set, and there is no fallback or the fallback connection could not read it either.</exception>
    /// <exception cref="FbException">The server failed a collection's query, and there is no fallback or the fallback connection could not read it either.</exception>
    public CatalogSnapshot ReadAll()
    {
        var reRead = new List<string>();
        fallbackCollections = reRead;
        var snapshot = CatalogSnapshot.Empty;
        foreach (var collection in reader.Collections)
        {
            snapshot = Read(collection, snapshot, reRead);
        }
        return snapshot;
    }

    CatalogSnapshot Read(CatalogCollection collection, CatalogSnapshot into, List<string> reRead)
    {
        try
        {
            return reader.Read(collection, into);
        }
        catch (Exception ex) when (fallbackSettings is { } fallback && IsOfTheCharacterSet(ex))
        {
            reRead.Add(collection.Name);
            Log.Warning($"collection {Layout.Quote(collection.Name)} could not be read on the primary connection ({primary.Charset}): "
                + $"{OneLine(ex.Message)}; it is re-read through the fallback connection ({fallback.Charset})");
            try
            {
                return FallbackReader(fallback).Read(collection, into);
            }
            catch (Exception fallbackFailure)
            {
                Log.Warning($"collection {Layout.Quote(collection.Name)} could not be read on the fallback connection ({fallback.Charset}) "
                    + $"either: {OneLine(fallbackFailure.Message)}; the primary connection's failure is reported");
                // The primary's failure is the one to report, as the Python tool reports it: the fallback usually
                // fails for the cause the primary did, and its failure says less. Let out with the stack it was
                // raised with — a throw of the caught object here would begin its trace at this class. The throw
                // does not return; what follows only ends the path for the compiler.
                ExceptionDispatchInfo.Capture(ex).Throw();
                throw new UnreachableException();
            }
        }
    }

    // Whether a failure is the primary character set's — the two shapes it has. Text that does not
    // decode in it: the multi-byte character sets, where CatalogRow.Text refuses the bytes. The server
    // failing the query because it cannot transliterate a character into it: the single-byte ones,
    // where every byte decodes and only the server notices. Both are read past by another character
    // set; anything else is a bug or a dead connection, which another character set reads the same.
    static bool IsOfTheCharacterSet(Exception ex) => ex is CatalogCharsetException or FbException;

    // The reader of the fallback connection. The connection is made here, for the first collection the
    // primary cannot read, and made once: through the factory, with every setting of the run but the
    // character set — read-only, NO WAIT and in the isolation chosen, like the primary. One that cannot
    // be made is let out as it is.
    CatalogReader FallbackReader(Settings fallback)
    {
        if (fallbackConnection is { } open)
        {
            return open.Reader;
        }
        var connection = CatalogConnectionFactory.Open(fallback);
        fallbackConnection = (connection, new CatalogReader(connection));
        return fallbackConnection.Value.Reader;
    }

    // A failure's message on one line: the provider joins the messages of one server answer with
    // Environment.NewLine, and a diagnostic is a line.
    static string OneLine(string message) =>
        string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Ends the run's connections: the primary's, and the fallback's if one was made — each rolled back
    /// and let go of (<see cref="CatalogConnection.Dispose"/>). Whatever becomes of the first, the
    /// second is let go of too; a failure is let out as it is. Calling this again does nothing: a
    /// connection is let go of once.
    /// </summary>
    public void Dispose()
    {
        try
        {
            primary.Dispose();
        }
        finally
        {
            fallbackConnection?.Connection.Dispose();
        }
    }
}
