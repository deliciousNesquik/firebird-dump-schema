using System.Globalization;
using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// One run of fb-dump, from the command line to the exit code. The decisions come in a fixed order and
/// the first one that fails ends the run: the command line is read (<see cref="ExitCode.Usage"/>);
/// <c>--help</c> and <c>--version</c> are answered (<see cref="ExitCode.Success"/>); the rules of
/// combination are checked (Usage); the layout is chosen — the one <c>--layout</c> names, or the one
/// recorded in the tree for a targeted export (Usage); <c>--print-layout</c> is answered (Success);
/// the filters are compiled and the target of <c>--out</c> is checked (Usage, Infrastructure); the
/// connection settings are resolved — the password asked here, by nothing earlier (Usage); the
/// resolved settings are reported;
/// the catalog is opened and read (<see cref="ExitCode.Infrastructure"/> when either fails); and the
/// run dispatches: <c>--list</c> prints the objects (Success), the full dump writes the script to
/// stdout or the tree to <c>--out</c> — complete (<see cref="ExitCode.Success"/>) or, with skips,
/// nothing at all or the incomplete result with <c>--allow-partial</c> (<see
/// cref="ExitCode.Incomplete"/>) — and the targeted export walks only the objects the names answer
/// and prints their files or refreshes the tree with them (<see cref="ExitCode.Incomplete"/> when a
/// name is missing or the walk dropped an object).
/// stdout carries data only — the usage text, the version, the layout, the listing, the script — and
/// diagnostics go to stderr as <see cref="Log"/> lines: one per refusal, and under <c>--verbose</c>
/// the trace of an unexpected failure after its line.
/// </summary>
public static class Cli
{
    /// <summary>
    /// Runs the command line <paramref name="argv"/> with the environment <paramref name="env"/>,
    /// writing data to <paramref name="stdout"/> and diagnostics to <paramref name="stderr"/> — the
    /// process-wide <see cref="Log"/> included. Returns the exit code; the entry point hands it to the
    /// process.
    /// </summary>
    public static ExitCode Run(string[] argv, IReadOnlyDictionary<string, string?> env, TextWriter stdout, TextWriter stderr, Func<string?>? password = null)
    {
        // Diagnostics go where this run is told they go, whatever they were told before — one try per
        // line, never twice at the run's result: a stderr that went away (a closed pipe) costs the
        // diagnostics, not the exit code. The resolved settings are remembered for the catches below:
        // the charset hint names what the run had resolved, whether the failure came before or after
        // it was known.
        Log.SetWriter(new Tolerant(stderr));
        Settings? settings = null;
        try
        {
            return Decide(argv, env, stdout, resolved => settings = resolved, password);
        }
        catch (Exception ex) when (ex is UsageException or ConfigException or LayoutException)
        {
            // The command line, the layout or the connection settings cannot be used as they stand.
            // The one who wrote them can fix that: the message says what, and the code says usage.
            return Fail(ex.Message, ExitCode.Usage);
        }
        catch (WriterException ex)
        {
            // The output location cannot be used as it stands — a refusal of the precheck or of the
            // write itself. Nothing anyone can fix from the command line: infrastructure, and the
            // message is the refusal's own.
            return Fail(ex.Message, ExitCode.Infrastructure);
        }
        catch (CatalogCharsetException ex)
        {
            // Text of the catalog is not text in the connection's character set, and no fallback read
            // it: one line says what failed, a second says what usually fixes it — the resolved
            // charset is the one that could not read it.
            Fail("Cannot decode metadata: " + CatalogText.OneLine(ex.Message), ExitCode.Infrastructure);
            var charset = settings?.Charset ?? Config.DefaultCharset;
            return Fail($"The database charset is probably not {charset}: pass --charset (e.g. WIN1251), "
                + "or --fallback-charset for mixed-encoding metadata", ExitCode.Infrastructure);
        }
        catch (Exception ex)
        {
            // Anything else is fb-dump's own failure or the machine's. It is reported, not a crash; its
            // trace follows at debug level, which --verbose shows. The message is folded onto one line:
            // a diagnostic is a line, whatever the provider joined into it.
            return Fail($"{ex.GetType().Name}: {CatalogText.OneLine(ex.Message)}", ExitCode.Infrastructure, Trace(ex));
        }
    }

