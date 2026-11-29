using System.Data;

namespace FbDump.Tests;

/// <summary>
/// Restores <see cref="CatalogConnectionFactory"/>'s connection seam to what it was when the scope
/// opened. The seam is static state shared by every test in the assembly, so a test that replaces
/// it with a <see cref="FakeConnection"/> holds one for the body of the test: what the test did to
/// the seam ends with the test.
/// </summary>
internal sealed class SeamScope : IDisposable
{
    readonly Func<string, IDbConnection> factory;

    public SeamScope(Func<string, IDbConnection> factory)
    {
        this.factory = CatalogConnectionFactory.ConnectionFactory;
        CatalogConnectionFactory.ConnectionFactory = factory;
    }

    public void Dispose() => CatalogConnectionFactory.ConnectionFactory = factory;
}
