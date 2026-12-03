namespace FirebirdDumpSchema.Tests;

/// <summary>A scratch directory that exists for the body of one test and is deleted with everything in it.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fb-dump-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>The full path of a file called <paramref name="name"/> in the directory (it need not exist yet).</summary>
    public string File(string name) => System.IO.Path.Combine(Path, name);

    public string Write(string name, string text)
    {
        var file = File(name);
        System.IO.File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
        return file;
    }

    public string Copy(string source, string name)
    {
        var file = File(name);
        System.IO.File.Copy(source, file);
        return file;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
