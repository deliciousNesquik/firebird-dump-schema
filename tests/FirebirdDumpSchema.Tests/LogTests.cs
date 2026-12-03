namespace FirebirdDumpSchema.Tests;

public class LogTests : IDisposable
{
    // Every test here points the Log at its own writer and sets the level; the scope puts both back.
    readonly LogScope log = new();

    public void Dispose() => log.Dispose();

    [Fact]
    public void Info_goes_to_stderr_with_tag_and_newline()
    {
        var w = new StringWriter();
        Log.SetWriter(w);
        Log.SetLevel(Level.Normal);
        Log.Info("hello");
        Assert.Equal("[INFO] hello\n", w.ToString());
    }

    [Theory]
    [InlineData(Level.Quiet, "[ERROR] e\n")] // warnings/info/debug suppressed
    [InlineData(Level.Verbose, "[ERROR] e\n[WARNING] w\n[INFO] i\n[DEBUG] d\n")]
    public void Level_gates_output(Level level, string expected)
    {
        var w = new StringWriter();
        Log.SetWriter(w);
        Log.SetLevel(level);
        Log.Error("e");
        Log.Warning("w");
        Log.Info("i");
        Log.Debug("d");
        Assert.Equal(expected, w.ToString());
    }

    [Fact]
    public void The_log_is_at_its_defaults_when_a_test_starts()
    {
        // Nothing an earlier test did to the Log is left over: neither the level a row of this class
        // set nor the writer a run was given.
        Assert.Same(Console.Error, Log.Writer);
        Assert.Equal(Level.Normal, Log.Level);
    }

    [Fact]
    public void A_scope_puts_the_log_back_as_it_found_it()
    {
        var (writer, level) = (Log.Writer, Log.Level);
        using (new LogScope())
        {
            Log.SetWriter(new StringWriter());
            Log.SetLevel(Level.Verbose);
            Log.Debug("dirty");
        }
        Assert.Same(writer, Log.Writer);
        Assert.Equal(level, Log.Level);
    }

    [Fact]
    public void Exit_codes_are_success_infrastructure_usage_and_incomplete() =>
        Assert.Equal(new[] { 0, 1, 2, 3 },
            new[] { (int)ExitCode.Success, (int)ExitCode.Infrastructure, (int)ExitCode.Usage, (int)ExitCode.Incomplete });
}
