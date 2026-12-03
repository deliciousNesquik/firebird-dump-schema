using System.Reflection;
using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The provider's exception for what the server said — a real <see cref="FbException"/> behind a
/// fake. Its constructor is private, so this reaches it by reflection: the one way to put one there
/// without a socket. A provider bump that changes the constructor fails here.
/// </summary>
internal static class ServerError
{
    public static FbException Of(string message) =>
        (FbException)Activator.CreateInstance(typeof(FbException), BindingFlags.NonPublic | BindingFlags.Instance, null, [message, null], null)!;
}
