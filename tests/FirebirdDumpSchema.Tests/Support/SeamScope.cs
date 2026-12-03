using System.Data;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Restores both of <see cref="CatalogConnectionFactory"/>'s seams — the connection seam and the
/// transaction seam — to what they were when the scope opened. They are static state shared by every
/// test in the assembly, so a test that replaces them holds one scope for the body of the test: what
/// the test did to the seams ends with the test.
/// </summary>
internal sealed class SeamScope : IDisposable
{
    readonly Func<string, IDbConnection> connections;
    readonly Func<IDbConnection, FbTransactionOptions, IDbTransaction> transactions;

    /// <summary>
    /// Replaces both seams: <paramref name="connections"/> makes the connections, <paramref name="transactions"/>
    /// begins their transactions with the options the factory built.
    /// </summary>
    public SeamScope(Func<string, IDbConnection> connections, Func<IDbConnection, FbTransactionOptions, IDbTransaction> transactions)
    {
        this.connections = CatalogConnectionFactory.ConnectionFactory;
        this.transactions = CatalogConnectionFactory.TransactionFactory;
        CatalogConnectionFactory.ConnectionFactory = connections;
        CatalogConnectionFactory.TransactionFactory = transactions;
    }

    /// <summary>
    /// The seams over one <see cref="FakeConnection"/>: every connection made is it (unless
    /// <paramref name="connections"/> says otherwise, e.g. to look at the connection string), and its
    /// transaction is begun with the options the factory built, which it records in
    /// <see cref="FakeConnection.Behavior"/>.
    /// </summary>
    public SeamScope(FakeConnection fake, Func<string, IDbConnection>? connections = null)
        : this(connections ?? (_ => fake), (connection, options) => ((FakeConnection)connection).BeginTransaction(options))
    {
    }

    public void Dispose()
    {
        CatalogConnectionFactory.ConnectionFactory = connections;
        CatalogConnectionFactory.TransactionFactory = transactions;
    }
}
