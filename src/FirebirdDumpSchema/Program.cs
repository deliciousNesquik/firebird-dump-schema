using System.Collections;

// The process entry point: the console streams and the environment in, the exit code out. Everything
// else is Cli.Run, which takes them as parameters, so a test can hand in its own, and returns the exit
// code as its own type — the one place it becomes the process's number. stdout is UTF-8 without a BOM
// and flushed as it is written; stderr is the console's own writer. Either stream may be impossible to
// open — closed before the process started: stdout is then stood in for by a writer that fails on every
// write, so the run reports it and exits 1; stderr is then the discarding writer, there being nowhere
// left to report anything, and the exit code alone comes out.
var stdout = FirebirdDumpSchema.Stdout.Open(Console.OpenStandardOutput);
var env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value);

TextWriter stderr;
try
{
    stderr = Console.Error;
}
catch (Exception)
{
    // The console is told as well: a later read of Console.Error — the one the Log's default writer is
    // made of — would open the stream again and fail the same way.
    Console.SetError(TextWriter.Null);
    stderr = TextWriter.Null;
}
// The password is a question the run decides when to ask: a provider, not an answer. The run
// resolves it only when its connection settings are built — so --help, --version, --print-layout
// and every refused command line end before anything is asked.
return (int)FirebirdDumpSchema.Cli.Run(args, env, stdout, stderr, password: () => FirebirdDumpSchema.SecretPrompt.For(env));
