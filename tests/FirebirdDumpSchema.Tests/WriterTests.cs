using System.Text;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// <see cref="Writer"/> — the target's rules and the swap. The target must be ours before it is
/// touched: a file where a directory is wanted, a directory that is not ours, entries a full dump
/// would delete. The tree is replaced by a swap — staging beside the target, the old tree aside,
/// the new one renamed in — so a reader sees the old tree or the new one, a failure before the swap
/// leaves the old tree intact and no staging anywhere, a failure of the second rename restores the
/// previous tree first, and a crash between the renames is recovered on the next run. When the
/// target cannot be swapped — the current directory inside it, a parent that refuses the staging,
/// a rename that fails — the tree is rebuilt in place instead, and a previous tree the run could
/// not remove is reported by name on every path that left it standing. Every test asserts the
/// parent's listing exactly: what a run leaves behind is part of the contract. The seams —
/// <see cref="Writer.Move"/> and <see cref="Writer.WriteAllBytes"/> — are what a test fails on
/// purpose.
/// </summary>
public class WriterTests : IDisposable
{
    // The writer warns (an undeletable previous tree); the scope puts the Log back.
    readonly LogScope log = new();
    readonly StringWriter stderr = new();
    readonly TempDirectory parent = new();

    public WriterTests()
    {
        Log.SetWriter(stderr);
        Log.SetLevel(Level.Normal);
    }

    public void Dispose()
    {
        log.Dispose();
        parent.Dispose();
    }

    // -- inputs and views --

    static readonly Layout Numbered = Layout.Preset("numbered");

    // The tree the tests write to, inside the scratch parent — the parent is the tree's parent.
    string Tree(string name = "schema") => parent.File(name);

    string[] Listing(string directory) => Directory
        .GetFileSystemEntries(directory)
        .Select(entry => Path.GetFileName(entry)!)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();

    // ---- creating ----

