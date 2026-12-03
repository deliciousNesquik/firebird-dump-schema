using System.Globalization;

namespace FirebirdDumpSchema;

/// <summary>
/// One walk's result: everything written and everything not. The artifacts are the run's output in walk
/// order — a skipped object's are absent from it; the skips say what the catalog had and the output
/// lacks, an object whose generator threw and a privilege row the grants layer could not write, both
/// kinds tainting the run (<see cref="ExitCode.Incomplete"/>). The script and the tree are the two
/// views over the artifact list — pure functions of it, so one run never walks twice (<see
/// cref="Collector.Walk"/> owns the warnings, and they are emitted once).
/// </summary>
public sealed class Dump
{
    // The walk's bunches, each with the name it failed by: Files()' claim check names both owners of a
    // path collision, and that is more than the flat list can say.
    readonly IReadOnlyList<(string Owner, IReadOnlyList<Artifact> Artifacts)> bunches;
    readonly IReadOnlyList<Artifact> artifacts;
    readonly IReadOnlyList<Skip> objectsSkipped;
    readonly IReadOnlyList<Skip> rowsSkipped;

    internal Dump(IReadOnlyList<(string Owner, IReadOnlyList<Artifact> Artifacts)> bunches,
        IReadOnlyList<Skip> objectsSkipped, IReadOnlyList<Skip> rowsSkipped)
    {
        this.bunches = bunches;
        this.artifacts = bunches.SelectMany(bunch => bunch.Artifacts).ToList();
        this.objectsSkipped = objectsSkipped.ToList();
        // The context's list is copied at the walk's end: the walk is over, and the dump does not
        // change when the context does (a context is built per walk — see Collector.Walk).
        this.rowsSkipped = rowsSkipped.ToList();
    }

    /// <summary>Every artifact of the walk, in walk order; a skipped object's are absent.</summary>
    public IReadOnlyList<Artifact> Artifacts => artifacts;

    /// <summary>The walk's catch: a generator threw, the object's file is absent.</summary>
    public IReadOnlyList<Skip> ObjectsSkipped => objectsSkipped;

    /// <summary>The context's: a privilege row the grants layer could not write.</summary>
    public IReadOnlyList<Skip> RowsSkipped => rowsSkipped;

    /// <summary>Whether nothing is missing — the run's exit is <see cref="ExitCode.Success"/>'s to give.</summary>
    public bool Complete => ObjectsSkipped.Count == 0 && RowsSkipped.Count == 0;

    /// <summary>
    /// The incomplete result in one line, for the run's own summary: "" when complete; "1 object(s)
    /// skipped", "2 privilege skip(s) not dumped", or both joined by "; ". The privilege records are
    /// per grantee-group / per aggregate, not per row — the true row counts live in each
    /// <see cref="Skip.Why"/> and on stderr.
    /// </summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (objectsSkipped.Count > 0)
        {
            // Invariant digits: the counts are numbers, and this line is written like any other.
            parts.Add($"{objectsSkipped.Count.ToString(CultureInfo.InvariantCulture)} object(s) skipped");
        }
        if (rowsSkipped.Count > 0)
        {
            parts.Add($"{rowsSkipped.Count.ToString(CultureInfo.InvariantCulture)} privilege skip(s) not dumped");
        }
        return string.Join("; ", parts);
    }

    /// <summary>
    /// The tree view: every file, in walk order, as its path and its rendered content. A bunch claims
    /// its paths before any of it is grouped, so two objects whose paths differ in case only refuse
    /// the tree with a <see cref="CollectorException"/> and nothing grouped; one object's bunch claims
    /// its file once, however many of its statements share it — a table's and its constraints' do. A
    /// file's content is its statements as <see cref="Renderer.Render"/> writes them — one document,
    /// terminators and SET TERM blocks in, LF endings — in the file's own order: the tree keeps each
    /// object's order; only the single script sorts by phase, and that is no file's.
    /// </summary>
    /// <exception cref="CollectorException">Two objects' file paths differ in case only.</exception>
    public IReadOnlyList<(string Path, string Content)> Files()
    {
        var files = new List<(string Path, List<Statement> Statements)>();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        var claims = new Dictionary<string, (string Path, string Owner)>(StringComparer.Ordinal);

        foreach (var (owner, artifacts) in bunches)
        {
            var paths = artifacts.Select(a => a.Path).Distinct(StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                var key = path.ToLowerInvariant();
                if (claims.TryGetValue(key, out var claim))
                {
                    throw new CollectorException(
                        $"{claim.Owner} and {owner} both write \"{claim.Path}\" and \"{path}\": file paths compare case-insensitively (ADR-0002)");
                }
            }
            foreach (var path in paths)
            {
                claims[path.ToLowerInvariant()] = (path, owner);
            }
            foreach (var artifact in artifacts)
            {
                if (!at.TryGetValue(artifact.Path, out var index))
                {
                    files.Add((artifact.Path, []));
                    at[artifact.Path] = files.Count - 1;
                    index = files.Count - 1;
                }
                files[index].Statements.Add(new Statement(artifact.Sql, artifact.Psql));
            }
        }
        return files.Select(file => (file.Path, Renderer.Render(file.Statements))).ToList();
    }

    /// <summary>The script view: the artifacts sorted by phase — stable, so the walk's order keeps — rendered as one document.</summary>
    public string Script() => Collector.Script(artifacts);
}
