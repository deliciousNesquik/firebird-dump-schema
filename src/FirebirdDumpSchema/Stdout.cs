using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// The writer the process entry point hands <see cref="Cli.Run"/> for stdout: the console's output stream
/// as UTF-8 without a BOM, flushed as it is written. A stdout that cannot be opened — one closed before
/// the process started — gets a stand-in that fails every write with the exception the open failed with,
/// so the run reports it and exits with the infrastructure code. Without the stand-in the entry point
/// would throw before the run began, and the process would abort — exit 134 — instead of exiting 1.
/// </summary>
public static class Stdout
{
    /// <summary>
    /// Opens the stream with <paramref name="open"/> and wraps it. Whatever the open throws, or the
    /// writer's construction, the result is a writer that throws that exception on every write.
    /// </summary>
    public static TextWriter Open(Func<Stream> open)
    {
        try
        {
            return new StreamWriter(open(), new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception reason)
        {
            return new StandIn(reason);
        }
    }

    // The stand-in for a stdout that could not be opened. It fails with the exception the open failed
    // with — the runtime's own type and words for what is wrong, which is what the run then reports.
    sealed class StandIn(Exception reason) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw reason;

        public override void Write(string? value) => throw reason;

        public override void Write(char[] buffer, int index, int count) => throw reason;

        public override void Write(ReadOnlySpan<char> buffer) => throw reason;
    }
}
