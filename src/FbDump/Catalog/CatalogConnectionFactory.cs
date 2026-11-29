using System.Data;
using System.Globalization;
using System.Text;
using FirebirdSql.Data.FirebirdClient;

namespace FbDump;

/// <summary>
/// Opens the catalog connection of a run: one attachment to the database, begun with one transaction
/// that lives for the whole run — read-only and NO WAIT, in the isolation the user chose — and the
/// encoding the attachment's character set decodes with. Every connection fb-dump makes goes through
/// <see cref="Open"/>: it is the one place a transaction is begun, so none is ever begun with the
/// provider's defaults, which are a writable WAIT transaction.
/// </summary>
public static class CatalogConnectionFactory
{
    static CatalogConnectionFactory()
    {
        // The provider builds its character set table once, in its own static constructor, and silently
        // drops every set whose .NET encoding is not available yet — before this registration, every code
        // page, WIN1251 included. The runtime runs a static constructor once, before the first use of the
        // type, and everything here touches the provider only after that.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// Makes the <see cref="IDbConnection"/> for a connection string: the provider's, until a test
    /// replaces it with one that never opens a socket. The one seam between <see cref="Settings"/> and
    /// the provider, and only as wide as ADO.NET — no provider type crosses it.
    /// </summary>
    internal static Func<string, IDbConnection> ConnectionFactory { get; set; } = connectionString => new FbConnection(connectionString);

    /// <summary>
    /// Opens the database of <paramref name="settings"/> and begins the transaction of the run. The
    /// character set and the isolation are resolved first, so a setting fb-dump cannot use is refused
    /// before anything is connected. If opening or the transaction fails, the connection is disposed
    /// and the provider's exception propagates; a connection that is returned is the caller's to
    /// <see cref="CatalogConnection.Dispose"/>.
    /// </summary>
    /// <exception cref="ConfigException">The character set is not one the provider knows.</exception>
    public static CatalogConnection Open(Settings settings)
    {
        var encoding = EncodingFor(settings.Charset);
        var options = TransactionOptions(settings.Isolation);
        var connection = ConnectionFactory(ConnectionString(settings));
        try
        {
            connection.Open();
            // The options go in through the provider's own overload, the only one that takes them; anything
            // else behind the seam is given the plain ADO.NET transaction, which a test double can record.
            var transaction = connection is FbConnection provider
                ? provider.BeginTransaction(options)
                : connection.BeginTransaction();
            return new CatalogConnection(connection, transaction, settings.Charset, encoding);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The provider's connection string of the settings: database, user, password, role and character
    /// set — the last four only where given. There is no default user, and never a default password:
    /// the password comes from the environment or not at all.
    /// </summary>
    internal static string ConnectionString(Settings settings)
    {
        var builder = new FbConnectionStringBuilder
        {
            // The managed provider speaks TCP only — there is no local transport the way fbclient had — so
            // a database named without a host goes to the local server. A database value that carries its
            // own host ("host:alias", "host/port:alias") is split off by the provider when it parses the string.
            DataSource = LocalHost,
            Database = settings.Database,
            Charset = settings.Charset,
            // A dump holds its attachment for one run and lets go of it; a pool would keep it attached.
            Pooling = false,
        };
        if (settings.User is { } user)
        {
            builder.UserID = user;
        }
        if (settings.Password is { } password)
        {
            builder.Password = password;
        }
        if (settings.Role is { } role)
        {
            builder.Role = role;
        }
        // The builder quotes what the string's own syntax would otherwise read (";", "=", quotes).
        return builder.ConnectionString;
    }

    const string LocalHost = "localhost";

    /// <summary>
    /// The transaction of the run for an isolation of <see cref="Config.Isolations"/>: read-only and
    /// NO WAIT in every level. The provider sends neither <c>isc_tpb_read</c> nor <c>isc_tpb_nowait</c>
    /// unless a flag asks for it, and without the second the server's default — WAIT — applies: a
    /// lock conflict would block the dump on a writer. <c>read-committed</c> reads the latest committed
    /// record version; <c>read-consistency</c> (Firebird 4+) the same, with one stable view per
    /// statement; <c>snapshot</c> is concurrency, one consistent view for the whole run.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="isolation"/> is null or not one of the three levels.</exception>
    internal static FbTransactionOptions TransactionOptions(string? isolation)
    {
        var behavior = FbTransactionBehavior.Read | FbTransactionBehavior.NoWait;
        behavior |= isolation switch
        {
            "read-committed" => FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion,
            "read-consistency" => FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.ReadConsistency,
            "snapshot" => FbTransactionBehavior.Concurrency,
            _ => throw new ArgumentException(
                isolation is null ? "no isolation given" : $"unknown isolation {Layout.Quote(isolation)}", nameof(isolation)),
        };
        return new FbTransactionOptions { TransactionBehavior = behavior };
    }

    // Firebird's character sets in the provider's order, with the .NET encoding the provider decodes each
    // with — a mirror of the provider's own, internal, table, because the provider decodes every text column
    // by it and fb-dump's strict decoding of raw bytes has to agree. NONE and OCTETS have no .NET name and
    // are resolved in EncodingFor. CatalogConnectionFactoryTests check this table against the provider's.
    private static readonly (string CharSet, string Encoding)[] CharSetTable =
    {
        ("NONE", ""), ("OCTETS", ""), ("ASCII", "ascii"), ("UNICODE_FSS", "UTF-8"), ("UTF8", "UTF-8"),
        ("SJIS_0208", "shift_jis"), ("EUCJ_0208", "euc-jp"), ("ISO2022-JP", "iso-2022-jp"),
        ("DOS437", "IBM437"), ("DOS850", "ibm850"), ("DOS865", "IBM865"), ("DOS860", "ibm860"), ("DOS863", "ibm863"),
        ("ISO8859_1", "iso-8859-1"), ("ISO8859_2", "iso-8859-2"), ("KSC_5601", "ks_c_5601-1987"), ("DOS861", "ibm861"),
        ("WIN1250", "windows-1250"), ("WIN1251", "windows-1251"), ("WIN1252", "windows-1252"),
        ("WIN1253", "windows-1253"), ("WIN1254", "windows-1254"),
        ("BIG_5", "big5"), ("GB_2312", "gb2312"),
        ("WIN1255", "windows-1255"), ("WIN1256", "windows-1256"), ("WIN1257", "windows-1257"),
        ("KOI8R", "koi8-r"), ("KOI8U", "koi8-u"), ("TIS620", "tis-620"),
    };

    private static readonly Dictionary<string, string> CharSetEncodings = CharSetTable
        .Where(entry => entry.Encoding.Length > 0)
        .ToDictionary(entry => entry.CharSet, entry => entry.Encoding, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every character set the provider knows, in its order — what <see cref="EncodingFor"/> accepts.</summary>
    internal static readonly string[] Charsets = CharSetTable.Select(entry => entry.CharSet).ToArray();

    /// <summary>
    /// The encoding a connection with the character set <paramref name="charset"/> decodes with — what
    /// <see cref="Settings.Charset"/> names, spelled the Firebird way.
    /// </summary>
    /// <exception cref="ConfigException">The provider has no such character set.</exception>
    internal static Encoding EncodingFor(string charset)
    {
        // NONE declares no encoding: the provider decodes it with the ANSI code page of the current culture.
        // OCTETS is bytes — one byte, one character U+0000..U+00FF — which is Latin-1's, and never a failure.
        if (charset.Equals("NONE", StringComparison.OrdinalIgnoreCase))
        {
            return AnsiEncoding();
        }
        if (charset.Equals("OCTETS", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.Latin1;
        }
        if (CharSetEncodings.TryGetValue(charset, out var name))
        {
            return Encoding.GetEncoding(name);
        }
        throw new ConfigException($"unknown character set {Layout.Quote(charset)}; choose from {string.Join(", ", Charsets)}");
    }

    // What the provider decodes NONE with: the ANSI code page of the current culture, UTF-8 where there is none.
    private static Encoding AnsiEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (Exception)
        {
            return Encoding.Default;
        }
    }

    /// <summary>
    /// The same encoding, refusing what it cannot decode: <see cref="CatalogRow.Text"/> decodes raw bytes
    /// with it, so a byte sequence that is not text in the connection's character set throws instead of
    /// quietly becoming a replacement character — the provider's own decoding never fails that way.
    /// </summary>
    internal static Encoding Strict(Encoding encoding) =>
        Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
}
