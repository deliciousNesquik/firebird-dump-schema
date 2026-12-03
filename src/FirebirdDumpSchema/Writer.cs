using System.Text;

namespace FirebirdDumpSchema;

/// <summary>
/// The output location cannot be used as it stands: a file where a directory is wanted, a directory
/// that is not ours, entries a full dump would delete. The CLI maps it to
/// <see cref="ExitCode.Infrastructure"/>.
/// </summary>
public sealed class WriterException(string message) : Exception(message);

/// <summary>
/// The tree writer. It knows the filesystem and nothing of Firebird: the files arrive as their
/// tree-relative paths and rendered content, the manifest as its text, and every byte written is
/// UTF-8 without a BOM. A full dump's tree is replaced by a swap: the new tree is built in a
/// staging directory beside the target and renamed in, the old tree renamed aside first and
/// deleted last — a reader sees the old tree or the new one, except for the two syscalls between
/// the renames, and a crash there is recovered on the next run. A failure before the swap leaves
/// the old tree intact and no staging anywhere; a failure of the second rename restores the
/// previous tree before rethrowing. A target that cannot be renamed — the current directory
/// standing at its root, a parent that refuses the staging, the rename itself failing — is
/// rebuilt in place (<see cref="ReplaceInPlace"/>): the fallback is chosen before any cleanup
/// can run, so the staging that holds the only copy of the new tree is never removed behind it.
/// A current directory strictly under the target is refused before anything is touched: the
/// rebuild would delete the directory the process stands in.
/// </summary>
public static class Writer
{
    /// <summary>Inside the target, for the in-place rebuild.</summary>
    internal const string InPlaceStaging = ".fb-dump-new";

    /// <summary>Parent/.{name}.fb-dump-new: where the new tree is built for the swap.</summary>
    internal const string StagingSuffix = ".fb-dump-new";

    /// <summary>Parent/.{name}.fb-dump-old: where the previous tree stands between the renames.</summary>
    internal const string PreviousSuffix = ".fb-dump-old";

    /// <summary>
    /// The seam over Directory.Move — the one filesystem step a test must be able to fail (a mount
    /// point, a directory in use). Static state like CatalogConnectionFactory's seams; a test that
    /// replaces it restores it in finally.
    /// </summary>
    internal static Action<string, string> Move { get; set; } = (from, to) => Directory.Move(from, to);

    /// <summary>
    /// The same checks a write runs, before the catalog is read: a target that can never be written
    /// is reported in milliseconds, not after the schema came in. <paramref name="layout"/> null is
    /// no unowned-entries check and no current-directory refusal (a targeted export deletes
    /// nothing). The write runs every check again — the directory and the process's current
    /// directory can both change while the schema is read — so a pass here is a fast no, never a
    /// permit.
    /// </summary>
    /// <exception cref="WriterException">The location cannot be used as it stands.</exception>
    public static void Precheck(string outDir, bool force = false, Layout? layout = null)
    {
        outDir = Resolve(outDir);
        CheckTarget(outDir, force);
        CheckUnownedEntries(outDir, layout, force);
        if (layout is not null)
        {
            JudgeCwd(outDir);
        }
    }

