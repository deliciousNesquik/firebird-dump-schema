using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Stdout.Open"/>: the writer the entry point hands <see cref="Cli.Run"/> for stdout. The case it
/// exists for — a console whose stdout cannot be opened — only the NativeAOT runtime produces: there the
/// open itself fails, before the run begins. Under CoreCLR the open succeeds and the write fails inside
/// the run, which was always reported (CliTests, a stdout that cannot be written to). So the failing open
/// is a function that throws here, and the NativeAOT binary is probed as a process for the acceptance.
/// Nothing in this class is red first.
/// </summary>
public class StdoutTests : IDisposable
{
    // The last two tests run Cli.Run, which routes the process-wide Log; the scope puts it back.
    readonly LogScope log = new();

    public void Dispose() => log.Dispose();

    [Fact]
    public void An_open_stream_is_written_as_UTF8_without_a_BOM_and_flushed_as_it_goes()
    {
        var stream = new MemoryStream();
        var writer = Stdout.Open(() => stream);
        writer.Write("fb-dump 1.0.0\n");
        writer.Write("Таблица €");
        Assert.Equal(Encoding.UTF8.GetBytes("fb-dump 1.0.0\nТаблица €"), stream.ToArray()); // nothing was called but Write
    }

    [Fact]
    public void A_stream_that_cannot_be_opened_gives_a_writer_that_fails_every_write_with_that_exception()
    {
        var reason = new UnauthorizedAccessException("Access to the path is denied.");
        var writer = Stdout.Open(() => throw reason);

        Assert.Same(reason, Assert.Throws<UnauthorizedAccessException>(() => writer.Write("usage")));
        Assert.Same(reason, Assert.Throws<UnauthorizedAccessException>(() => writer.Write('u')));
        Assert.Same(reason, Assert.Throws<UnauthorizedAccessException>(() => writer.Write("usage".ToCharArray())));
        Assert.Same(reason, Assert.Throws<UnauthorizedAccessException>(() => writer.Write("usage".AsSpan())));
        Assert.Same(reason, Assert.Throws<UnauthorizedAccessException>(() => writer.WriteLine("usage")));
    }

    [Fact]
    public void The_kind_of_failure_is_not_chosen_in_advance()
    {
        // The entry point cannot know what the runtime throws for a stdout that will not open: no one
        // type is looked for.
        var reason = new IOException("Bad file descriptor");
        Assert.Same(reason, Assert.Throws<IOException>(() => Stdout.Open(() => throw reason).Write("x")));
    }

    [Theory]
    [InlineData(new[] { "--help" }, ExitCode.Infrastructure, "[ERROR] UnauthorizedAccessException: Access to the path is denied.\n")]
    [InlineData(new[] { "--version" }, ExitCode.Infrastructure, "[ERROR] UnauthorizedAccessException: Access to the path is denied.\n")]
    [InlineData(new[] { "--print-layout" }, ExitCode.Infrastructure, "[ERROR] UnauthorizedAccessException: Access to the path is denied.\n")]
    // What prints nothing to stdout never meets the stand-in: the usual code, the usual line.
    [InlineData(new[] { "--bogus" }, ExitCode.Usage, "[ERROR] unrecognized arguments: \"--bogus\"\n")]
    public void With_a_stdout_that_cannot_be_opened_a_run_reports_it_and_the_exit_codes_stand(string[] argv, ExitCode code, string err)
    {
        var stderr = new StringWriter();
        var stdout = Stdout.Open(() => throw new UnauthorizedAccessException("Access to the path is denied."));
        Assert.Equal(code, Cli.Run(argv, NoEnv, stdout, stderr));
        Assert.Equal(err, stderr.ToString());
    }

    [Fact]
    public void With_a_stdout_that_cannot_be_opened_a_run_whose_target_is_refused_prints_nothing()
    {
        // The dump is offline here the way every offline test is: its target is refused before any
        // connection is made, so no database is reached and stdout is never written to.
        using var dir = new TempDirectory();
        var file = dir.Write("a-file", "not a directory\n");
        var stderr = new StringWriter();
        var stdout = Stdout.Open(() => throw new UnauthorizedAccessException("Access to the path is denied."));

        Assert.Equal(ExitCode.Infrastructure, Cli.Run(["-d", "DSN", "-o", file], NoEnv, stdout, stderr));
        Assert.Equal($"[ERROR] {file} exists and is not a directory\n", stderr.ToString());
    }

    [Fact]
    public void Under_verbose_the_trace_of_the_failure_follows_the_line()
    {
        var stderr = new StringWriter();
        var stdout = Stdout.Open(() => throw new UnauthorizedAccessException("Access to the path is denied."));
        Assert.Equal(ExitCode.Infrastructure, Cli.Run(["-v", "--print-layout"], NoEnv, stdout, stderr));

        var text = stderr.ToString();
        Assert.StartsWith("[ERROR] UnauthorizedAccessException: Access to the path is denied.\n"
            + "[DEBUG] System.UnauthorizedAccessException: Access to the path is denied.\n   at ", text);
        Assert.Contains("FirebirdDumpSchema.Stdout.StandIn.Write", text); // where the write failed
        Assert.Contains("FirebirdDumpSchema.Cli.Decide", text); // and where it was asked for
    }

    static readonly IReadOnlyDictionary<string, string?> NoEnv = new Dictionary<string, string?>();
}
