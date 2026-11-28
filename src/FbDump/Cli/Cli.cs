namespace FbDump;

/// <summary>
/// One run of fb-dump, from the command line to the exit code. The decisions come in a fixed order and
/// the first one that fails ends the run: the command line is read (<see cref="ExitCode.Usage"/>);
/// <c>--help</c> and <c>--version</c> are answered (<see cref="ExitCode.Success"/>); the rules of
/// combination are checked (Usage); the layout is chosen — the one <c>--layout</c> names, or the one
/// recorded in the tree for a targeted export (Usage); <c>--print-layout</c> is answered (Success);
/// the connection settings are resolved (Usage). What needs a database ends there in this build
/// (<see cref="ExitCode.Infrastructure"/>).
/// stdout carries data only — the usage text, the version, the layout — and diagnostics go to stderr as
/// <see cref="Log"/> lines: one per refusal, and under <c>--verbose</c> the trace of an unexpected
/// failure after its line.
/// </summary>
public static class Cli
{
    /// <summary>
    /// Runs the command line <paramref name="argv"/> with the environment <paramref name="env"/>,
    /// writing data to <paramref name="stdout"/> and diagnostics to <paramref name="stderr"/> — the
    /// process-wide <see cref="Log"/> included. Returns the exit code; the entry point hands it to the
    /// process.
    /// </summary>
    public static ExitCode Run(string[] argv, IReadOnlyDictionary<string, string?> env, TextWriter stdout, TextWriter stderr)
    {
        // Diagnostics go where this run is told they go, whatever they were told before.
        Log.SetWriter(stderr);
        try
        {
            return Decide(argv, env, stdout);
        }
        catch (Exception ex) when (ex is UsageException or ConfigException or LayoutException)
        {
            // The command line, the layout or the connection settings cannot be used as they stand.
            // The one who wrote them can fix that: the message says what, and the code says usage.
            return Fail(ex.Message, ExitCode.Usage);
        }
        catch (Exception ex)
        {
            // Anything else is fb-dump's own failure or the machine's. It is reported, not a crash; its
            // trace follows at debug level, which --verbose shows.
            return Fail($"{ex.GetType().Name}: {ex.Message}", ExitCode.Infrastructure, Trace(ex));
        }
    }

    // The exception as text, on "\n" lines whatever the platform: Exception.ToString separates its
    // frames with Environment.NewLine.
    static string Trace(Exception ex) => ex.ToString().Replace("\r\n", "\n");

    // The decisions, in order; a refusal is thrown and Run maps it to the exit code. Diagnostics go
    // through the Log, which Run has already pointed at this run's stderr.
    private static ExitCode Decide(string[] argv, IReadOnlyDictionary<string, string?> env, TextWriter stdout)
    {
        // The command line. What cannot be read is thrown, and Run reports it like any other refusal.
        var args = ArgParser.Parse(argv);

        // --help and --version end the command line where they stand: nothing after them is looked
        // at, and neither waits for the rules of combination.
        if (args.Help)
        {
            stdout.Write(UsageText);
            return ExitCode.Success;
        }
        if (args.Version)
        {
            stdout.Write($"fb-dump {Meta.Version}\n");
            return ExitCode.Success;
        }

        // Which options go together — before anything is done, --print-layout included.
        ArgValidator.Validate(args);

        // How much is reported from here on.
        Log.SetLevel(args.Quiet ? Level.Quiet : args.Verbose ? Level.Verbose : Level.Normal);

        // The layout, read before anything else needs it.
        var layout = ChooseLayout(args);

        // --print-layout asks for the layout and nothing else: no connection is resolved.
        if (args.PrintLayout)
        {
            stdout.Write(layout.ToToml());
            return ExitCode.Success;
        }

        // The connection settings: a database must be named, here or in the environment.
        Config.Resolve(env, args.Database, args.User, args.Role, args.Charset, args.FallbackCharset, args.Isolation);

        // The connection settings are the last decision this build makes. A dump would go on to check
        // the target directory (--out), report the resolved settings at debug level, connect, read the
        // catalog and write — none of which is here yet. The run stops with the one line.
        Log.Error(NoDump);
        return ExitCode.Infrastructure;
    }

