using System.Text;
using System.Text.RegularExpressions;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// One run of the command line, in process: the exit code, stdout and stderr. The order of the decisions
/// is the contract — what is asked for first is answered first — and so is the split of the streams:
/// stdout carries data only (the usage text, the version, the layout), stderr every diagnostic.
/// Everything here runs offline: no database is reached, even where one is named.
/// </summary>
public class CliTests : IDisposable
{
    const string NoDatabase = "[ERROR] no database given: use --database or set FB_DATABASE\n";
    const string NotALayout = " is neither a preset (numbered, plain, flat) nor an existing file\n";

    // Run routes the process-wide Log to the writer it is given and sets its level; the scope puts both back.
    readonly LogScope log = new();

    public void Dispose() => log.Dispose();

    // ---- the usage text and the version: data on stdout, before anything is checked ----

    public static TheoryData<string[]> HelpCommandLines => new()
    {
        { new[] { "-h" } },
        { new[] { "--help" } },
        { new[] { "--he" } },
        { new[] { "-hq" } },
        { new[] { "-q", "-h" } },
        // --help ends the command line where it stands: the rules of combination are not looked at.
        { new[] { "--help", "--force" } },
        { new[] { "-h", "--list", "A", "-o", "x" } },
        { new[] { "--help", "--layout", "nope" } },
        { new[] { "--bogus", "--help" } },
    };