    /// <summary>
    /// <paramref name="outDir"/> with exactly <paramref name="files"/> + the manifest; returns the
    /// count of files written (the manifest excluded). The swap, in order: a crashed run's previous
    /// tree put back; the target checked; the staging created fresh; the files and then the
    /// manifest written into it; the rename — whole when the target is absent, both renames when
    /// it is not. When the target cannot be renamed the swap is replaced by the in-place rebuild:
    /// the current directory at the target (decided by <see cref="CwdPositionIn"/>), a parent
    /// that refuses the staging, or the first rename failing — then the new tree goes in from the
    /// staging the swap already holds, or from the target's own when no staging was built. As in
    /// <see cref="Precheck"/>, a null <paramref name="layout"/> skips the strangers check (a
    /// targeted export deletes nothing).
    /// </summary>
    /// <exception cref="WriterException">The target is refused — before anything is touched.</exception>
    /// <exception cref="IOException">A write or a rename failed. On the swap's paths the old tree
    /// stands and no staging is left; on the in-place paths a failure once the removal loop has
    /// begun leaves the tree mixed — part old, part new — with the staging kept (the writer's own
    /// inside the target, the swap's beside it) and nothing cleans it.</exception>
    public static int ReplaceTree(IReadOnlyList<(string Path, string Content)> files, string outDir, string manifest,
        bool force = false, Layout? layout = null)
    {
        outDir = Resolve(outDir);
        var parent = Path.GetDirectoryName(outDir)!;
        var staging = Path.Combine(parent, $".{Path.GetFileName(outDir)}{StagingSuffix}");
        var previous = Path.Combine(parent, $".{Path.GetFileName(outDir)}{PreviousSuffix}");

        // Step (7)'s warning, from every path that can leave a previous tree standing — the two
        // in-place early returns and the swap's own end. Run N warned about it, and every run
        // after must too, or the stale tree stands silently beside a healthy target forever.
        void ReportPrevious()
        {
            if (Directory.Exists(previous))
            {
                Log.Warning($"Could not remove the previous tree {previous}; delete it by hand");
            }
        }

        // (1) A crash between the two renames leaves the previous tree under `previous` with no
        // target: put it back. Anything else under that name is garbage — a manifest is what says a
        // previous tree is a dump at all — and is removed like any other leftover below.
        if (Directory.Exists(previous) && !Directory.Exists(outDir)
            && File.Exists(Path.Combine(previous, Layout.ManifestName)))
        {
            Move(previous, outDir);
        }

        // (2) The checks run again here: the directory may have changed while the schema was read.
        CheckTarget(outDir, force);
        CheckUnownedEntries(outDir, layout, force);

        // The target that holds the current directory cannot be swapped aside — the process would
        // stand in a path that no longer exists. Where the process stands decides, both paths
        // resolved component by component first (CwdPositionIn): strictly under the target is
        // refused — the in-place rebuild removes every entry of the target, the cwd's own
        // subdirectory with them, stranding the shell on Unix and failing mid-loop on Windows,
        // and fail-loud beats stranding; the user leaves the subdirectory first. At the target's
        // root the rebuild runs in place, with no staging beside it: the rebuild removes the
        // target's entries, never the target the process stands in. The honoured case is pinned
        // live on Windows by the CI matrix's runs of the suite.
        var cwdPosition = JudgeCwd(outDir);
        if (cwdPosition == CwdPosition.AtTarget)
        {
            Log.Debug($"{outDir} cannot be swapped (the current directory is inside it); rebuilding it in place");
            var written = ReplaceInPlace(files, outDir, manifest, null);
            // This early return retires the swap's step (7), like the staging-refusal return
            // below: a previous tree this run could not remove — or an earlier run left standing —
            // is never collected here, so it is reported the same way, or it would stand silently
            // beside a healthy target on every run that enters through the current directory.
            ReportPrevious();
            return written;
        }

        // (3) The staging is created fresh: a leftover of an earlier run is garbage, and a previous
        // tree standing beside a live target is one too. Both a parent that is not writable and a
        // previous tree a crashed run could not delete deny these steps, and the exception does not
        // say which — so the Debug line carries the OS message, folded to one line, instead of a
        // diagnosis it was never given. In place, with no staging beside the target — and, because
        // the early return retires the swap's step (7), the previous tree this run could not
        // remove is reported the way step (7) reports it: run N warned about it, and every run
        // after must too, or the stale tree stands silently beside a healthy target forever. A
        // failing rebuild rethrows and none of this is reached.
        try
        {
            Directory.CreateDirectory(parent);
            Remove(staging);
            Remove(previous);
            Directory.CreateDirectory(staging);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"{outDir} cannot be swapped ({CatalogText.OneLine(ex.Message)}); rebuilding it in place");
            var written = ReplaceInPlace(files, outDir, manifest, null);
            ReportPrevious();
            return written;
        }