    // Why a run that names a database ends without one: the dump is not there, and neither is what a
    // dump does before it connects.
    const string NoDump =
        "dumping is not implemented in this build: the target directory is not checked, no database is "
        + "connected, nothing is read or written";

    // The layout of the run. --layout names one — a preset or a file — and it is read first, so a
    // --layout that cannot be read is refused whatever else is given. A targeted export into a tree
    // whose manifest records a layout uses that one, and an explicit --layout has to be it: a refresh
    // does not re-lay-out the tree. Anything else takes the default preset.
    private static Layout ChooseLayout(Args args)
    {
        var requested = args.Layout is null ? null : LayoutLoader.Load(args.Layout);
        if (args.Names.Count > 0 && args.OutDir is not null && LayoutLoader.LoadManifest(args.OutDir) is { } recorded)
        {
            if (requested is not null && requested != recorded)
            {
                throw new LayoutException(
                    $"--layout differs from the layout recorded in {Path.Combine(args.OutDir, Layout.ManifestName)}; "
                    + "drop --layout to reuse it, or run a full dump to rebuild the tree");
            }
            return recorded;
        }
        return requested ?? Layout.Preset(Layout.DefaultPreset);
    }

    // One line on stderr, its trace under it at debug level where there is one, and the exit code
    // even when stderr itself is gone (a closed pipe): the code is what a script reads.
    private static ExitCode Fail(string message, ExitCode code, string? trace = null)
    {
        try
        {
            Log.Error(message);
            if (trace is not null)
            {
                Log.Debug(trace);
            }
        }
        catch (Exception)
        {
            // Nothing left to report it on.
        }
        return code;
    }

    const string UsageText = """
        usage: fb-dump [-h] [--version] [-q | -v] [-d DSN] [-u USER] [-r ROLE] [--charset CHARSET]
                       [--isolation LEVEL] [--fallback-charset CHARSET] [-o DIR] [--layout PRESET|FILE]
                       [--print-layout] [--allow-partial] [--force] [--type TYPE] [--list] [NAME ...]

        Dump a Firebird database schema as one .sql file per object.

        positional arguments:
          NAME                        object names to export; none = full dump

        options:
          -h, --help                  show this help message and exit
          --version                   show the version and exit
          -q, --quiet                 errors only
          -v, --verbose               debug output

        connection:
          -d, --database DSN          database: alias, path or HOST:ALIAS_OR_PATH [env FB_DATABASE]
          -u, --user USER             user name [env ISC_USER]; the password is read from ISC_PASSWORD only
          -r, --role ROLE             SQL role to connect with [env FB_ROLE]
          --charset CHARSET           connection character set [env FB_CHARSET, default UTF8]
          --isolation LEVEL           transaction isolation for reading the catalog: read-committed |
                                      read-consistency | snapshot [env FB_ISOLATION, default
                                      read-committed]; snapshot gives one consistent view of the schema,
                                      read-consistency (Firebird 4+) gives it per collection. All are
                                      read-only and never wait on a lock
          --fallback-charset CHARSET  re-read a metadata collection through a second connection with this
                                      charset when the primary one fails to decode it (mixed-encoding legacy
                                      databases)

        output:
          -o, --out DIR               write the tree here instead of stdout
          --layout PRESET|FILE        directory layout: numbered, plain, flat or a TOML file [default
                                      numbered]; a targeted export into an existing tree uses the tree's own
                                      .fb-dump.toml, and an explicit --layout must match it
          --print-layout              print the effective layout as TOML (a starting point for your own) and
                                      exit
          --allow-partial             full dump: produce the output (tree or script) even if some objects
                                      could not be dumped
          --force                     full dump: replace a non-empty directory that has no .fb-dump.toml or
                                      that contains foreign entries; targeted export: write into such a
                                      directory

        selection:
          --type TYPE                 object type for NAME, or the filter of --list: collation, domain,
                                      exception, external-function, external_function, function, generator,
                                      index, package, proc, procedure, role, sequence, table, trigger, udf,
                                      view
          --list                      print "type<TAB>name" for every object and exit

        Without --out the SQL is printed to stdout. Diagnostics always go to stderr.
        Exit codes: 0 success, 1 infrastructure failure, 2 usage error, 3 incomplete result.

        """;
}