    // The exception as text, on "\n" lines whatever the platform: Exception.ToString separates its
    // frames with Environment.NewLine.
    static string Trace(Exception ex) => ex.ToString().Replace("\r\n", "\n");

    // The decisions, in order; a refusal is thrown and Run maps it to the exit code. Diagnostics go
    // through the Log, which Run has already pointed at this run's stderr. The order after the
    // settings is the contract the tests pin: the target before the connection, the report before the
    // open, the read before the dispatch — and the mode last, because it is the first thing that can
    // still say nothing is wrong.
    private static ExitCode Decide(string[] argv, IReadOnlyDictionary<string, string?> env, TextWriter stdout, Action<Settings> resolved, Func<string?>? password = null)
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

        // The project's config file: the command line's --config names it when there is one, and the
        // walk up from the current directory finds it when there is not. It is read before the layout
        // — the file's layout is the layout's source too — and its values fill the gaps the flags and
        // the environment leave.
        var config = args.ConfigPath is { } named ? ConfigFile.Load(named) : null;
        var located = config is null ? ConfigFile.Locate() : null;
        var file = config ?? (located is { } found ? ConfigFile.Load(found) : null);

        // The layout, read before anything else needs it: the flag names one, the file names one, the
        // default is the preset.
        var layout = ChooseLayout(args, file);

        // --print-layout asks for the layout and nothing else: no connection is resolved.
        if (args.PrintLayout)
        {
            stdout.Write(layout.ToToml());
            return ExitCode.Success;
        }

        // The patterns, compiled before anything else: a typo in a glob is a usage error, not a
        // surprise half-way through the walk — and never a reason to ask a question first.
        var filters = Filters.From(args.Include, args.Exclude);

        // The target of --out, before anything needs a password: a doomed target is refused with the
        // other command-line refusals, not after the question a real run would have asked. A targeted
        // export (names given) deletes nothing, so it checks the target alone; a full dump answers
        // for the entries a rebuild would take with it.
        if (args.OutDir is { } target)
        {
            Writer.Precheck(target, args.Force, args.Names.Count > 0 ? null : layout);
        }

        // The connection settings: a database must be named, here or in the environment. The password
        // is asked here — and only here: every refusal above (--help, --version, --print-layout, an
        // unreadable command line, a broken rule of combination, a layout that cannot be loaded, a
        // broken filter glob, a doomed --out) ends the run before anyone is asked anything, and the
        // checks inside Resolve that refuse these settings run before the question too.
        // <see cref="SecretPrompt.For"/> is the policy Program hands in as a provider — the environment
        // first, then the echo-off question on an interactive terminal — and there is no flag for the
        // password, so it cannot leak through the command line.
        var settings = Config.Resolve(env, args.Database, args.User, args.Role, args.Charset, args.FallbackCharset, args.Isolation, password, file);
        resolved(settings);

        // The resolved settings, at debug level: what the run is about to connect with.
        Log.Debug($"database={settings.Database} user={settings.User ?? "(driver default)"} role={settings.Role ?? "-"} "
            + $"charset={settings.Charset} fallback={settings.FallbackCharset ?? "-"} isolation={settings.Isolation}");