    [Theory]
    [MemberData(nameof(HelpCommandLines))]
    public void Help_prints_the_usage_text_to_stdout_and_exits_0(string[] argv)
    {
        var r = Run(argv);
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Err);
        Assert.StartsWith("usage: fb-dump [-h] [--version] [-q | -v]", r.Out);
        Assert.Contains("[NAME ...]", r.Out);
        Assert.EndsWith("\n", r.Out);
    }

    // Every option, with its short form where it has one.
    public static TheoryData<string, string?> Options => new()
    {
        { "help", "h" }, { "version", null }, { "quiet", "q" }, { "verbose", "v" },
        { "database", "d" }, { "user", "u" }, { "role", "r" }, { "charset", null },
        { "isolation", null }, { "fallback-charset", null }, { "out", "o" }, { "layout", null },
        { "print-layout", null }, { "allow-partial", null }, { "force", null }, { "type", null },
        { "config", null }, { "include", null }, { "exclude", null }, { "list", null },
    };

    [Theory]
    [MemberData(nameof(Options))]
    public void The_usage_text_lists_every_option_the_parser_reads(string longName, string? shortName)
    {
        var usage = Run(["--help"]).Out;
        var usageLine = usage[..usage.IndexOf("\n\n", StringComparison.Ordinal)];

        // In the usage line, under the name it is invoked by — the short one where there is one — and in
        // the option list under both.
        Assert.Contains(shortName is null ? "--" + longName : "-" + shortName, usageLine);
        Assert.Contains($"--{longName}", usage);
        if (shortName is not null)
        {
            Assert.Contains($"-{shortName}, --{longName}", usage);
        }
        // And the parser knows it: an option the usage text lists is never unrecognized.
        Assert.NotEqual($"unrecognized arguments: \"--{longName}\"", Refusal(["--" + longName]));
    }

    [Fact]
    public void The_usage_text_lists_every_option_the_parser_knows()
    {
        // The options are read off the parser, not off the table above: an option added to the parser
        // and not to the usage text fails here, and so does a short form left out of it. The table is
        // what the reading has to agree with.
        var usage = Run(["--help"]).Out;
        var table = Options.Select(row => row.Data).ToArray();

        Assert.Equal(table.Select(option => option.Item1).Order(StringComparer.Ordinal), LongOptions());
        Assert.Equal(table.Select(option => option.Item2).OfType<string>().Order(StringComparer.Ordinal), ShortOptions());
        foreach (var name in LongOptions())
        {
            Assert.True(Regex.IsMatch(usage, "--" + name + @"(?![a-z-])"), $"the usage text does not list --{name}");
        }
        foreach (var letter in ShortOptions())
        {
            Assert.True(Regex.IsMatch(usage, @"(?<![a-z-])-" + letter + @"(?![a-z-])"), $"the usage text does not list -{letter}");
        }
    }

    [Fact]
    public void The_usage_text_says_what_the_options_stand_for()
    {
        // However the text is wrapped, so that re-wrapping a line is not a test change.
        var usage = Regex.Replace(Run(["--help"]).Out, @"\s+", " ");

        Assert.Contains("NAME ...", usage); // the positional argument
        foreach (var variable in new[] { "FB_DATABASE", "ISC_USER", "ISC_PASSWORD", "FB_ROLE", "FB_CHARSET", "FB_ISOLATION" })
        {
            Assert.Contains(variable, usage);
        }
        Assert.Contains("numbered, plain, flat", usage);
        Assert.Contains("read-committed | read-consistency | snapshot", usage);
        // What the levels differ in, which the help has to say.
        Assert.Contains("snapshot gives one consistent view of the schema", usage);
        Assert.Contains("read-consistency (Firebird 4+) gives it per collection", usage);
        Assert.Contains("All are read-only and never wait on a lock", usage);
        Assert.Contains("collation, domain, exception, external-function, external_function, function, generator, "
            + "index, package, proc, procedure, role, sequence, table, trigger, udf, view", usage);
        Assert.Contains("Diagnostics always go to stderr.", usage);
        Assert.Contains("Exit codes: 0 success, 1 infrastructure failure, 2 usage error, 3 incomplete result.", usage);
    }

    public static TheoryData<string[]> VersionCommandLines => new()
    {
        { new[] { "--version" } },
        { new[] { "--vers" } },
        // --version ends the command line too, and nothing else on it is looked at.
        { new[] { "--version", "--force" } },
        { new[] { "--version", "--layout", "nope" } },
        { new[] { "-q", "--version" } },
    };

    [Theory]
    [MemberData(nameof(VersionCommandLines))]
    public void Version_prints_the_version_to_stdout_and_exits_0(string[] argv)
    {
        var r = Run(argv, Env(("FB_DATABASE", "x")));
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal($"fb-dump {Meta.Version}\n", r.Out);
        Assert.Equal("", r.Err);
    }

    // ---- what cannot be used: exit 2, one line on stderr, nothing on stdout ----

    [Theory]
    [InlineData(new[] { "--bogus" }, "[ERROR] unrecognized arguments: \"--bogus\"\n")]
    [InlineData(new[] { "-d" }, "[ERROR] --database expects a value\n")]
    // A refusal on the command line comes before --help is reached.
    [InlineData(new[] { "-qv", "--help" }, "[ERROR] --verbose cannot be used with --quiet\n")]
    public void A_command_line_that_cannot_be_read_exits_with_the_usage_code(string[] argv, string err)
    {
        var r = Run(argv);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(err, r.Err);
    }

    [Theory]
    [InlineData(new[] { "--force" }, "[ERROR] --force applies to --out only\n")]
    [InlineData(new[] { "--list", "A" }, "[ERROR] --list cannot be combined with object names\n")]
    [InlineData(new[] { "--type", "table" }, "[ERROR] no database given: use --database or set FB_DATABASE\n")]
    [InlineData(new[] { "--include", "A", "NAME" }, "[ERROR] --include/--exclude cannot be combined with object names\n")]
    // The targeted export's escape hatch does not exist: partial is the full dump's alone.
    [InlineData(new[] { "--allow-partial", "A" }, "[ERROR] --allow-partial applies to the full dump only\n")]
    // The rules are checked before the layout is read and before --print-layout is honoured.
    [InlineData(new[] { "--print-layout", "--force" }, "[ERROR] --force applies to --out only\n")]
    [InlineData(new[] { "--print-layout", "--layout", "nope", "--force" },
        "[ERROR] --force applies to --out only\n")]
    // An error is reported under --quiet as well.
    [InlineData(new[] { "-q", "--print-layout", "--force" }, "[ERROR] --force applies to --out only\n")]
    public void A_broken_rule_of_combination_exits_with_the_usage_code(string[] argv, string err)
    {
        var r = Run(argv);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(err, r.Err);
    }

    [Fact]
    public void Diagnostics_go_to_the_error_writer_run_was_given()
    {
        // The Log is process-wide; Run routes it to the stderr it was given, wherever it went before.
        var decoy = new StringWriter();
        Log.SetWriter(decoy);

        var r = Run(["--force"]);
        Assert.Equal("[ERROR] --force applies to --out only\n", r.Err);
        // A parser refusal takes the same way: one format, one writer.
        Assert.Equal("[ERROR] unrecognized arguments: \"--bogus\"\n", Run(["--bogus"]).Err);
        Assert.Equal("", decoy.ToString());
    }

    // ---- --print-layout: the layout on stdout, and no database ----

    [Theory]
    [InlineData(null, "numbered")]
    [InlineData("numbered", "numbered")]
    [InlineData("plain", "plain")]
    [InlineData("flat", "flat")]
    public void Print_layout_writes_the_effective_layout_to_stdout_and_exits_0(string? layout, string preset)
    {
        string[] argv = layout is null ? ["--print-layout"] : ["--print-layout", "--layout", layout];
        var r = Run(argv); // no database on the command line, none in the environment
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(Layout.Preset(preset).ToToml(), r.Out);
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void Print_layout_is_the_canonical_manifest_with_one_closing_newline()
    {
        var r = Run(["--print-layout"]);
        Assert.StartsWith("version = 1\n\n[dirs]\n", r.Out);
        Assert.EndsWith("trigger = \"13_TRIGGERS\"\n", r.Out);
        Assert.Equal(Layout.Preset("numbered").ToToml(), r.Out);
    }

    [Fact]
    public void The_same_command_line_gives_the_same_stdout_every_time()
    {
        var first = Run(["--print-layout", "--layout", "plain"]).Out;
        Assert.Equal(first, Run(["--print-layout", "--layout", "plain"]).Out);
        Assert.Equal(first, Run(["-q", "--layout", "plain", "--print-layout"]).Out);
    }

    [Fact]
    public void Print_layout_needs_no_database_and_resolves_no_setting()
    {
        // The connection settings are never resolved: an environment that would be refused passes.
        var r = Run(["--print-layout", "-d", "DSN", "--isolation", "snapshot"],
            Env(("FB_ISOLATION", "bogus"), ("FB_CHARSET", " ")));
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(Layout.Preset("numbered").ToToml(), r.Out);
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void Print_layout_reads_a_layout_file_and_prints_it_in_the_canonical_form()
    {
        using var dir = new TempDirectory();
        var custom = dir.Write("custom.toml",
            "base = \"plain\"\n[dirs]\ntable = \"Tables\"\n[files]\nindex = \"{name}.index.sql\"\n");

        var r = Run(["--print-layout", "--layout", custom]);
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(LayoutLoader.FromToml(File.ReadAllText(custom), custom).ToToml(), r.Out);
        Assert.Equal("", r.Err);

        // What was printed is a layout file in its own right: printed again, it gives the same text.
        var again = dir.Write("again.toml", r.Out);
        Assert.Equal(r.Out, Run(["--print-layout", "--layout", again]).Out);
    }

    [Fact]
    public void A_layout_that_cannot_be_read_exits_with_the_usage_code_before_anything_is_printed()
    {
        using var dir = new TempDirectory();
        var bad = dir.Write("bad.toml", "version = 2\n");
        var missing = dir.File("missing.toml");

        // Before --print-layout is honoured, a database named or not.
        var r = Run(["--print-layout", "--layout", "nope", "-d", "DSN"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal("[ERROR] layout \"nope\"" + NotALayout, r.Err);

        r = Run(["--print-layout", "--layout", bad]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal($"[ERROR] {bad}: layout version must be the integer 1, not 2\n", r.Err);

        // And before the connection settings: the bad layout is reported, not the missing database.
        r = Run(["--layout", missing]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal($"[ERROR] layout \"{missing}\"{NotALayout}", r.Err);
    }

    // ---- the password: asked only by a run that resolves its connection settings ----

    public static TheoryData<string[], ExitCode> EndsBeforeTheSettingsAreResolved => new()
    {
        // --help and --version end the command line; --print-layout answers before any setting is
        // resolved; an unreadable command line ends at the parser; every settings refusal (the bare
        // command line, the fallback equal to the charset, an unknown isolation or charset) is thrown
        // while the settings are built, before the password is asked; the rules of combination, a
        // layout, a config file and a broken filter glob are refused by the steps that precede it.
        { new[] { "--help" }, ExitCode.Success },
        { new[] { "--version" }, ExitCode.Success },
        { new[] { "--print-layout" }, ExitCode.Success },
        { new[] { "--bogus" }, ExitCode.Usage },
        { new string[0], ExitCode.Usage },
        { new[] { "-qv" }, ExitCode.Usage },
        { new[] { "--layout", "nope" }, ExitCode.Usage },
        { new[] { "--config", "/nowhere/fb-dump.toml" }, ExitCode.Usage },
        { new[] { "-d", "DSN", "--charset", "UTF8", "--fallback-charset", "UTF8" }, ExitCode.Usage },
        { new[] { "-d", "DSN", "--isolation", "bogus-iso" }, ExitCode.Usage },
        { new[] { "-d", "DSN", "--include", "[" }, ExitCode.Usage },
        { new[] { "-d", "DSN", "--charset", "NOPE" }, ExitCode.Usage },
    };

    [Theory]
    [MemberData(nameof(EndsBeforeTheSettingsAreResolved))]
    public void A_run_that_ends_before_its_settings_are_resolved_asks_no_password(string[] argv, ExitCode code)
    {
        var asked = 0;
        var r = Run(argv, password: () => { asked++; return "typed"; });
        Assert.Equal(code, r.Code);
        Assert.True(asked == 0, $"the password was asked {asked} time(s) for {string.Join(" ", argv)}");
    }

    // A doomed --out is a refusal of the target, checked before anything else needs the machine:
    // the question must not stand in front of it.
    [Fact]
    public void A_doomed_out_is_refused_without_asking_for_the_password()
    {
        using var dir = new TempDirectory();
        var file = dir.Write("a-file", "not a directory\n");
        var asked = 0;
        var r = Run(["-d", "DSN", "-o", file], password: () => { asked++; return "typed"; });
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.True(asked == 0, $"the password was asked {asked} time(s) for a doomed --out");
        Assert.Contains("exists and is not a directory", r.Err);
    }

    // ---- the layout of a targeted export is the one recorded in the tree ----

    [Fact]
    public void A_targeted_export_prints_the_layout_recorded_in_the_tree()
    {
        using var tree = new TempDirectory();
        tree.Write(Layout.ManifestName, Layout.Preset("flat").ToToml());
        var flat = Layout.Preset("flat").ToToml();

        // With object names and --out, the tree's own layout is the effective one — --layout or not.
        Assert.Equal(flat, Run(["--print-layout", "A", "-o", tree.Path]).Out);
        Assert.Equal(flat, Run(["--print-layout", "A", "-o", tree.Path, "--layout", "flat"]).Out);
        // A full dump rebuilds the tree: the layout asked for is the one printed.
        Assert.Equal(Layout.Preset("plain").ToToml(),
            Run(["--print-layout", "-o", tree.Path, "--layout", "plain"]).Out);
        Assert.Equal(Layout.Preset("numbered").ToToml(), Run(["--print-layout", "-o", tree.Path]).Out);
    }

    [Fact]
    public void An_explicit_layout_that_differs_from_the_one_recorded_in_the_tree_is_a_usage_error()
    {
        using var tree = new TempDirectory();
        tree.Write(Layout.ManifestName, Layout.Preset("flat").ToToml());
        var manifest = Path.Combine(tree.Path, Layout.ManifestName);
        var err = $"[ERROR] --layout differs from the layout recorded in {manifest}; "
            + "drop --layout to reuse it, or run a full dump to rebuild the tree\n";

        var r = Run(["--print-layout", "A", "-o", tree.Path, "--layout", "plain"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(err, r.Err);

        // --force does not suspend the check, and a dump is refused the same way.
        r = Run(["--layout", "plain", "A", "-o", tree.Path, "--force"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal(err, r.Err);
        r = Run(["-d", "DSN", "A", "-o", tree.Path, "--layout", "plain"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal(err, r.Err);
    }

    [Fact]
    public void An_explicit_layout_is_read_before_the_trees_manifest()
    {
        using var tree = new TempDirectory();
        tree.Write(Layout.ManifestName, "version = 2\n"); // a manifest that cannot be read

        // Whichever is read first is the one refused: --layout, even where the tree's manifest is bad too.
        var r = Run(["--print-layout", "A", "-o", tree.Path, "--layout", "nope"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal("[ERROR] layout \"nope\"" + NotALayout, r.Err);

        // And a valid manifest does not excuse a --layout that cannot be read.
        tree.Write(Layout.ManifestName, Layout.Preset("flat").ToToml());
        Assert.Equal("[ERROR] layout \"nope\"" + NotALayout, Run(["--print-layout", "A", "-o", tree.Path, "--layout", "nope"]).Err);
    }

    [Fact]
    public void A_manifest_that_cannot_be_read_is_a_usage_error()
    {
        using var tree = new TempDirectory();
        var manifest = tree.Write(Layout.ManifestName, "version = 2\n");

        var r = Run(["--print-layout", "A", "-o", tree.Path]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal($"[ERROR] {manifest}: layout version must be the integer 1, not 2\n", r.Err);
    }

    [Fact]
    public void A_tree_without_a_manifest_does_not_decide_the_layout()
    {
        using var tree = new TempDirectory(); // empty — and a directory that does not exist at all
        var nowhere = tree.File("nowhere");
        var numbered = Layout.Preset("numbered").ToToml();

        Assert.Equal(numbered, Run(["--print-layout", "A", "-o", tree.Path]).Out);
        Assert.Equal(numbered, Run(["--print-layout", "A", "-o", nowhere]).Out);
        Assert.Equal(Layout.Preset("flat").ToToml(),
            Run(["--print-layout", "A", "-o", nowhere, "--layout", "flat"]).Out);
    }

    // ---- the connection settings: flags first, then the environment ----

    public static TheoryData<string[]> NoDatabaseCommandLines => new()
    {
        { new string[0] },
        { new[] { "--list" } },
        { new[] { "--", "A" } },
        { new[] { "-q" } },
        { new[] { "-o", "out", "--force", "--allow-partial" } },
    };

    [Theory]
    [MemberData(nameof(NoDatabaseCommandLines))]
    public void A_dump_without_a_database_exits_with_the_usage_code_and_names_FB_DATABASE(string[] argv)
    {
        var r = Run(argv);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(NoDatabase, r.Err);

        // An empty or blank value in the environment names no database either.
        r = Run(argv, Env(("FB_DATABASE", "")));
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal(NoDatabase, r.Err);
        r = Run(["-d", " "], Env(("FB_DATABASE", "  ")));
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal(NoDatabase, r.Err);
    }

    [Fact]
    public void A_refused_connection_setting_exits_with_the_usage_code()
    {
        var r = Run(["-d", "DSN"], Env(("FB_ISOLATION", "repeatable-read")));
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(
            "[ERROR] unknown isolation \"repeatable-read\"; choose from read-committed, read-consistency, snapshot\n",
            r.Err);

        r = Run(["-d", "DSN", "--charset", "utf8", "--fallback-charset", "UTF-8"]);
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("[ERROR] --fallback-charset must differ from --charset\n", r.Err);
    }

    // ---- what needs a database: the target is checked before anything connects ----
    // A run that names a database is not stopped by a stub any more — it connects, over the seam
    // (CliDumpTests). What is still pin-able offline is the first decision after the settings: a
    // target the precheck refuses ends the run in milliseconds, before any connection is made.

    [Fact]
    public void A_target_the_precheck_refuses_ends_the_run_before_anything_connects()
    {
        using var dir = new TempDirectory();
        var file = dir.Write("a-file", "not a directory\n");

        // The full dump and the targeted export are refused alike; --verbose makes no difference.
        foreach (var argv in new[]
                 {
                     new[] { "-d", "DSN", "-o", file },
                     new[] { "-v", "-d", "DSN", "-o", file },
                     new[] { "-d", "DSN", "--type", "table", "A", "-o", file },
                 })
        {
            var r = Run(argv, Env(("FB_DATABASE", "envdb")));
            Assert.Equal(ExitCode.Infrastructure, r.Code);
            Assert.Equal("", r.Out);
            Assert.Equal($"[ERROR] {file} exists and is not a directory\n", r.Err);
        }

        // The target is decided before the settings: a doomed --out refuses first, with no password
        // question in front of it — the refused setting is never reached here.
        var asked = 0;
        var refused = Run(["-o", file], Env(("FB_ISOLATION", "repeatable-read")), password: () => { asked++; return "typed"; });
        Assert.Equal(ExitCode.Infrastructure, refused.Code);
        Assert.True(asked == 0, "the password was asked for a doomed --out");
    }

    [Fact]
    public void A_dump_refused_at_the_target_writes_nothing()
    {
        using var dir = new TempDirectory();
        var file = dir.Write("a-file", "not a directory\n");

        var r = Run(["-d", "DSN", "-o", file, "--force", "--allow-partial", "-q"]);
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal($"[ERROR] {file} exists and is not a directory\n", r.Err); // under --quiet too: the reason for the code
        Assert.Equal([Path.GetFileName(file)], // the refused file stands; nothing else was made
            Directory.GetFileSystemEntries(dir.Path).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void Quiet_and_verbose_set_how_much_is_reported()
    {
        var w = new StringWriter();
        Run(["-q", "--print-layout"]);
        Log.SetWriter(w);
        Log.Info("not shown");
        Log.Error("shown");
        Assert.Equal("[ERROR] shown\n", w.ToString());

        Run(["-v", "--print-layout"]);
        w.GetStringBuilder().Clear();
        Log.SetWriter(w); // the run routed the Log to its own stderr again
        Log.Debug("shown");
        Assert.Equal("[DEBUG] shown\n", w.ToString());
    }

    // ---- anything else: exit 1, and still one line on stderr ----

    [Fact]
    public void A_failure_that_is_nobody_of_the_users_exits_with_the_infrastructure_code_and_names_its_type()
    {
        // stdout that cannot be written to — a closed pipe — is neither a usage error nor a crash.
        var stderr = new StringWriter();
        var code = Cli.Run(["--help"], NoEnv, new ThrowingWriter("stdout is gone"), stderr);
        Assert.Equal(ExitCode.Infrastructure, code);
        Assert.Equal("[ERROR] IOException: stdout is gone\n", stderr.ToString());
    }

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "-v" }, true)]
    [InlineData(new[] { "-q" }, false)]
    public void An_unexpected_failure_leaves_its_trace_only_under_verbose(string[] levelSwitch, bool traced)
    {
        var stderr = new StringWriter();
        var code = Cli.Run([.. levelSwitch, "--print-layout"], NoEnv, new ThrowingWriter("stdout is gone"), stderr);
        const string error = "[ERROR] IOException: stdout is gone\n";
        Assert.Equal(ExitCode.Infrastructure, code);
        Assert.StartsWith(error, stderr.ToString());
        if (!traced)
        {
            Assert.Equal(error, stderr.ToString());
            return;
        }

        // The exception as text: its type and its message, then the frames — the first names where it
        // was thrown. It follows the error line, which is the reason for the exit code.
        var trace = stderr.ToString()[error.Length..];
        Assert.StartsWith("[DEBUG] System.IO.IOException: stdout is gone\n   at ", trace);
        Assert.Contains("FirebirdDumpSchema.Cli.", trace);
    }

    [Theory]
    [InlineData(new[] { "--force" }, ExitCode.Usage)] // the rules of combination
    [InlineData(new[] { "--bogus" }, ExitCode.Usage)] // the parser: its refusal carries the same code
    [InlineData(new[] { "-d" }, ExitCode.Usage)]
    public void The_exit_code_comes_out_even_when_stderr_is_gone(string[] argv, ExitCode code)
    {
        // A script reads the exit code; a stderr pipe that closed must not turn a refusal into a crash
        // — nor into the infrastructure code, whichever part of the run refused.
        Assert.Equal(code, Cli.Run(argv, NoEnv, new StringWriter(), new ThrowingWriter("stderr is gone")));
    }

    [Fact]
    public void The_exit_code_comes_out_even_when_both_streams_are_gone()
    {
        Assert.Equal(ExitCode.Infrastructure,
            Cli.Run(["--help"], NoEnv, new ThrowingWriter("stdout is gone"), new ThrowingWriter("stderr is gone")));
        Assert.Equal(ExitCode.Usage,
            Cli.Run(["--bogus"], NoEnv, new ThrowingWriter("stdout is gone"), new ThrowingWriter("stderr is gone")));
    }

    // ---- line endings ----

    public static TheoryData<string[]> StreamCases => new()
    {
        { new[] { "--help" } },
        { new[] { "--version" } },
        { new[] { "--print-layout" } },
        { new[] { "--print-layout", "--layout", "flat" } },
        { new[] { "--bogus" } },
        { new[] { "--force" } },
        { new[] { "--print-layout", "--layout", "nope" } },
        { new string[0] },
        // The dump's own streams are CliDumpTests': it reaches no socket.
    };

    [Theory]
    [MemberData(nameof(StreamCases))]
    public void Neither_stream_carries_a_carriage_return(string[] argv)
    {
        var r = Run(argv);
        Assert.DoesNotContain('\r', r.Out);
        Assert.DoesNotContain('\r', r.Err);
    }

    // ---- helpers ----

    static readonly IReadOnlyDictionary<string, string?> NoEnv = new Dictionary<string, string?>();

    static IReadOnlyDictionary<string, string?> Env(params (string Key, string? Value)[] pairs)
    {
        var env = new Dictionary<string, string?>();
        foreach (var (key, value) in pairs)
        {
            env[key] = value;
        }
        return env;
    }

    sealed record Result(ExitCode Code, string Out, string Err);

    // One run with its own streams; the environment is the one given, never the process's. The
    // password arrives as the provider the run may ask — the seam that watches whether it did.
    static Result Run(string[] argv, IReadOnlyDictionary<string, string?>? env = null, Func<string?>? password = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(argv, env ?? NoEnv, stdout, stderr, password);
        return new(code, stdout.ToString(), stderr.ToString());
    }

    const string Letters = "abcdefghijklmnopqrstuvwxyz";

    // The message a command line is refused with, or null when it parses.
    static string? Refusal(string[] argv)
    {
        try
        {
            ArgParser.Parse(argv);
            return null;
        }
        catch (UsageException ex)
        {
            return ex.Message;
        }
    }

    // Every long option the parser knows, read off what it answers to one letter after "--": a letter
    // that fits several options is refused with their names; one that fits a single option is refused
    // with that option's name when it is left without the value it needs — or given one it takes none of.
    static string[] LongOptions()
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var letter in Letters)
        {
            var probe = "--" + letter;
            foreach (var refusal in new[] { Refusal([probe]), Refusal([probe + "=1"]) })
            {
                if (refusal is null)
                {
                    continue;
                }
                foreach (Match match in Regex.Matches(refusal, @"--[a-z][a-z-]*"))
                {
                    if (match.Value != probe) // the probe itself is named when nothing fits it
                    {
                        names.Add(match.Value[2..]);
                    }
                }
            }
        }
        return names.ToArray();
    }

    // The short options, by letter: one is known when "-x" is not unrecognized.
    static string[] ShortOptions() =>
        Letters.Where(letter => Refusal(["-" + letter]) != $"unrecognized arguments: \"-{letter}\"")
            .Select(letter => letter.ToString())
            .ToArray();
}