        int count;
        // The fallback's choice: made in the first-rename's catch, consumed after the try/catch
        // that removes the staging on failure — the staging holds the only copy of the new tree,
        // and it is not cleaned up behind a fallback that still needs it.
        bool inPlace = false;
        try
        {
            // (4) The files first, the manifest last — a staging without the manifest is never
            // mistaken for a restored previous tree, on this run or after a crash.
            count = WriteFiles(files, staging);
            File.WriteAllBytes(Path.Combine(staging, Layout.ManifestName), Encoding.UTF8.GetBytes(manifest));

            // (5) Nothing to swap with — the one rename is the whole replacement.
            if (!Directory.Exists(outDir))
            {
                Move(staging, outDir);
                return count;
            }

            // (6) The old tree aside, the new one in. The first rename is the detector of what no
            // probe can ask beforehand — a mount point, a directory in use; its failure is what
            // chooses the fallback, and everything but the filesystem's own refusals propagates.
            try
            {
                Move(outDir, previous);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"{outDir} cannot be swapped ({CatalogText.OneLine(ex.Message)}); rebuilding it in place");
                inPlace = true;
            }

            if (!inPlace)
            {
                // The second rename is the swap's atom: if it fails, the old tree goes back
                // before the writer gives up — a reader is never left without a tree.
                try
                {
                    Move(staging, outDir);
                }
                catch (Exception)
                {
                    Move(previous, outDir);
                    throw;
                }
            }
        }
        catch (Exception)
        {
            // A failure before the swap leaves the old tree intact and no staging anywhere. The
            // rollback has run already when the second rename failed, so the staging holds no
            // copy anyone needs — and the fallback's path leaves this handler through no
            // exception at all: its choice is made below, where no cleanup can undo it.
            Remove(staging);
            throw;
        }

        if (inPlace)
        {
            // Now that no cleanup can run first: the rebuild goes in from the staging the swap
            // already wrote — the only copy there is of the new tree.
            return ReplaceInPlace(files, outDir, manifest, staging);
        }

        // (7) The previous tree is of the past: gone if the filesystem allows, reported by name if
        // it does not — through Remove, like every removal of a tree entry. Its removal failing is
        // no run's failure — the tree is written.
        try
        {
            Remove(previous);
        }
        catch (Exception)
        {
            // Reported below, when it is still there.
        }
        ReportPrevious();
        return count;
    }

    /// <summary>Where the current directory stands against a target.</summary>
    internal enum CwdPosition
    {
        /// <summary>Not the target and not under it: the swap runs.</summary>
        Outside,

        /// <summary>The target's own root: the rebuild runs in place.</summary>
        AtTarget,

        /// <summary>Strictly under the target: refused — the rebuild would delete it.</summary>
        UnderTarget,
    }

    /// <summary>
    /// Where <paramref name="cwd"/> stands against <paramref name="outDir"/>: outside it, at its
    /// root, or strictly under it. Both paths are resolved component by component first — the
    /// comparison is of two kernel-meanings, not two spellings. The kernel hands the process its
    /// current directory canonical (/private/var/… on macOS) while the target keeps the spelling
    /// it was given, and an ancestor link (/tmp on macOS) would leave the two sharing no prefix.
    /// A path comparison, not a culture's: outside is a relative path that is fully qualified
    /// (another root, a Windows drive), the bare <c>..</c>, or a <c>..</c> segment (<c>../</c>,
    /// <c>..\</c>) — an entry merely named <c>..notes</c> under the target reads under it, and is
    /// refused, never swapped away. The compare is ordinal in code while macOS and Windows fold
    /// case in the filesystem itself: with the target spelled as its directory is spelled, a
    /// case-only divergence reads under it and refuses — the safe direction.
    /// </summary>
    internal static CwdPosition CwdPositionIn(string outDir, string cwd)
    {
        var relative = Path.GetRelativePath(ResolveComponents(outDir), ResolveComponents(cwd));
        if (relative is "" or ".") // "." is GetRelativePath's answer for the same directory
        {
            return CwdPosition.AtTarget;
        }
        return Path.IsPathFullyQualified(relative)
            || relative == ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || relative.StartsWith(@"..\", StringComparison.Ordinal)
            ? CwdPosition.Outside
            : CwdPosition.UnderTarget;
    }

    /// <summary>
    /// Whether the target cannot be renamed aside at all: <paramref name="cwd"/> — taken as a
    /// parameter, so a test owes the process no state — is the target or a directory under it.
    /// At the target the rebuild runs in place; strictly under it <see cref="ReplaceTree"/>
    /// refuses — the rebuild would delete the cwd's own subdirectory.
    /// </summary>
    internal static bool NeedsInPlace(string outDir, string cwd)
        => CwdPositionIn(outDir, cwd) is not CwdPosition.Outside;

    /// <summary>
    /// The target's rebuild without a rename: the new tree lands in <paramref name="staging"/> —
    /// supplied, when the swap's staging already holds it, or the target's own
    /// <c>.fb-dump-new</c>, written whole first (any failure there removes it and rethrows:
    /// nothing of the target has been touched). Then every entry of the target but the staging is
    /// removed and every staging entry is renamed in — the tree is mixed only between the old
    /// entries' removal and the new ones' move — and the staging goes last: deleted as the empty
    /// directory it is when it was the writer's own, through <see cref="Remove"/> when supplied.
    /// A failure once the removal loop has begun leaves the tree mixed — part old, part new —
    /// with the staging kept (the writer's own inside the target, the swap's beside it) and
    /// nothing cleans it.
    /// Returns the count of files written (the manifest excluded).
    /// </summary>
    internal static int ReplaceInPlace(IReadOnlyList<(string Path, string Content)> files, string outDir,
        string manifest, string? staging)
    {
        bool own = staging is null;
        staging ??= Path.Combine(outDir, InPlaceStaging);
        if (own)
        {
            try
            {
                Remove(staging);
                Directory.CreateDirectory(staging);
                WriteFiles(files, staging);
                File.WriteAllBytes(Path.Combine(staging, Layout.ManifestName), Encoding.UTF8.GetBytes(manifest));
            }
            catch (Exception)
            {
                // The old tree stands untouched, and no staging is left anywhere.
                Remove(staging);
                throw;
            }
        }

        foreach (var entry in Directory.GetFileSystemEntries(outDir))
        {
            if (string.Equals(entry, staging, StringComparison.Ordinal))
            {
                continue;
            }
            Remove(entry);
        }
        foreach (var entry in Directory.GetFileSystemEntries(staging))
        {
            Move(entry, Path.Combine(outDir, Path.GetFileName(entry)));
        }
        if (own)
        {
            Directory.Delete(staging);
        }
        else
        {
            Remove(staging);
        }
        return files.Count;
    }

    /// <summary>
    /// The targeted refresh: writes only the files whose bytes differ — a byte-identical file is
    /// not touched at all (its mtime stands) — and leaves stale files alone (a full dump prunes
    /// them). A file that changes is written under a <c>.fb-dump-new</c> temporary name beside it
    /// and renamed over its name, so no half-written file is ever visible under it; a write or a
    /// rename that fails deletes its temporary before rethrowing, so nothing is left beside the
    /// target (a process kill still leaves it, like the swap's <c>.fb-dump-old</c>). The checks are
    /// <see cref="CheckTarget"/>'s alone: a targeted export deletes nothing, so there is no
    /// unowned-entries check. A foreign directory is refused without <paramref name="force"/> — the
    /// writer itself stays silent on stderr, the refusal is the exception and the CLI says it — and
    /// a foreign directory entered with it takes the files but no manifest: it stays unmarked, so a
    /// later full dump still needs <c>--force</c>, and the forced entry's warning names it. A
    /// directory that is new, or ours and empty because it lost its manifest, gets the manifest
    /// written with exactly the given bytes. Each file is atomic; the set is not (the full dump's
    /// swap is the atomic one). Returns (Written, Unchanged).
    /// </summary>
    /// <exception cref="WriterException">The target is refused — before anything is touched.</exception>
    public static (int Written, int Unchanged) UpdateTree(IReadOnlyList<(string Path, string Content)> files,
        string outDir, string manifest, bool force = false)
    {
        outDir = Resolve(outDir);
        CheckTarget(outDir, force);
        var foreign = IsForeign(outDir);
        Directory.CreateDirectory(outDir);
        int written = 0, unchanged = 0;
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine([outDir, .. relative.Split('/')]);
            var bytes = Encoding.UTF8.GetBytes(content);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                unchanged++;
                continue;
            }
            var dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, "." + Path.GetFileName(path) + StagingSuffix);
            try
            {
                WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                // The half-written temporary goes, so a failed write leaves nothing beside its
                // target — the per-file counterpart of the swap's staging cleanup. A process kill
                // still leaves it, like the swap's .fb-dump-old.
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // Nothing the run can do about a temp it cannot delete; the throw speaks.
                }
                throw;
            }
            written++;
        }
        if (foreign)
        {
            Log.Warning($"{outDir} was not written by fb-dump; files were added but the directory stays unmarked (no {Layout.ManifestName})");
        }
        else if (!File.Exists(Path.Combine(outDir, Layout.ManifestName)))
        {
            File.WriteAllBytes(Path.Combine(outDir, Layout.ManifestName), Encoding.UTF8.GetBytes(manifest));
        }
        return (written, unchanged);
    }

    /// <summary>
    /// The files one after another, a <c>-- ===== path =====</c> line before each, joined by
    /// <c>"\n"</c> — the form of the committed tree golden and of a targeted export to stdout.
    /// </summary>
    public static string Listing(IReadOnlyList<(string Path, string Content)> files) =>
        string.Join("\n", files.Select(file => $"-- ===== {file.Path} =====\n{file.Content}"));

    /// <summary>
    /// The seam over the targeted export's per-file write — the step a test must be able to fail
    /// (a disk that filled mid-write). Static state like <see cref="Move"/>; a test that replaces
    /// it restores it in finally.
    /// </summary>
    internal static Action<string, byte[]> WriteAllBytes { get; set; } = File.WriteAllBytes;

    /// <summary>
    /// The one remover of tree entries — the in-place rebuild's loop included. A link (to a file,
    /// to a directory, to nowhere) is unlinked, never its target; a real directory goes with
    /// everything in it; nothing, no-op.
    /// </summary>
    internal static void Remove(string path)
    {
        if (LinkTarget(path) is not null)
        {
            try
            {
                File.Delete(path);
            }
            catch (UnauthorizedAccessException)
            {
                // Windows only: DeleteFileW refuses a directory reparse point
                // (ERROR_ACCESS_DENIED), so unlinking a link to a directory needs
                // RemoveDirectoryW — Directory.Delete on a reparse point removes the link
                // itself and never the target. Unix never gets here: File.Delete unlinks
                // both link kinds, so the first attempt just succeeds. If the retry is
                // refused too, its own refusal propagates.
                Directory.Delete(path, recursive: false);
            }
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    // ---- the target's rules ----

    // A file where a directory is wanted — a real file, a link to one, or a dangling link: on Unix
    // lstat reports a link as a non-directory, so Path.Exists is true for a dangling link too. All
    // are refused here, before anything is touched, regardless of force; no rename is ever
    // attempted, and the link is left in place. A non-empty directory without the manifest is not
    // ours, and nothing of it is touched unless the run says force.
    static void CheckTarget(string outDir, bool force)
    {
        if (Path.Exists(outDir) && !Directory.Exists(outDir))
        {
            throw new WriterException($"{outDir} exists and is not a directory");
        }
        if (IsForeign(outDir) && !force)
        {
            throw new WriterException(
                $"{outDir} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override");
        }
    }

    // A directory is foreign when it holds anything and carries no manifest — the marker that it
    // is ours.
    static bool IsForeign(string outDir) =>
        Directory.Exists(outDir)
        && Directory.EnumerateFileSystemEntries(outDir).Any()
        && !File.Exists(Path.Combine(outDir, Layout.ManifestName));

    // A marked tree may still hold entries no layout accounts for — a .git, a README, a stray
    // file. A full dump would delete them, so they are named and refused; anything the run's own
    // layout or the recorded one accounts for is ours, whatever the other says (switching layouts
    // is not a foreign tree). A manifest this fb-dump cannot read leaves nothing recorded: the
    // tree is still ours by its manifest's presence.
    static void CheckUnownedEntries(string outDir, Layout? layout, bool force)
    {
        if (layout is null || !Directory.Exists(outDir))
        {
            return;
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal) { Layout.ManifestName, InPlaceStaging };
        allowed.UnionWith(layout.TopLevelEntries());
        Layout? recorded;
        try
        {
            recorded = LayoutLoader.LoadManifest(outDir);
        }
        catch (LayoutException)
        {
            recorded = null;
        }
        if (recorded is not null)
        {
            allowed.UnionWith(recorded.TopLevelEntries());
        }

        bool Ours(string name) =>
            allowed.Contains(name)
            || (!Directory.Exists(Path.Combine(outDir, name))
                && (layout.OwnsRootFile(name) || (recorded is not null && recorded.OwnsRootFile(name))));

        var strangers = Directory.EnumerateFileSystemEntries(outDir)
            .Select(entry => Path.GetFileName(entry)!)
            .Where(name => !Ours(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        if (strangers.Count > 0 && !force)
        {
            throw new WriterException(
                $"{outDir} contains entries a full dump would delete: {string.Join(", ", strangers.Take(5))}{(strangers.Count > 5 ? ", …" : "")}"
                + " — move them out (keep the tree in its own directory) or pass --force");
        }
    }

    // The refusal both gates share. The precheck names a doomed run in milliseconds; the swap
    // judges again, because the process's current directory can legitimately differ between the
    // two moments — the swap-time answer is the truthful one. The directory is read once, so the
    // message names the directory that was judged.
    static CwdPosition JudgeCwd(string outDir)
    {
        var cwd = Environment.CurrentDirectory;
        var position = CwdPositionIn(outDir, cwd);
        return position == CwdPosition.UnderTarget
            ? throw new WriterException(
                $"{outDir} holds the current directory ({cwd})"
                + " — leave that directory first and dump again")
            : position;
    }

    // ---- the filesystem pieces ----

    // The files, in the order they arrive — the walk's, already canonical. Every relative path is
    // the tree's own POSIX spelling, split into components on the way in. Returns the count.
    static int WriteFiles(IReadOnlyList<(string Path, string Content)> files, string root)
    {
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine([root, .. relative.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        }
        return files.Count;
    }

    // --out being a link to a directory means that directory, as 1.x's resolve() meant: the full
    // path, then the link's final target while it exists. A dangling link stays what it is — and
    // CheckTarget refuses it like any file (Path.Exists is true for it on Unix), so no rename is
    // ever attempted against it.
    static string Resolve(string outDir)
    {
        var full = Path.GetFullPath(outDir);
        if (LinkTarget(full) is { } immediate
            && (Directory.Exists(immediate.FullName) || File.Exists(immediate.FullName)))
        {
            try
            {
                var final = Directory.ResolveLinkTarget(full, returnFinalTarget: true);
                if (final is not null && (Directory.Exists(final.FullName) || File.Exists(final.FullName)))
                {
                    return final.FullName;
                }
            }
            catch (IOException)
            {
                // A broken link chain: the path stands as it is.
            }
        }
        return full;
    }

    // The path with every ancestor resolved through its link, one component at a time — what the
    // kernel means by the path, spelled as its parts resolve. The one-shot resolution of Resolve
    // follows only a link at the path's end; an ancestor link (/tmp on macOS, a /var alias) is
    // what makes the kernel's spelling of the current directory and the user's spelling of the
    // target share no prefix. A component that answers no link — a nonexistent tail, a broken
    // chain, a resolution the filesystem refuses — stays lexical, the old compare's answer for
    // it. A link's target is spelled by whoever made it and may carry links in its own ancestors
    // (/var/…/alias pointing back into /var/…), so its components resolve the same way; a chain
    // longer than the kernel's own loop bound stays lexical instead of spinning. Bounded: one
    // question per component, no cycles.
    static string ResolveComponents(string path) => ResolveComponents(path, 0);

    static string ResolveComponents(string path, int depth)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var component in full[root.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Join(current, component);
            try
            {
                if (LinkTarget(candidate) is not { } target)
                {
                    current = candidate;
                    continue;
                }
                current = depth < 32 ? ResolveComponents(target.FullName, depth + 1) : candidate;
            }
            catch (IOException)
            {
                // The component stays lexical — this one, not a shorter prefix: everything after
                // it is built on it as given.
                current = candidate;
            }
        }
        return current;
    }

    // The entry the link at path names, or null when path is no link at all. Asked of the link
    // itself, never of what it points at. Either resolver answers a link of either kind.
    static FileSystemInfo? LinkTarget(string path)
    {
        try
        {
            return Directory.ResolveLinkTarget(path, returnFinalTarget: false)
                ?? File.ResolveLinkTarget(path, returnFinalTarget: false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}
