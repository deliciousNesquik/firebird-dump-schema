using System.Diagnostics;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// The fb-dump built next to this test assembly: the project reference builds it with every build of
/// the tests. Found on disk, built when it is not there, and null when neither works.
/// </summary>
internal static class BuiltBinary
{
    /// <summary>The executable's path, or null when there is none and none could be built.</summary>
    public static async Task<string?> FindAsync()
    {
        if (Locate() is { } found)
        {
            return found;
        }
        if (RepoRoot() is { } root)
        {
            await Build(root);
            return Locate();
        }
        return null;
    }

    // The output directory that mirrors this assembly's own — bin/Debug/net10.0 is built for both at
    // once — and failing that, the newest fb-dump anywhere under src/FirebirdDumpSchema/bin.
    static string? Locate()
    {
        if (Mirror() is { } mirror && File.Exists(mirror))
        {
            return mirror;
        }
        if (RepoRoot() is not { } root || !Directory.Exists(Path.Combine(root, "src", "FirebirdDumpSchema", "bin")))
        {
            return null;
        }
        return new DirectoryInfo(Path.Combine(root, "src", "FirebirdDumpSchema", "bin"))
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => file.Name is "fb-dump" or "fb-dump.exe")
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Select(file => file.FullName)
            .FirstOrDefault();
    }

    // tests/FirebirdDumpSchema.Tests/bin/Debug/net10.0/ has its counterpart in src/FirebirdDumpSchema/bin/Debug/net10.0/.
    static string? Mirror()
    {
        if (RepoRoot() is not { } root)
        {
            return null;
        }
        var parts = AppContext.BaseDirectory.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var bin = Array.LastIndexOf(parts, "bin");
        if (bin < 0)
        {
            return null;
        }
        var underBin = Path.Combine(parts[(bin + 1)..]);
        return Path.Combine(root, "src", "FirebirdDumpSchema", "bin", underBin, FileName);
    }

    // The directory that holds src/FirebirdDumpSchema/FirebirdDumpSchema.csproj: upwards from this assembly, then from the
    // working directory. Null when neither is inside the repository.
    static string? RepoRoot() => Up(AppContext.BaseDirectory) ?? Up(Directory.GetCurrentDirectory());

    static string? Up(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FirebirdDumpSchema", "FirebirdDumpSchema.csproj")))
            {
                return dir.FullName;
            }
        }
        return null;
    }

    static string FileName => OperatingSystem.IsWindows() ? "fb-dump.exe" : "fb-dump";

    // Builds the product once, quietly, for the case of tests run without what was built beside them.
    // When the build cannot run or does not finish in time, nothing is: the caller reports the binary
    // as missing.
    static async Task Build(string root)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(Path.Combine(root, "src", "FirebirdDumpSchema", "FirebirdDumpSchema.csproj"));
            start.ArgumentList.Add("--nologo");
            start.ArgumentList.Add("--verbosity");
            start.ArgumentList.Add("quiet");
            using var build = Process.Start(start);
            if (build is null)
            {
                return;
            }
            var output = build.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = await build.StandardError.ReadToEndAsync(timeout.Token);
            await build.WaitForExitAsync(timeout.Token);
            await output;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or IOException)
        {
            // Nothing was built.
        }
    }
}