    [Fact]
    public void A_tree_is_created_exactly_as_asked_and_nothing_else_is_left()
    {
        var tree = Tree();
        var manifest = Numbered.ToToml();

        var count = Writer.ReplaceTree(
            [("DATABASE.sql", "SET SQL DIALECT 3;\n"), ("07_TABLES/ACCOUNT.sql", "CREATE TABLE ACCOUNT (ID INTEGER NOT NULL);\n")],
            tree, manifest, layout: Numbered);

        Assert.Equal(2, count);
        Assert.Equal(Encoding.UTF8.GetBytes("SET SQL DIALECT 3;\n"), File.ReadAllBytes(parent.File("schema/DATABASE.sql")));
        Assert.Equal(Encoding.UTF8.GetBytes(manifest), File.ReadAllBytes(parent.File("schema/.fb-dump.toml")));
        Assert.Equal("CREATE TABLE ACCOUNT (ID INTEGER NOT NULL);\n",
            Encoding.UTF8.GetString(File.ReadAllBytes(parent.File("schema/07_TABLES/ACCOUNT.sql"))));
        // No empty category directories: only the one the files needed.
        Assert.Equal([".fb-dump.toml", "07_TABLES", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["ACCOUNT.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    // ---- replacing ----

    [Fact]
    public void A_replace_swaps_the_old_tree_for_the_new_one()
    {
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        Writer.ReplaceTree([("07_TABLES/B.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

        Assert.Equal(["B.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/07_TABLES/B.sql")));
        Assert.Equal([".fb-dump.toml", "07_TABLES"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path)); // no staging, no previous, nothing left over
        Assert.Equal("", stderr.ToString());
    }

    // ---- the target's rules ----

    [Fact]
    public void A_foreign_directory_is_refused_and_left_untouched()
    {
        var tree = Tree();
        Directory.CreateDirectory(tree);
        File.WriteAllText(parent.File("schema/precious.txt"), "keep\n");

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("DATABASE.sql", "x\n")], tree, Numbered.ToToml(), layout: Numbered));

        Assert.Equal($"{tree} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override",
            error.Message);
        Assert.Equal(["precious.txt"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Force_replaces_the_foreign_directory()
    {
        var tree = Tree();
        Directory.CreateDirectory(tree);
        File.WriteAllText(parent.File("schema/precious.txt"), "keep\n");

        Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), force: true, layout: Numbered);

        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_file_where_the_directory_is_wanted_is_refused_untouched()
    {
        var tree = Tree();
        File.WriteAllText(tree, "data\n");

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("DATABASE.sql", "x\n")], tree, Numbered.ToToml(), layout: Numbered));

        Assert.Equal($"{tree} exists and is not a directory", error.Message);
        Assert.Equal("data\n", File.ReadAllText(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_manifest_this_fb_dump_cannot_read_leaves_the_tree_ours()
    {
        // The manifest is the marker that a tree is ours, whatever it says: one LayoutLoader cannot
        // parse records nothing — a LayoutException the checks swallow — and the tree is not
        // foreign. The write proceeds without --force.
        var tree = Tree();
        Directory.CreateDirectory(tree);
        File.WriteAllText(parent.File("schema/.fb-dump.toml"), "version = 99\n");
        File.WriteAllText(parent.File("schema/DATABASE.sql"), "old\n");

        Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Entries_a_full_dump_would_delete_are_refused_until_forced()
    {
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/OLD.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
        Directory.CreateDirectory(parent.File("schema/.git"));
        File.WriteAllText(parent.File("schema/README.md"), "read\n");
        File.WriteAllText(parent.File("schema/stray.sql"), "stray\n");

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("07_TABLES/B.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered));

        Assert.Equal($"{tree} contains entries a full dump would delete: .git, README.md, stray.sql — move them out (keep the tree in its own directory) or pass --force",
            error.Message);
        Assert.Equal([".fb-dump.toml", ".git", "07_TABLES", "README.md", "stray.sql"], Listing(tree));

        Writer.ReplaceTree([("07_TABLES/B.sql", "new\n")], tree, Numbered.ToToml(), force: true, layout: Numbered);

        Assert.Equal(["B.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal([".fb-dump.toml", "07_TABLES"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_refusal_names_the_first_five_strangers_and_counts_the_rest()
    {
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
        foreach (var name in new[] { "0nine.txt", "Banana.txt", "Zebra.txt", "_under.txt", "apple.txt", "cherry.txt" })
        {
            File.WriteAllText(parent.File($"schema/{name}"), "stray\n");
        }

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("07_TABLES/B.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered));

        // Ordinal, not the culture's: Zebra before apple, _ before the lower-case letters, 0 first
        // — a culture-aware sort would name a different five. Six strangers, five named, ", …".
        Assert.Equal(
            $"{tree} contains entries a full dump would delete: 0nine.txt, Banana.txt, Zebra.txt, _under.txt, apple.txt, …"
            + " — move them out (keep the tree in its own directory) or pass --force",
            error.Message);
        Assert.Equal(
            [".fb-dump.toml", "07_TABLES", "0nine.txt", "Banana.txt", "Zebra.txt", "_under.txt", "apple.txt", "cherry.txt"],
            Listing(tree)); // refused, nothing touched
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Switching_layouts_is_not_a_foreign_tree()
    {
        // The tree carries its own layout in the manifest, so both layouts' entries are allowed:
        // the numbered tree's directories are no strangers to a plain run.
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        var plain = Layout.Preset("plain");
        Writer.ReplaceTree([("TABLES/B.sql", "new\n")], tree, plain.ToToml(), layout: plain);

        Assert.Equal(["B.sql"], Listing(parent.File("schema/TABLES")));
        Assert.Equal([".fb-dump.toml", "TABLES"], Listing(tree)); // 07_TABLES went with the old tree
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_flat_tree_owns_its_root_files()
    {
        var flat = Layout.Preset("flat");
        var tree = Tree();
        Writer.ReplaceTree([("ACCOUNT.table.sql", "old\n")], tree, flat.ToToml(), layout: flat);
        File.WriteAllText(parent.File("schema/MY.table.sql"), "mine\n");

        Writer.ReplaceTree([("ACCOUNT.table.sql", "new\n")], tree, flat.ToToml(), layout: flat);

        // MY.table.sql is the layout's (a root category's ".sql" suffix), so no refusal — and it
        // goes with the old tree, for a full dump's tree is exactly the files + the manifest.
        Assert.Equal([".fb-dump.toml", "ACCOUNT.table.sql"], Listing(tree));
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/ACCOUNT.table.sql")));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    // ---- the swap's recovery and failure paths ----

    [Fact]
    public void A_previous_tree_with_a_manifest_and_no_target_is_restored_then_replaced()
    {
        // The state of a crash between the two renames: the old tree under previous, no target, and
        // whatever junk an earlier run left in the staging. Recovery puts the old tree back first —
        // pinned through the seam's calls, for the parent's listing alone is the same whether the
        // recovery ran or the fresh run started from nothing.
        var tree = Tree();
        var previous = parent.File(".schema.fb-dump-old");
        Directory.CreateDirectory(previous + "/07_TABLES");
        File.WriteAllText(previous + "/.fb-dump.toml", Numbered.ToToml());
        File.WriteAllText(previous + "/07_TABLES/OLD.sql", "old\n");
        Directory.CreateDirectory(parent.File(".schema.fb-dump-new"));
        File.WriteAllText(parent.File(".schema.fb-dump-new/junk.txt"), "junk\n");

        var realMove = Writer.Move;
        var moves = new List<(string From, string To)>();
        Writer.Move = (from, to) =>
        {
            moves.Add((from, to));
            realMove(from, to);
        };
        try
        {
            Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);
        }
        finally
        {
            Writer.Move = realMove;
        }

        // The recovery: the previous tree moved back before the swap moved it aside again.
        var restored = moves.FindIndex(m => m.From == previous && m.To == tree);
        var setAside = moves.FindIndex(m => m.From == tree && m.To == previous);
        Assert.True(restored >= 0 && setAside > restored,
            "the recovery must move the previous tree back before the swap moves it aside; the seam moved: "
            + string.Join("; ", moves.Select(m => $"{m.From} -> {m.To}")));
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal(["schema"], Listing(parent.Path)); // restored, then replaced: no previous, no staging
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_previous_tree_without_a_manifest_is_garbage_not_restored()
    {
        // The manifest is what says a previous tree is a dump at all: without it, the tree is
        // garbage — removed, never moved back.
        var tree = Tree();
        Directory.CreateDirectory(parent.File(".schema.fb-dump-old/07_TABLES"));
        File.WriteAllText(parent.File(".schema.fb-dump-old/07_TABLES/OLD.sql"), "old\n");

        Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_failure_while_writing_leaves_the_old_tree_and_no_staging()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        // "X" is written as a file; "X/Y.sql" then needs a directory by that name — the write fails.
        var error = Assert.Throws<IOException>(() =>
            Writer.ReplaceTree([("X", "a\n"), ("X/Y.sql", "b\n")], tree, Numbered.ToToml(), layout: Numbered));
        _ = error; // the failure itself propagates, whatever its message

        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree)); // the old tree, intact
        Assert.Equal(["schema"], Listing(parent.Path)); // no staging anywhere
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_failed_second_rename_rolls_the_previous_tree_back()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        // The directory-in-use case, through the seam: the rename of the staging to the target fails.
        var realMove = Writer.Move;
        Writer.Move = (from, to) =>
        {
            if (from.EndsWith(Writer.StagingSuffix, StringComparison.Ordinal))
            {
                throw new IOException("the directory is in use");
            }
            Directory.Move(from, to);
        };
        try
        {
            Assert.Throws<IOException>(() =>
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered));
        }
        finally
        {
            Writer.Move = realMove;
        }

        // The old tree came back before the writer rethrew, and nothing is left over.
        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_previous_tree_that_cannot_be_deleted_is_reported_once_and_the_new_tree_stands()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            // A 0o500 directory is only undeletable where the file mode is honored.
            var tree = Tree();
            Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
            var oldTables = parent.File(".schema.fb-dump-old/07_TABLES"); // where the old tree stands after the swap
            File.SetUnixFileMode(parent.File("schema/07_TABLES"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

            try
            {
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

                Assert.Equal($"[WARNING] Could not remove the previous tree {parent.File(".schema.fb-dump-old")}; delete it by hand\n",
                    stderr.ToString()); // exactly one line
                Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
                Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree)); // the new tree, in place
                Assert.Equal([".schema.fb-dump-old", "schema"], Listing(parent.Path)); // the previous tree is still there
            }
            finally
            {
                // The scratch parent has to be deletable again, whatever the assertions said: the
                // 0o500 directory stands in the old tree after the swap, in the live tree before
                // it — restore whichever exists, so a mid-act regression cannot leak an r-x
                // directory onto TempDirectory.Dispose and mask the real failure.
                foreach (var path in new[] { oldTables, parent.File("schema/07_TABLES") })
                {
                    if (Directory.Exists(path))
                    {
                        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    }
                }
            }
        }
        else
        {
            Assert.Skip("a 0o500 directory is only undeletable where the file mode is honored: Windows has no mode, and root ignores it");
        }
    }

    // ---- the precheck ----

    [Fact]
    public void The_precheck_refuses_without_touching_anything_and_passes_a_targeted_export()
    {
        var tree = Tree();
        var layout = Numbered;
        Directory.CreateDirectory(tree);
        File.WriteAllText(parent.File("schema/precious.txt"), "keep\n");

        var error = Assert.Throws<WriterException>(() => Writer.Precheck(tree, layout: layout));
        Assert.Equal($"{tree} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override",
            error.Message);
        Assert.Equal(["precious.txt"], Listing(tree));

        // A marked tree with a stranger is refused the same way, by the other check.
        File.WriteAllText(parent.File("schema/.fb-dump.toml"), layout.ToToml());
        File.WriteAllText(parent.File("schema/README.md"), "read\n");
        error = Assert.Throws<WriterException>(() => Writer.Precheck(tree, layout: layout));
        Assert.Equal($"{tree} contains entries a full dump would delete: README.md, precious.txt — move them out (keep the tree in its own directory) or pass --force",
            error.Message);
        Assert.Equal([".fb-dump.toml", "README.md", "precious.txt"], Listing(tree)); // ordinal: R before p

        // A targeted export deletes nothing, so it has no unowned-entries check at all.
        Writer.Precheck(tree, layout: null);
        Assert.Equal([".fb-dump.toml", "README.md", "precious.txt"], Listing(tree));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_precheck_carries_the_cwd_under_target_refusal()
    {
        // The refusal used to run at the swap alone: a shell standing under the target had its
        // whole catalog read before the refusal was named. The precheck answers the same question
        // in milliseconds, keyed like the strangers check — the full-dump shape, the only one that
        // deletes anything. The swap judges again: the current directory can legitimately differ
        // between the two moments, so a pass here is a fast no, never a permit.
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n"), ("07_TABLES/A.sql", "old\n")], tree,
            Numbered.ToToml(), layout: Numbered);

        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = parent.File("schema/07_TABLES");
        var standing = Environment.CurrentDirectory; // the process spells its cwd canonically
        WriterException error;
        try
        {
            error = Assert.Throws<WriterException>(() => Writer.Precheck(tree, layout: Numbered));
            // A targeted export deletes nothing: no refusal is keyed on the full-dump shape.
            Writer.Precheck(tree, layout: null);
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        Assert.Equal(
            $"{tree} holds the current directory ({standing}) — leave that directory first and dump again",
            error.Message);
        Assert.Equal("", stderr.ToString());
    }

    // ---- the targeted refresh ----

    [Fact]
    public void An_update_touches_only_the_files_it_is_given()
    {
        var tree = Tree();
        Writer.ReplaceTree(
            [("DATABASE.sql", "SET SQL DIALECT 3;\n"), ("07_TABLES/A.sql", "old\n"), ("07_TABLES/B.sql", "keep\n")],
            tree, Numbered.ToToml(), layout: Numbered);
        var databaseTime = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var bTime = new DateTime(2020, 1, 1, 12, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(parent.File("schema/DATABASE.sql"), databaseTime);
        File.SetLastWriteTimeUtc(parent.File("schema/07_TABLES/B.sql"), bTime);

        var (written, unchanged) = Writer.UpdateTree([("07_TABLES/A.sql", "new\n")], tree, Numbered.ToToml());

        Assert.Equal((1, 0), (written, unchanged));
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/07_TABLES/A.sql")));
        // Not given: their bytes and their times stand — a targeted refresh prunes nothing.
        Assert.Equal("keep\n", File.ReadAllText(parent.File("schema/07_TABLES/B.sql")));
        Assert.Equal("SET SQL DIALECT 3;\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
        Assert.Equal(databaseTime, File.GetLastWriteTimeUtc(parent.File("schema/DATABASE.sql")));
        Assert.Equal(bTime, File.GetLastWriteTimeUtc(parent.File("schema/07_TABLES/B.sql")));
        Assert.Equal([".fb-dump.toml", "07_TABLES", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["A.sql", "B.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_byte_identical_file_is_not_rewritten()
    {
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/A.sql", "same\n")], tree, Numbered.ToToml(), layout: Numbered);
        var time = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(parent.File("schema/07_TABLES/A.sql"), time);

        var (written, unchanged) = Writer.UpdateTree([("07_TABLES/A.sql", "same\n")], tree, Numbered.ToToml());

        Assert.Equal((0, 1), (written, unchanged));
        // The time the test set is the proof it was not rewritten — nothing was written at all.
        Assert.Equal(time, File.GetLastWriteTimeUtc(parent.File("schema/07_TABLES/A.sql")));
        Assert.Equal([".fb-dump.toml", "07_TABLES"], Listing(tree));
        Assert.Equal(["A.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_file_that_differs_by_a_byte_a_bom_or_a_crlf_is_rewritten()
    {
        // "Unchanged" is byte equality of the whole file against the content's UTF-8 — not length,
        // not mtime, not a hash: a BOM or a CRLF on disk is a change, and the rewrite leaves the
        // exact bytes the content spells (UTF-8, no BOM, LF).
        var tree = Tree();
        var path = parent.File("schema/07_TABLES/A.sql");
        foreach (var (name, disk) in new (string Name, byte[] Bytes)[]
        {
            ("one byte", [0x6F, 0x6C, 0x63, 0x0A]), // "olc\n" — the "d" is the one byte that differs
            ("a BOM", [(byte)0xEF, (byte)0xBB, (byte)0xBF, .. Encoding.UTF8.GetBytes("old\n")]),
            ("a CRLF", Encoding.UTF8.GetBytes("old\r\n")),
        })
        {
            Directory.CreateDirectory(parent.File("schema/07_TABLES"));
            File.WriteAllBytes(path, disk);
            File.WriteAllBytes(parent.File("schema/.fb-dump.toml"), Encoding.UTF8.GetBytes(Numbered.ToToml()));

            var (written, unchanged) = Writer.UpdateTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml());

            Assert.True((written, unchanged) == (1, 0), $"{name}: expected (1, 0), got ({written}, {unchanged})");
            Assert.True(File.ReadAllBytes(path).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes("old\n")),
                $"{name}: the file on disk must be the content's exact UTF-8 bytes");
        }

        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_new_directory_gets_the_manifest()
    {
        var tree = Tree(); // does not exist yet

        var (written, unchanged) = Writer.UpdateTree(
            [("DATABASE.sql", "SET SQL DIALECT 3;\n"), ("07_TABLES/A.sql", "a\n")], tree, Numbered.ToToml());

        Assert.Equal((2, 0), (written, unchanged));
        Assert.Equal(Encoding.UTF8.GetBytes(Numbered.ToToml()), File.ReadAllBytes(parent.File("schema/.fb-dump.toml")));
        Assert.Equal([".fb-dump.toml", "07_TABLES", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["A.sql"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal(["schema"], Listing(parent.Path)); // no staging, no temp anywhere
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_foreign_directory_is_refused_and_forced_it_stays_unmarked()
    {
        var tree = Tree();
        Directory.CreateDirectory(tree);
        File.WriteAllText(parent.File("schema/precious.txt"), "keep\n");
        var manifest = parent.File("schema/.fb-dump.toml");

        var error = Assert.Throws<WriterException>(() =>
            Writer.UpdateTree([("A.sql", "a\n")], tree, Numbered.ToToml()));

        Assert.Equal($"{tree} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override",
            error.Message);
        Assert.Equal(["precious.txt"], Listing(tree)); // refused, nothing touched

        var (written, unchanged) = Writer.UpdateTree([("A.sql", "a\n")], tree, Numbered.ToToml(), force: true);

        Assert.Equal((1, 0), (written, unchanged));
        Assert.Equal(["A.sql", "precious.txt"], Listing(tree)); // files added — and no manifest among them
        Assert.False(File.Exists(manifest)); // a foreign directory entered with force stays unmarked
        Assert.Equal($"[WARNING] {tree} was not written by fb-dump; files were added but the directory stays unmarked (no {Layout.ManifestName})\n",
            stderr.ToString()); // exactly one line

        // And unmarked means foreign to the next full dump too: force again, or nothing.
        error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("A.sql", "a\n")], tree, Numbered.ToToml(), layout: Numbered));
        Assert.Equal($"{tree} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override",
            error.Message);
    }

    [Fact]
    public void An_empty_directory_is_not_foreign_and_gets_the_manifest()
    {
        // An empty directory is not foreign — nothing in it can be destroyed — so the manifest the
        // tree lost comes back, exactly the bytes the run was given. (With anything standing in it
        // and no manifest, the directory is foreign: refused without --force, unmarked with it.)
        var tree = Tree();
        Directory.CreateDirectory(tree);

        var (written, unchanged) = Writer.UpdateTree([("DATABASE.sql", "SET SQL DIALECT 3;\n")], tree, Numbered.ToToml());

        Assert.Equal((1, 0), (written, unchanged));
        Assert.Equal(Encoding.UTF8.GetBytes(Numbered.ToToml()), File.ReadAllBytes(parent.File("schema/.fb-dump.toml")));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Nested_paths_create_their_directories_and_no_temporary_file_is_left_behind()
    {
        var tree = Tree();
        Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
        var time = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(parent.File("schema/07_TABLES/A.sql"), time);

        var (written, unchanged) = Writer.UpdateTree(
            [("07_TABLES/A.sql", "old\n"), ("01_ROLES/R.role.sql", "CREATE ROLE R;\n"), ("07_TABLES/deep/T.sql", "x\n")],
            tree, Numbered.ToToml());

        Assert.Equal((2, 1), (written, unchanged));
        Assert.Equal(time, File.GetLastWriteTimeUtc(parent.File("schema/07_TABLES/A.sql"))); // unchanged
        Assert.Equal("CREATE ROLE R;\n", File.ReadAllText(parent.File("schema/01_ROLES/R.role.sql")));
        Assert.Equal("x\n", File.ReadAllText(parent.File("schema/07_TABLES/deep/T.sql")));
        // Every exact listing below is the temp assertion too: a ".fb-dump-new" beside any written
        // file would have to appear in its directory's listing.
        Assert.Equal(["R.role.sql"], Listing(parent.File("schema/01_ROLES")));
        Assert.Equal(["A.sql", "deep"], Listing(parent.File("schema/07_TABLES")));
        Assert.Equal(["T.sql"], Listing(parent.File("schema/07_TABLES/deep")));
        Assert.Equal([".fb-dump.toml", "01_ROLES", "07_TABLES"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_failed_write_leaves_no_temporary_beside_its_target()
    {
        // A write that dies halfway — the disk filled under it — leaves the half-written .fb-dump-new
        // beside its target; the writer deletes it before giving up, the per-file counterpart of the
        // swap's staging cleanup. (A process kill still leaves it: that residue is the filesystem's,
        // accepted like .fb-dump-old.)
        var tree = Tree();
        Directory.CreateDirectory(tree);
        // The tree is ours (the manifest says so): B stands in it with bytes of its own, which a
        // failed write must leave standing.
        File.WriteAllText(Path.Combine(tree, Layout.ManifestName), Numbered.ToToml());
        File.WriteAllText(Path.Combine(tree, "B.sql"), "old\n");
        var realWrite = Writer.WriteAllBytes;
        Writer.WriteAllBytes = (path, bytes) =>
        {
            if (Path.GetFileName(path) == ".B.sql.fb-dump-new") // only B's temporary fails
            {
                File.WriteAllBytes(path, bytes[..1]); // the disk filled mid-write
                throw new IOException("No space left on device");
            }
            File.WriteAllBytes(path, bytes);
        };
        try
        {
            Assert.Throws<IOException>(() => Writer.UpdateTree(
                [("A.sql", "first\n"), ("B.sql", "second\n")], tree, Numbered.ToToml()));
        }
        finally
        {
            Writer.WriteAllBytes = realWrite;
        }

        Assert.Equal([".fb-dump.toml", "A.sql", "B.sql"], Listing(tree)); // no .B.sql.fb-dump-new beside it: A stands
        // written, B stands as it was — the temporary that failed is gone either way.
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(tree, "B.sql"))); // the target's old bytes
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_listing_form_is_a_header_line_before_each_file()
    {
        Assert.Equal(
            "-- ===== DATABASE.sql =====\nSET SQL DIALECT 3;\n\n-- ===== 07_TABLES/T.sql =====\nCREATE TABLE T (A INT);\n",
            Writer.Listing([("DATABASE.sql", "SET SQL DIALECT 3;\n"), ("07_TABLES/T.sql", "CREATE TABLE T (A INT);\n")]));
    }

    // ---- the in-place rebuild ----

    // A link this test can create: where the platform refuses one (Windows without the symlink
    // privilege), the test says why and skips — the link cases are what these tests pin.
    static void SymLink(string path, string target)
    {
        try
        {
            if (Directory.Exists(target))
            {
                Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                File.CreateSymbolicLink(path, target);
            }
        }
        catch (Exception ex)
        {
            Assert.Skip($"this platform refuses to create a symlink ({CatalogText.OneLine(ex.Message)})");
        }
    }

    [Fact]
    public void NeedsInPlace_answers_the_path_relationship_not_the_process()
    {
        // The cwd rides in as a parameter, so the rows need no process state: the target itself,
        // a directory under it — in place; a sibling, the parent, another root — the swap stands.
        var tree = parent.File("tree");
        Assert.True(Writer.NeedsInPlace(tree, tree));
        Assert.True(Writer.NeedsInPlace(tree, parent.File("tree/under")));

        Assert.False(Writer.NeedsInPlace(tree, parent.File("outside")));
        Assert.False(Writer.NeedsInPlace(tree, parent.Path));
        Assert.False(Writer.NeedsInPlace(tree, "/"));

        // A prefix look-alike is not "inside": a culture- or prefix-based check would answer wrong —
        // here the cwd is the look-alike, the target the real thing.
        Assert.False(Writer.NeedsInPlace(tree, parent.File("tree2")));
        Assert.False(Writer.NeedsInPlace(tree, parent.File("tree-long")));

        // An entry named with a leading dot-dot is a directory UNDER the target, not the parent:
        // outside is the bare ".." or a ".." path segment, never a name that merely begins with it.
        Assert.Equal(Writer.CwdPosition.UnderTarget, Writer.CwdPositionIn(tree, parent.File("tree/..notes")));
        Assert.True(Writer.NeedsInPlace(tree, parent.File("tree/..notes")));
    }

    [Fact]
    public void NeedsInPlace_resolves_the_target_link_before_the_comparison()
    {
        // The spelling gap: the process spells its cwd canonically — the kernel resolves the links
        // (/private/var/… on macOS) — while the target keeps the spelling it was given (/tmp/…
        // through the link): GetFullPath is lexical, so the two share no prefix, the comparison
        // answers "outside", and the swap strands the shell standing in the tree. The link's final
        // target is what must stand in the comparison.
        var real = parent.File("real");
        Directory.CreateDirectory(real);
        var link = parent.File("link");
        SymLink(link, real);

        Assert.True(Writer.NeedsInPlace(link, real));
    }

    [Fact]
    public void NeedsInPlace_resolves_the_target_ancestors_before_the_comparison()
    {
        // The carried case at the predicate: neither the target nor the cwd is a link — an
        // ANCESTOR of the target is, and the cwd arrives spelled through what the link points at.
        // The component-wise resolution of both sides is what makes the relationship visible.
        var real = parent.File("real");
        Directory.CreateDirectory(real);
        var alias = parent.File("alias");
        SymLink(alias, real);
        var target = parent.File("alias/schema"); // a real directory under the link
        Directory.CreateDirectory(target);

        Assert.Equal(Writer.CwdPosition.AtTarget, Writer.CwdPositionIn(target, parent.File("real/schema")));
        Assert.True(Writer.NeedsInPlace(target, parent.File("real/schema")));
        // Strictly under: a different directory inside the target, spelled through the same link —
        // the relationship the refusal keys on.
        Assert.Equal(Writer.CwdPosition.UnderTarget,
            Writer.CwdPositionIn(target, parent.File("alias/schema/under")));
        // And still outside: the link's parent is not the target.
        Assert.Equal(Writer.CwdPosition.Outside, Writer.CwdPositionIn(target, real));
        Assert.False(Writer.NeedsInPlace(target, real));
    }

    [Fact]
    public void The_directory_holding_the_current_directory_is_rebuilt_in_place()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        Log.SetLevel(Level.Verbose);
        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = tree;
        var canonical = Environment.CurrentDirectory; // the process spells its cwd canonically
        try
        {
            // "." — the shell's spelling of where the process stands; the run resolves it, and the
            // Debug line names the resolved path (on macOS the temp root's canonical /private/...).
            Writer.ReplaceTree([("DATABASE.sql", "new\n")], ".", Numbered.ToToml(), layout: Numbered);
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        Assert.Equal($"[DEBUG] {canonical} cannot be swapped (the current directory is inside it); rebuilding it in place\n",
            stderr.ToString());
        Assert.True(Directory.Exists(tree)); // the directory the process stands in survives
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // the old file gone
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree)); // no .fb-dump-new left inside
        Assert.Equal(["schema"], Listing(parent.Path)); // no .fb-dump-old, no staging beside the tree
    }

    [Fact]
    public void A_stale_previous_tree_beside_an_in_place_rebuild_is_reported()
    {
        // Hook 1 (the current directory inside the target) returns before the swap's step (3),
        // where a previous tree is collected and reported — so a stale .fb-dump-old left by run N
        // would never be named on this path, and would stand silently beside a healthy target on
        // every run that enters through it. It is named here, exactly once, and left as it stands.
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
        var stale = parent.File(".schema.fb-dump-old");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, ".fb-dump.toml"), Numbered.ToToml());
        File.WriteAllText(Path.Combine(stale, "DATABASE.sql"), "old\n");

        Log.SetLevel(Level.Verbose);
        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = tree;
        var canonical = Environment.CurrentDirectory; // the process spells its cwd canonically
        try
        {
            Writer.ReplaceTree([("DATABASE.sql", "new\n")], ".", Numbered.ToToml(), layout: Numbered);
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        // The warning names the previous tree as the run spelled it — through the resolved target,
        // whose parent is the canonical spelling of the scratch root on macOS (/private/var/…).
        var named = Path.Combine(Path.GetDirectoryName(canonical)!, ".schema.fb-dump-old");
        Assert.Equal(
            $"[DEBUG] {canonical} cannot be swapped (the current directory is inside it); rebuilding it in place\n"
            + $"[WARNING] Could not remove the previous tree {named}; delete it by hand\n",
            stderr.ToString());
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // rebuilt in place
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(stale)); // the stale tree is untouched
        Assert.Equal("old\n", File.ReadAllText(parent.File(".schema.fb-dump-old/DATABASE.sql")));
        Assert.Equal([".schema.fb-dump-old", "schema"], Listing(parent.Path));
    }

    [Fact]
    public void The_directory_under_a_symlinked_ancestor_holding_the_current_directory_is_rebuilt_in_place()
    {
        // The ledger's carried case: the target is a real directory, but an ANCESTOR of it is a
        // link (on macOS the temp root is exactly this: /tmp → /private/tmp). The kernel spells
        // the process's cwd through that link while the target keeps the spelling it was given;
        // only a resolution of the ancestors — not of the link at the path's end — makes the two
        // comparable. Before it, the lexical compare answered "outside", the swap renamed the
        // tree the process stood in away, and the shell was stranded.
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("the kernel keeps the linked spelling of the cwd there — the canonical spelling this edge rides on does not arise");
        }
        var real = parent.File("real");
        Directory.CreateDirectory(real);
        var alias = parent.File("alias");
        SymLink(alias, real);
        var tree = parent.File("alias/schema"); // a real directory itself — no link of its own
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        // The identity pin: a mode set by hand before the second run and found again after proves
        // the directory the process stands in is the one that survived — a swapped-in tree carries
        // the filesystem's default instead. Unix file modes don't apply on Windows; the skip above
        // is why the test never reaches the pin there.
        const UnixFileMode pinned = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupExecute; // 0710 — no directory a writer creates carries it
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tree, pinned);
        }

        Log.SetLevel(Level.Verbose);
        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = tree;
        try
        {
            Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        // The Debug line names the target as the run spelled it — through the link.
        Assert.Equal(
            $"[DEBUG] {tree} cannot be swapped (the current directory is inside it); rebuilding it in place\n",
            stderr.ToString());
        Assert.Equal("new\n", File.ReadAllText(parent.File("real/schema/DATABASE.sql"))); // rebuilt in place
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(pinned, File.GetUnixFileMode(tree)); // the same directory survived the run
        }
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(real)); // no .schema.fb-dump-* beside the tree, inside the alias
    }

    [Fact]
    public void The_current_directory_strictly_under_the_target_is_refused()
    {
        // NeedsInPlace answers true for a cwd under the target as well as at it — but the rebuild
        // removes every entry of the target, the cwd's own subdirectory with them: stranding the
        // shell on Unix, failing mid-loop on Windows. Fail-loud beats stranding — the refusal
        // names both directories, before anything is touched. The subdirectory the shell stands
        // in is a tree's own (07_TABLES): a foreign one is refused as a stranger first.
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n"), ("07_TABLES/A.sql", "old\n")], tree,
            Numbered.ToToml(), layout: Numbered);

        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = parent.File("schema/07_TABLES");
        var standing = Environment.CurrentDirectory; // the process spells its cwd canonically
        WriterException error;
        try
        {
            error = Assert.Throws<WriterException>(() =>
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered));
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        // The cwd's part of the message is the canonical spelling — what the process was handed.
        Assert.Equal(
            $"{tree} holds the current directory ({standing}) — leave that directory first and dump again",
            error.Message);
        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // the tree untouched
        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/07_TABLES/A.sql")));
        Assert.Equal([".fb-dump.toml", "07_TABLES", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path)); // no staging, no previous, nothing left over
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void The_current_directory_in_an_entry_named_dotdot_is_refused_too()
    {
        // The guard reads a directory whose NAME begins with dot-dot outside the target when it
        // tests only a ".." prefix: the swap then renames the tree the process stands in away and
        // deletes the cwd's own subtree — the exact failure the cwd-under-target ruling exists to
        // prevent. Outside is the bare ".." or a ".." path segment; "..notes" is an entry of the
        // target like any other, and is refused. It is a stranger to the layout, so the run comes
        // in with --force: the refusal must hold with the strangers check waived too.
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
        Directory.CreateDirectory(parent.File("schema/..notes"));
        File.WriteAllText(parent.File("schema/..notes/A.sql"), "keep\n");

        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = parent.File("schema/..notes");
        var standing = Environment.CurrentDirectory; // the process spells its cwd canonically
        WriterException error;
        try
        {
            error = Assert.Throws<WriterException>(() =>
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), force: true, layout: Numbered));
        }
        finally
        {
            // The cwd is back before the scratch parent disposes: a cwd inside it would keep the
            // directory alive and turn a real failure into a cleanup leak.
            Environment.CurrentDirectory = cwd;
        }

        // The cwd's part of the message is the canonical spelling — what the process was handed.
        Assert.Equal(
            $"{tree} holds the current directory ({standing}) — leave that directory first and dump again",
            error.Message);
        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // the tree untouched
        Assert.Equal("keep\n", File.ReadAllText(parent.File("schema/..notes/A.sql"))); // the cwd's own subtree untouched
        // Ordinal: the second dot sorts "..notes" before ".fb-dump.toml".
        Assert.Equal(["..notes", ".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path)); // no staging, no previous, nothing left over
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_link_as_the_target_swaps_the_real_directory_and_leaves_the_link()
    {
        var real = parent.File("real");
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], real, Numbered.ToToml(), layout: Numbered);
        var link = parent.File("link");
        SymLink(link, real);

        Writer.ReplaceTree([("DATABASE.sql", "new\n")], link, Numbered.ToToml(), layout: Numbered);

        Assert.Equal("new\n", File.ReadAllText(parent.File("real/DATABASE.sql")));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(real));
        Assert.NotNull(Directory.ResolveLinkTarget(link, returnFinalTarget: false)); // the link is still a link
        Assert.Equal(["link", "real"], Listing(parent.Path)); // no .link.fb-dump-* anywhere
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_link_to_a_file_is_refused_as_not_a_directory()
    {
        var data = parent.Write("data.txt", "x\n");
        var link = parent.File("schema");
        SymLink(link, data);

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("DATABASE.sql", "x\n")], link, Numbered.ToToml(), layout: Numbered));

        // The link resolves to its target, and the target — a file — is what the refusal names.
        Assert.Equal($"{data} exists and is not a directory", error.Message);
        Assert.Equal("x\n", File.ReadAllText(data)); // the file untouched
        Assert.NotNull(Directory.ResolveLinkTarget(link, returnFinalTarget: false)); // the link left in place
        Assert.Equal(["data.txt", "schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_dangling_link_as_the_target_is_refused_as_not_a_directory()
    {
        // Nothing resolves to: Resolve leaves the link itself, and Path.Exists is true for it on
        // Unix — so CheckTarget's refusal names the link, before anything is touched. Without it
        // the link would reach the renames and fail there as a bare rename error.
        var missing = parent.File("never-was");
        var link = parent.File("schema");
        SymLink(link, missing);
        if (!Path.Exists(link))
        {
            Assert.Skip("this platform's Path.Exists does not report a dangling link; the refusal's premise does not hold");
        }

        var error = Assert.Throws<WriterException>(() =>
            Writer.ReplaceTree([("DATABASE.sql", "x\n")], link, Numbered.ToToml(), layout: Numbered));

        Assert.Equal($"{link} exists and is not a directory", error.Message);
        Assert.True(Path.Exists(link)); // the link left in place
        Assert.False(Directory.Exists(link)); // still nothing behind it
        Assert.Equal(["schema"], Listing(parent.Path)); // nothing created, no staging beside the link
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Remove_unlinks_a_link_and_never_its_target()
    {
        var file = parent.Write("target.txt", "data\n");
        var fileLink = parent.File("file.link");
        SymLink(fileLink, file);
        Directory.CreateDirectory(parent.File("target-dir"));
        File.WriteAllText(parent.File("target-dir/inner.txt"), "keep\n");
        var dirLink = parent.File("dir.link");
        SymLink(dirLink, parent.File("target-dir"));

        Writer.Remove(fileLink);
        Writer.Remove(dirLink);

        Assert.False(Path.Exists(fileLink)); // the link goes
        Assert.True(File.Exists(file)); // the file it named stays
        Assert.False(Path.Exists(dirLink)); // the link goes
        Assert.Equal(["inner.txt"], Listing(parent.File("target-dir"))); // the directory's content stays
        Assert.Equal(["target-dir", "target.txt"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void Remove_of_a_missing_path_is_a_no_op()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "x\n")], tree, Numbered.ToToml(), layout: Numbered);

        Writer.Remove(parent.File("never-was"));

        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void A_parent_that_cannot_take_the_staging_rebuilds_in_place()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            // A 0o555 parent is only unwritable where the file mode is honored.
            var tree = Tree();
            Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);
            File.SetUnixFileMode(parent.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            try
            {
                Log.SetLevel(Level.Verbose);
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

                // The OS message is what the Debug line carries — folded to one line — so the
                // parent's refusal is reported without a diagnosis the exception does not name.
                var line = stderr.ToString();
                Assert.StartsWith($"[DEBUG] {tree} cannot be swapped (", line);
                Assert.EndsWith("); rebuilding it in place\n", line);
                Assert.Contains("denied", line);
                Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql")));
                Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
                Assert.Equal(["schema"], Listing(parent.Path)); // no staging anywhere
            }
            finally
            {
                // The scratch parent has to be deletable again, whatever the assertions said.
                File.SetUnixFileMode(parent.Path,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        else
        {
            Assert.Skip("a 0o555 parent is only unwritable where the file mode is honored: Windows has no mode, and root ignores it");
        }
    }

    [Fact]
    public void A_target_that_cannot_be_renamed_is_rebuilt_in_place_from_the_supplied_staging()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        // The mount-point / directory-in-use case, through the seam: the first rename fails.
        var realMove = Writer.Move;
        Log.SetLevel(Level.Verbose);
        Writer.Move = (from, to) =>
        {
            if (from == tree)
            {
                throw new IOException("the target is a mount point");
            }
            realMove(from, to);
        };
        try
        {
            Writer.ReplaceTree(
                [("DATABASE.sql", "new\n"), ("07_TABLES/T.sql", "x\n")], tree, Numbered.ToToml(), layout: Numbered);
        }
        finally
        {
            Writer.Move = realMove;
        }

        Assert.Equal($"[DEBUG] {tree} cannot be swapped (the target is a mount point); rebuilding it in place\n",
            stderr.ToString());
        Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // old gone
        Assert.Equal("x\n", File.ReadAllText(parent.File("schema/07_TABLES/T.sql"))); // from the supplied staging
        Assert.Equal([".fb-dump.toml", "07_TABLES", "DATABASE.sql"], Listing(tree));
        Assert.Equal(["schema"], Listing(parent.Path)); // staging consumed, no previous ever stood
    }

    [Fact]
    public void A_failure_while_writing_the_in_place_staging_leaves_the_old_tree_and_no_staging()
    {
        var tree = Tree();
        Writer.ReplaceTree([("DATABASE.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

        var cwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = tree;
        try
        {
            // "X" is written as a file; "X/Y.sql" then needs a directory by that name — fails
            // inside the tree's own staging, before anything of the tree has been touched.
            Assert.Throws<IOException>(() =>
                Writer.ReplaceTree([("X", "a\n"), ("X/Y.sql", "b\n")], ".", Numbered.ToToml(), layout: Numbered));
        }
        finally
        {
            Environment.CurrentDirectory = cwd;
        }

        Assert.Equal("old\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // the old tree, intact
        Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree)); // no .fb-dump-new inside
        Assert.Equal(["schema"], Listing(parent.Path));
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public void An_undeletable_previous_tree_falls_back_in_place_and_names_what_happened()
    {
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            // A 0o500 directory is only undeletable where the file mode is honored.
            var tree = Tree();
            var previous = parent.File(".schema.fb-dump-old");
            Writer.ReplaceTree([("07_TABLES/A.sql", "old\n")], tree, Numbered.ToToml(), layout: Numbered);

            // Run N leaves an undeletable previous behind: the 0o500 directory goes with the old
            // tree under `previous`, where its contents cannot be deleted.
            File.SetUnixFileMode(parent.File("schema/07_TABLES"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                Writer.ReplaceTree([("DATABASE.sql", "mid\n")], tree, Numbered.ToToml(), layout: Numbered);
                Assert.Equal($"[WARNING] Could not remove the previous tree {previous}; delete it by hand\n",
                    stderr.ToString());
                stderr.GetStringBuilder().Clear();

                // Run N+1: Remove(previous) in the staging's setup denies. That is run N's
                // leftover, not "the parent is not writable" — the Debug line must not assert a
                // diagnosis the exception does not name, so the OS message is what it carries.
                // And the early return retires the swap's step (7): the warning fires all the
                // same, or the stale tree stands silently beside a healthy target on every later
                // run — two lines exactly, the Debug line, then the warning.
                Log.SetLevel(Level.Verbose);
                Writer.ReplaceTree([("DATABASE.sql", "new\n")], tree, Numbered.ToToml(), layout: Numbered);

                var line = stderr.ToString();
                Assert.StartsWith($"[DEBUG] {tree} cannot be swapped (", line);
                Assert.Contains("denied", line);
                Assert.DoesNotContain("the parent is not writable", line);
                Assert.EndsWith(
                    $"); rebuilding it in place\n[WARNING] Could not remove the previous tree {previous}; delete it by hand\n",
                    line);

                Assert.Equal("new\n", File.ReadAllText(parent.File("schema/DATABASE.sql"))); // in place
                Assert.Equal([".fb-dump.toml", "DATABASE.sql"], Listing(tree));
                Assert.Equal([".schema.fb-dump-old", "schema"], Listing(parent.Path)); // the old previous stands
            }
            finally
            {
                // Whatever the assertions said, both candidates for the 0o500 directory go back
                // to 0o755: one stands in the old tree after run N, the other in the live tree
                // before it — a mid-act regression must not leak an r-x directory onto
                // TempDirectory.Dispose and mask the real failure.
                foreach (var path in new[] { parent.File(".schema.fb-dump-old/07_TABLES"), parent.File("schema/07_TABLES") })
                {
                    if (Directory.Exists(path))
                    {
                        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    }
                }
            }
        }
        else
        {
            Assert.Skip("a 0o500 directory is only undeletable where the file mode is honored: Windows has no mode, and root ignores it");
        }
    }
}