        // The catalog, open for the whole run and disposed however the run ends — a connection that
        // cannot be let go of cleanly is a debug line, never the run's result.
        Log.Info($"Connecting ({settings.Isolation}, read-only, NO WAIT)...");
        ResilientCatalog? catalog = null;
        try
        {
            catalog = ResilientCatalog.Open(settings);

            // The schema, read once. A collection that had to be re-read on the fallback connection
            // is named at debug level: its rows come from another transaction, at another moment.
            Log.Info("Reading the schema...");
            var snapshot = catalog.ReadAll();
            if (catalog.FallbackCollections is { Count: > 0 } reRead)
            {
                Log.Debug($"collections read through the fallback connection ({settings.FallbackCharset}): {string.Join(", ", reRead)}");
            }

            // The type of the names, or of the listing's filter — the parser's choices are the same
            // table, so an alias that survived the parser parses here too.
            var type = args.Type is { } alias && CategoryAliases.TryParse(alias, out var key) ? key : (CategoryKey?)null;

            // The listing: one line per object — what the same command line would dump — and done.
            if (args.List)
            {
                foreach (var (category, name) in ListCommand.Objects(snapshot, type, filters))
                {
                    stdout.Write($"{category}\t{name}\n");
                }
                return ExitCode.Success;
            }

            // The full dump, or — the names given — the targeted export of just those objects.
            return args.Names.Count == 0
                ? Full(snapshot, args, layout, type, filters, stdout)
                : Targeted(snapshot, args, layout, type, stdout);
        }
        finally
        {
            if (catalog is not null)
            {
                try
                {
                    catalog.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Debug($"Could not close the connection cleanly: {CatalogText.OneLine(ex.Message)}");
                }
            }
        }
    }

    // The full dump: one walk over what the selection keeps, and the result as the script on stdout
    // or the tree at --out. The context is the view's — stubs break the routines' call cycles in the
    // single script; a tree keeps one definition per routine. What the walk dropped decides the exit,
    // and nothing is written before the run knows it can write all of it. A selection that matched
    // nothing is an error and the incomplete code: the run read the database and has nothing to show
    // for it, which is not the same as an empty database.
    private static ExitCode Full(CatalogSnapshot snapshot, Args args, Layout layout, CategoryKey? type, Filters filters, TextWriter stdout)
    {
        var (entries, dropped, total) = filters.Select(snapshot, type);
        var selection = filters.Active || type is not null;
        if (selection && entries.Count == 0)
        {
            Log.Error($"nothing to write: the selection kept none of {total.ToString(CultureInfo.InvariantCulture)} object(s)");
            return ExitCode.Incomplete;
        }
        // The computed columns' warnings, before anything is written: the apply order the walk takes
        // is the tables', and what no order can apply says itself.
        var keptTables = entries.Where(entry => entry.Key == CategoryKey.Table)
            .Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var warning in TableOrder.Warnings(snapshot, keptTables))
        {
            Log.Warning(warning);
        }
        // The filtered-out objects' privileges are forgotten before the walk: the system-objects line
        // has nothing to say about what the selection deliberately left behind.
        var filtered = selection && dropped.Count > 0
            ? $"; {dropped.Count.ToString(CultureInfo.InvariantCulture)} object(s) filtered out"
            : "";
        var ctx = DdlContext.For(snapshot, Keywords.IsKeyword, stubs: args.OutDir is null, layout);
        ctx.Grants().Forget(Categories.GrantSubjectsOf(dropped));
        var dump = Collector.Walk(snapshot, ctx, entries, preamble: true);

        // The privileges the dump never asks for — a subject type no bucket takes — at debug level;
        // those on objects that exist but are no objects of the walk (the engine's own) at info.
        if (ctx.Grants().Unmapped is { Count: > 0 } unmapped)
        {
            Log.Debug($"{unmapped.Count.ToString(CultureInfo.InvariantCulture)} privilege(s) of unknown subject types were ignored");
        }
        if (ctx.Grants().Unconsumed() is { Count: > 0 } left)
        {
            Log.Info($"Privileges on {left.Count.ToString(CultureInfo.InvariantCulture)} object(s) not in the dump (system objects) were not written");
        }

        // The run's result is incomplete, and --allow-partial does not say otherwise: without it,
        // nothing is written and the exit says why.
        if (!dump.Complete && !args.AllowPartial)
        {
            Log.Error($"the dump is incomplete ({dump.Describe()}); nothing written "
                + "(--allow-partial produces the incomplete result anyway)");
            return ExitCode.Incomplete;
        }

        // The script to stdout. Done is this line's own word — the writer has none.
        if (args.OutDir is null)
        {
            stdout.Write(dump.Script());
            Log.Info($"Done: {dump.Artifacts.Count.ToString(CultureInfo.InvariantCulture)} statement(s) printed as a script"
                + filtered + (dump.Complete ? "" : "; " + dump.Describe()));
            return dump.Complete ? ExitCode.Success : ExitCode.Incomplete;
        }

        // The tree, replaced whole. A path collision is the tree's own refusal (nothing is written,
        // --allow-partial does not override it); a refused target is infrastructure, which Run maps.
        var outDir = args.OutDir;
        try
        {
            var count = Writer.ReplaceTree(dump.Files(), outDir, layout.ToToml(), args.Force, layout);
            Log.Info($"Done: {count.ToString(CultureInfo.InvariantCulture)} file(s) written to {outDir}"
                + filtered + (dump.Complete ? "" : "; " + dump.Describe()));
            return dump.Complete ? ExitCode.Success : ExitCode.Incomplete;
        }
        catch (CollectorException ex)
        {
            Log.Error(ex.Message);
            return ExitCode.Incomplete;
        }
    }

    // The targeted export: the objects the names answer, walked alone, as a listing on stdout or as a
    // refresh of the files at --out. The context is the tree's own — no stubs (each file keeps one
    // definition per routine) and no preamble (the database's file belongs to a full dump, never to
    // a refresh, so the listing carries the matched objects' files only). A missing name and a
    // dropped object both taint the exit, and what matched is written anyway — there is no
    // --allow-partial here: the validator refused the combination before anything connected.
    private static ExitCode Targeted(CatalogSnapshot snapshot, Args args, Layout layout, CategoryKey? type, TextWriter stdout)
    {
        // The names against the walk; every name nothing answers is a warning, spelled as it was given.
        var selection = Selection.Resolve(snapshot, args.Names, type);
        foreach (var name in selection.Missing)
        {
            Log.Warning($"Object not found: {name}");
        }

        // One walk of the matches, in the walk's own order — never re-sorted to the command line's.
        var ctx = DdlContext.For(snapshot, Keywords.IsKeyword, stubs: false, layout);
        var dump = Collector.Walk(snapshot, ctx, selection.Matches, preamble: false);

        // The full dump says the privileges of unknown subject types at debug — the index is read
        // whole whatever the mode, and this one says it too: a targeted run going silent would read
        // as none seen. (The not-in-the-dump ones at info are the full dump's own: here every
        // unconsumed subject is just an object the names did not ask for.)
        if (ctx.Grants().Unmapped is { Count: > 0 } unmapped)
        {
            Log.Debug($"{unmapped.Count.ToString(CultureInfo.InvariantCulture)} privilege(s) of unknown subject types were ignored");
        }

        // The tree view may refuse — two matched objects whose paths differ in case only. Nothing is
        // written, and the refusal is the message's own.
        IReadOnlyList<(string Path, string Content)> files;
        try
        {
            files = dump.Files();
        }
        catch (CollectorException ex)
        {
            Log.Error(ex.Message);
            return ExitCode.Incomplete;
        }

        // Not an empty output: nothing answered, and the exit says the result is not there.
        if (files.Count == 0)
        {
            Log.Error("Nothing to write");
            return ExitCode.Incomplete;
        }

        int written;
        int unchanged;
        if (args.OutDir is null)
        {
            // stdout: the listing form, byte for byte the tree golden's own.
            stdout.Write(Writer.Listing(files));
            written = files.Count;
            unchanged = 0;
        }
        else
        {
            // The refresh: only the files whose bytes differ, nothing deleted, the manifest kept —
            // or written when the target is new. A refused target is infrastructure (WriterException,
            // which Run maps); a failed write propagates as the exception it is.
            (written, unchanged) = Writer.UpdateTree(files, args.OutDir, layout.ToToml(), args.Force);
        }

        Log.Info(
            $"Done: {written.ToString(CultureInfo.InvariantCulture)} file(s) "
            + (args.OutDir is null ? "printed" : $"written to {args.OutDir}")
            + $", {unchanged.ToString(CultureInfo.InvariantCulture)} unchanged; "
            + $"{selection.Matches.Count.ToString(CultureInfo.InvariantCulture)} object(s), "
            + $"{dump.ObjectsSkipped.Count.ToString(CultureInfo.InvariantCulture)} skipped, "
            + $"{selection.Missing.Count.ToString(CultureInfo.InvariantCulture)} not found"
            // The exit counts the row skips too (dump.Complete): the line says so, in the words
            // Dump.Describe() uses — the object skips are already on the line, so only these join.
            + (dump.RowsSkipped.Count == 0 ? "" : $"; {dump.RowsSkipped.Count.ToString(CultureInfo.InvariantCulture)} privilege skip(s) not dumped"));
        return dump.Complete && selection.Missing.Count == 0 ? ExitCode.Success : ExitCode.Incomplete;
    }

    // The layout of the run. --layout names one — a preset or a file — and it is read first, so a
    // --layout that cannot be read is refused whatever else is given. A targeted export into a tree
    // whose manifest records a layout uses that one, and an explicit --layout has to be it: a refresh
    // does not re-lay-out the tree. Anything else takes the default preset.
    private static Layout ChooseLayout(Args args, FileConfig? file)
    {
        var requested = (args.Layout ?? file?.Layout) is { } spec ? LayoutLoader.Load(spec) : null;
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
            // Belt-and-braces: Tolerant already keeps stderr writes from throwing.
        }
        return code;
    }

    // stderr that cannot take the run down: a diagnostic is worth one try, and a reader that went
    // away is no reason for a finished run to report failure — the code is what a script reads. The
    // same mercy Fail shows its own lines, carried by every line the run writes.
    private sealed class Tolerant(TextWriter writer) : TextWriter
    {
        public override Encoding Encoding => writer.Encoding;

        public override void Write(char value)
        {
            try
            {
                writer.Write(value);
            }
            catch (Exception)
            {
                // Nowhere left to report it on.
            }
        }

        public override void Write(string? value)
        {
            try
            {
                writer.Write(value);
            }
            catch (Exception)
            {
                // Nowhere left to report it on.
            }
        }

        public override void Write(char[] buffer, int index, int count)
        {
            try
            {
                writer.Write(buffer, index, count);
            }
            catch (Exception)
            {
                // Nowhere left to report it on.
            }
        }

        public override void Flush()
        {
            try
            {
                writer.Flush();
            }
            catch (Exception)
            {
                // Nowhere left to report it on.
            }
        }
    }

    const string UsageText = """
        usage: fb-dump [-h] [--version] [-q | -v] [--config PATH] [-d DSN] [-u USER] [-r ROLE]
                       [--charset CHARSET] [--isolation LEVEL] [--fallback-charset CHARSET] [-o DIR]
                       [--layout PRESET|FILE] [--print-layout] [--allow-partial] [--force]
                       [--type TYPE] [--include PATTERN] [--exclude PATTERN] [--list] [NAME ...]

        Dump a Firebird database schema as one .sql file per object.

        positional arguments:
          NAME                        object names to export; none = full dump

        options:
          -h, --help                  show this help message and exit
          --version                   show the version and exit
          -q, --quiet                 errors only
          -v, --verbose               debug output

        connection:
          --config PATH               the per-project config file (fb-dump.toml): connection defaults
                                      for the run — database, user, role, charset, isolation,
                                      fallback-charset, layout; found walking up from the current
                                      directory when the flag is not given; the password has no key
                                      there (ISC_PASSWORD, or the prompt)
          -d, --database DSN          database: alias, path or HOST:ALIAS_OR_PATH [env FB_DATABASE]
          -u, --user USER             user name [env ISC_USER]; the password comes from ISC_PASSWORD, or the echo-off prompt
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
          --type TYPE                 object type for NAME, the filter of --list, or the type a full
                                      dump narrows itself to: collation, domain, exception,
                                      external-function, external_function, function, generator,
                                      index, package, proc, procedure, role, sequence, table,
                                      trigger, udf, view
          --include PATTERN           keep only objects the pattern matches (repeatable): a shell glob
                                      over the whole name, case-insensitive — *, ?, [a-z], [!a-z]; a
                                      "type/PATTERN" prefix scopes the pattern to that type; exclude
                                      wins
          --exclude PATTERN           drop every object the pattern matches (repeatable); a pattern
                                      matching nothing earns a warning
          --list                      print "type<TAB>name" for every object the selection keeps and exit

        Without --out the SQL is printed to stdout. Diagnostics always go to stderr.
        Exit codes: 0 success, 1 infrastructure failure, 2 usage error, 3 incomplete result.

        """;
}
