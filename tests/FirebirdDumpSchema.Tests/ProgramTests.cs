using System.Diagnostics;
using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// Program.cs as a process: the product built beside this assembly, run for real. The entry point is
/// the one place the console is wired — stdout as UTF-8 without a BOM, the exit code as a number — and
/// nothing that runs in process can see whether it is wired right.
/// </summary>
public class ProgramTests : IDisposable
{
    // The expected output comes from Cli.Run, which routes the process-wide Log; the scope puts it back.
    readonly LogScope log = new();

    public void Dispose() => log.Dispose();

    // ---- stdout, as bytes ----

    // The two commands that print and exit before anything is checked: short, and all of stdout.
    public static TheoryData<string[]> DataCommandLines => new()
    {
        { new[] { "--version" } },
        { new[] { "--print-layout" } },
    };

    [Theory]
    [MemberData(nameof(DataCommandLines))]
    public async Task The_process_exits_0_and_stdout_is_UTF8_without_BOM_and_ends_in_one_LF(string[] argv)
    {
        using var scratch = new TempDirectory();
        var run = await StartBuilt(argv, scratch.Path);

        Assert.Equal(0, run.Code);
        Assert.Equal("", run.Stderr);
        var stdout = Encoding.UTF8.GetString(run.Stdout);
        Assert.Equal(InProcess(argv).Out, stdout); // Program.cs adds nothing to what Cli.Run writes

        Assert.False(run.Stdout.AsSpan(0, 3).SequenceEqual("\uFEFF"u8), "stdout starts with a BOM");
        Assert.EndsWith("\n", stdout);
        Assert.False(stdout.EndsWith("\n\n", StringComparison.Ordinal), "stdout ends in a blank line");
        Assert.DoesNotContain('\r', stdout);
    }

    // ---- the exit code, and the streams split ----

    // The exit code of a run that does not reach a database: every refusal short of one. The dump's
    // own code, at the target refusal, is the fact below.
    [Theory]
    [InlineData(new[] { "--help" }, 0)]
    [InlineData(new[] { "--bogus" }, 2)]
    [InlineData(new[] { "--force" }, 2)]
    public async Task The_exit_code_is_the_process_exit_code(string[] argv, int code)
    {
        using var scratch = new TempDirectory();
        var run = await StartBuilt(argv, scratch.Path);
        var expected = InProcess(argv);

        Assert.Equal(code, run.Code);
        Assert.Equal(expected.Code, (ExitCode)run.Code);
        Assert.Equal(expected.Out, Encoding.UTF8.GetString(run.Stdout));
        Assert.Equal(expected.Err, run.Stderr);
    }

    [Fact]
    public async Task The_dump_whose_target_is_refused_exits_1_and_touches_nothing()
    {
        // Offline the same way the in-process tests are: the foreign target is refused before any
        // connection is made, so the built binary reaches no socket either.
        using var scratch = new TempDirectory();
        var foreign = Path.Combine(scratch.Path, "foreign");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "precious.txt"), "keep\n");

        var argv = new[] { "-d", "DSN", "-o", foreign };
        var run = await StartBuilt(argv, scratch.Path);
        var expected = InProcess(argv);

        Assert.Equal(1, run.Code);
        Assert.Equal("", Encoding.UTF8.GetString(run.Stdout));
        Assert.Equal(expected.Err, run.Stderr);
        // One [ERROR] line: the precheck refusal, folded to a single line on stderr.
        Assert.StartsWith("[ERROR] ", run.Stderr);
        Assert.Equal(1, run.Stderr.Count(ch => ch == '\n'));
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(foreign, "precious.txt")));
    }

    // ---- helpers ----

    const string NotBuilt =
        "fb-dump was not found under src/FirebirdDumpSchema/bin and `dotnet build` did not produce it: run `dotnet build`, then the tests";

    // The product built beside this assembly, run once on argv. The test is skipped, saying why, when
    // there is none.
    static async Task<Run> StartBuilt(string[] argv, string workingDirectory)
    {
        if (await BuiltBinary.FindAsync() is not { } binary)
        {
            Assert.Skip(NotBuilt);
            throw new InvalidOperationException("unreachable: Assert.Skip does not return");
        }
        return await Start(binary, argv, workingDirectory);
    }

    sealed record Run(int Code, byte[] Stdout, string Stderr);

    static readonly IReadOnlyDictionary<string, string?> NoEnv = new Dictionary<string, string?>();

    // What the same command line gives in process.
    static (ExitCode Code, string Out, string Err) InProcess(string[] argv)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(argv, NoEnv, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    // The connection settings fb-dump reads from the environment: not this shell's business here.
    static readonly string[] Settings =
        [Config.EnvDatabase, Config.EnvCharset, Config.EnvUser, Config.EnvPassword, Config.EnvRole, Config.EnvIsolation];

    // One invocation with both streams drained as bytes while it runs; one that does not end is killed.
    static async Task<Run> Start(string binary, string[] argv, string workingDirectory)
    {
        var start = new ProcessStartInfo(binary)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in argv)
        {
            start.ArgumentList.Add(arg);
        }
        foreach (var variable in Settings)
        {
            start.Environment.Remove(variable);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("fb-dump did not start.");
        var stdout = new MemoryStream();
        var stderr = new MemoryStream();
        try
        {
            var outTask = process.StandardOutput.BaseStream.CopyToAsync(stdout, timeout.Token);
            var errTask = process.StandardError.BaseStream.CopyToAsync(stderr, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(outTask, errTask);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.Fail("fb-dump did not exit within 60 s");
        }
        return new(process.ExitCode, stdout.ToArray(), Encoding.UTF8.GetString(stderr.ToArray()));
    }
}
