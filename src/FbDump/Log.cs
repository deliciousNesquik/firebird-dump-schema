namespace FbDump;

/// <summary>
/// Minimum level a message must have to pass <see cref="Log"/>. Ordered so that
/// <see cref="Log.Error"/> passes at every level and <see cref="Log.Debug"/> only at <see cref="Verbose"/>.
/// </summary>
public enum Level
{
    Quiet = 0,
    Normal = 1,
    Verbose = 2,
}

/// <summary>
/// Diagnostics on stderr. stdout is reserved for data (object names in <c>--list</c>, SQL when dumping
/// without <c>--out</c>), so everything here goes to stderr and the tool stays pipe-friendly.
/// No timestamps and no log files: that is the caller's job (<c>tee</c>, a scheduler, a CI runner).
/// Port of <c>fb_dump/log.py</c>; output must stay byte-identical: <c>[TAG] message</c> lines ending
/// in <c>\n</c> (never <see cref="Environment.NewLine"/>), flushed after every line.
/// </summary>
public static class Log
{
    const string ErrorTag = "ERROR";
    const string WarningTag = "WARNING";
    const string InfoTag = "INFO";
    const string DebugTag = "DEBUG";

    static TextWriter writer = Console.Error;
    static Level level = Level.Normal;

    /// <summary>Redirects diagnostics (tests capture them with a <see cref="StringWriter"/>).</summary>
    public static void SetWriter(TextWriter value) => writer = value;

    /// <summary>Sets the gate: <see cref="Level.Quiet"/> keeps errors only, <see cref="Level.Verbose"/> adds debug.</summary>
    public static void SetLevel(Level value) => level = value;

    public static void Error(string message) => Emit(ErrorTag, message, Level.Quiet);

    public static void Warning(string message) => Emit(WarningTag, message, Level.Normal);

    public static void Info(string message) => Emit(InfoTag, message, Level.Normal);

    public static void Debug(string message) => Emit(DebugTag, message, Level.Verbose);

    static void Emit(string tag, string message, Level minLevel)
    {
        if (level < minLevel)
        {
            return;
        }

        writer.Write($"[{tag}] {message}\n");
        writer.Flush();
    }
}
