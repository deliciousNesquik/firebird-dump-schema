// Static Log state (writer + level) is shared by all tests, so test collections must never run in parallel.
[assembly: Xunit.v3.ParallelizationAttribute(Mode = Xunit.Sdk.ParallelMode.None)]

namespace FbDump.Tests;

public class LogTests
{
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
    public void Exit_codes_match_python() =>
        Assert.Equal(new[] { 0, 1, 2, 3 },
            new[] { (int)ExitCode.Success, (int)ExitCode.Infrastructure, (int)ExitCode.Usage, (int)ExitCode.Incomplete });
}
