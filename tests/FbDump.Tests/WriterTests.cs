using System.Text;

namespace FbDump.Tests;

/// <summary>
/// <see cref="Writer"/> — the target's rules and the swap. The target must be ours before it is
/// touched: a file where a directory is wanted, a directory that is not ours, entries a full dump
/// would delete. The tree is replaced by a swap — staging beside the target, the old tree aside,
/// the new one renamed in — so a reader sees the old tree or the new one, a failure before the swap
/// leaves the old tree intact and no staging anywhere, a failure of the second rename restores the
/// previous tree first, and a crash between the renames is recovered on the next run. Every test
/// asserts the parent's listing exactly: what a run leaves behind is part of the contract. The
/// seam <see cref="Writer.Move"/> is what a test fails on purpose.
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
}
