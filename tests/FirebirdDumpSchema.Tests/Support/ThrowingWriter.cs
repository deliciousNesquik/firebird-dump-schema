using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// A stream that refuses every write — a pipe that closed, a disk that went away. What a run does
/// when its output disappears is the test's to pin: the exit code survives, the diagnostics may not.
/// </summary>
internal sealed class ThrowingWriter(string message) : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value) => throw new IOException(message);
    public override void Write(string? value) => throw new IOException(message);
    public override void Write(char[] buffer, int index, int count) => throw new IOException(message);
}
