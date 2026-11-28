using System.Collections;
using System.Text;

// The process entry point: the console streams and the environment in, the exit code out. Everything
// else is Cli.Main, which takes them as parameters, so a test can hand in its own. stdout is UTF-8
// without a BOM and flushed as it is written; stderr is the console's own writer.
var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
var env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
    .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value);
return FbDump.Cli.Main(args, env, stdout, Console.Error);
