using System.Text;

namespace FbDump.Tests;

/// <summary>
/// The self-goldens of the live fixture database (tools/live-check, the plan's Task 24): the dump of
/// <c>livecheck</c> as one apply-order script and as the tree the layout keeps, pinned as committed
/// fixtures once — any later byte change is a reviewed change (ADR-0002). A fixture is text, so the
/// tests here hold it to the house rules: UTF-8, no BOM, LF endings, one closing newline, and the two
/// views of one dump in agreement — every file the tree has, the script carries, and vice versa.
/// Of the seed's six S0 gaps the first five are pinned in these fixtures; the sixth — the strict-decode
/// fallback's live repro — is intentionally not closable by SQL on 5.0.3 and is carried
/// (tools/live-check/phase2-live-facts.md, finding 6).
/// </summary>
public class GoldensTests
{
    static readonly string Tree = File.ReadAllText(FixturePath("livecheck.tree.txt"));
    static readonly string Script = File.ReadAllText(FixturePath("livecheck.script.sql"));

    // The fixtures sit at the repo root (tests/Fixtures); the test assembly runs from its bin/ tree.
    static string FixturePath(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "FbDump.sln");
            if (File.Exists(path))
            {
                return Path.Combine(dir.FullName, "tests", "Fixtures", "goldens", name);
            }
        }
        throw new DirectoryNotFoundException($"The repository root (FbDump.sln) was not found above {AppContext.BaseDirectory}");
    }

    static readonly (string Path, string Content)[] Files = Tree
        .Split("\n-- ===== ", StringSplitOptions.RemoveEmptyEntries)
        .Skip(1)
        .Select(block =>
        {
            var end = block.IndexOf(" =====\n", StringComparison.Ordinal);
            return (block[..end], block[(end + " =====\n".Length)..]);
        })
        .ToArray();

    // The header line the first file is named by: the split above dropped its leading "-- ===== ".
    static readonly string FirstPath = Tree["-- ===== ".Length..]
        .Split(" =====\n", StringSplitOptions.RemoveEmptyEntries)[0];

    // Every file of the tree golden, in its order — the files Listing must reassemble it from. The
    // split's separator is the join's newline, so each content keeps its trailing one; the first
    // block keeps the "-- ===== " prefix the later blocks lost to the separator.
    static readonly (string Path, string Content)[] ListedFiles = Tree
        .Split("\n-- ===== ", StringSplitOptions.RemoveEmptyEntries)
        .Select((block, index) => index == 0 ? block["-- ===== ".Length..] : block)
        .Select(block =>
        {
            var end = block.IndexOf(" =====\n", StringComparison.Ordinal);
            return (block[..end], block[(end + " =====\n".Length)..]);
        })
        .ToArray();

    // The statements of the script, in its order: consecutive PSQL statements share one SET TERM block,
    // which the renderer opened and closed; what a statement is, the phase order alone cannot say — so
    // the script is held only to the statements the tree names, as a whole.
    const string DatabaseFile = "DATABASE.sql";

    [Fact]
    public void The_fixtures_are_text_under_the_house_rules()
    {
        foreach (var (name, text) in new[] { ("livecheck.tree.txt", Tree), ("livecheck.script.sql", Script) })
        {
            Assert.False(text.Contains('\r'), $"{name} carries a carriage return");
            Assert.True(text.EndsWith('\n'), $"{name} does not end in a line feed");
            Assert.False(text.EndsWith("\n\n"), $"{name} ends in a blank line");
            Assert.True(text.Length > 1000, $"{name} is suspiciously small");
            // Read as bytes, the text is the UTF-8 of itself: no BOM, nothing a strict decoder refuses.
            var bytes = File.ReadAllBytes(FixturePath(name));
            Assert.DoesNotContain((byte)0xEF, bytes[..3]); // a UTF-8 BOM begins with EF BB BF
            Assert.Equal(text, Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public void The_tree_carries_every_category_in_canonical_order()
    {
        var paths = new[] { FirstPath }.Concat(Files.Select(file => file.Path)).ToList();
        Assert.Equal("DATABASE.sql", paths[0]);
        Assert.Equal(
        [
            "DATABASE.sql",
            "01_ROLES", "02_COLLATIONS", "03_EXTERNAL_FUNCTIONS", "04_GENERATORS", "05_EXCEPTIONS",
            "06_DOMAINS", "07_TABLES", "08_INDICES", "09_FUNCTIONS", "10_VIEWS", "11_PROCEDURES",
            "12_PACKAGES", "13_TRIGGERS",
        ], paths.Select(path => path.Split('/')[0]).Distinct().ToList());
        Assert.Contains("07_TABLES/LC_SELF.sql", paths);
        Assert.Contains("07_TABLES/LC_CIRC_A.sql", paths);
        Assert.Contains("07_TABLES/LC_BLOB_SUB.sql", paths);
        Assert.Contains("07_TABLES/LC_COLL_TABLE.sql", paths);
        Assert.Contains("13_TRIGGERS/LC_TRG_VIEW.sql", paths);
    }

    [Fact]
    public void The_tree_files_are_each_one_rendered_document()
    {
        // Every file's content is what Renderer.Render wrote: statements terminated, blanks between
        // them, the SET TERM blocks of the PSQL ones closed before the next header.
        foreach (var (path, content) in new[] { (FirstPath, Files[0].Content) }.Concat(Files.Skip(1)))
        {
            Assert.True(content.EndsWith('\n'), $"{path} does not end in a line feed");
            Assert.False(content.Contains('\r'), $"{path} carries a carriage return");
            var opens = content.Split("SET TERM ", StringSplitOptions.RemoveEmptyEntries).Length - 1;
            var closes = content.Split("SET TERM ;", StringSplitOptions.RemoveEmptyEntries).Length - 1;
            Assert.True(opens == closes, $"{path} leaves a SET TERM block open");
        }
    }

    [Fact]
    public void The_listing_form_reassembles_the_tree_golden_byte_for_byte()
    {
        // Writer.Listing is the form the tree golden is committed in and the form a targeted export
        // prints through (R5): listing the golden's own files must give the golden back, byte for
        // byte — the bridge the CLI's stdout stands on.
        var listed = Writer.Listing(ListedFiles);
        Assert.Equal(Tree, listed);
        Assert.Equal(Encoding.UTF8.GetBytes(Tree), Encoding.UTF8.GetBytes(listed));
    }

    [Fact]
    public void The_script_carries_every_object_the_tree_has()
    {
        // One view of the dump must name everything the other names: the script is the tree's
        // statements in the apply order, the tree the script's files in the walk order. What is matched
        // is the file's own create — its first line that begins one. (A PSQL file's first statement is
        // the renderer's SET TERM block, which the script carries of its own and would match vacuously;
        // the database file opens with the dialect line instead.)
        foreach (var (path, content) in new[] { (FirstPath, Files[0].Content) }.Concat(Files.Skip(1)))
        {
            if (path == DatabaseFile)
            {
                Assert.Contains("SET SQL DIALECT", Script);
                continue;
            }
            var create = content.Split('\n').FirstOrDefault(line => line.StartsWith("CREATE", StringComparison.Ordinal)
                || line.StartsWith("RECREATE", StringComparison.Ordinal) || line.StartsWith("DECLARE", StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"golden file \"{path}\" has no CREATE, RECREATE or DECLARE line to match the script's");
            Assert.Contains(Path.GetFileNameWithoutExtension(path), create);
            Assert.Contains(create, Script);
        }
    }

    [Fact]
    public void The_seed_gaps_the_round_trip_exercises_are_in_the_goldens()
    {
        // The S0 gaps the seed was extended for: a trigger on a view, self-referencing and circular
        // foreign keys, a user's blob subtype, the user collation on a column, the engine's role held —
        // and the character set's altered default — the one thing the omission branch cannot exercise
        // (the gate's gap: a set whose default is its own name is written no COLLATE clause for either
        // reason, so only an alter that moves the default makes the "default ≠ own name" branch mean
        // anything).
        Assert.Contains("CREATE OR ALTER TRIGGER LC_TRG_VIEW ACTIVE BEFORE INSERT ON LC_V_PARENT", Tree);
        Assert.Contains("ALTER TABLE LC_SELF ADD CONSTRAINT LC_FK_SELF FOREIGN KEY (PARENT_ID) REFERENCES LC_SELF (ID) ON DELETE SET NULL ON UPDATE NO ACTION", Tree);
        Assert.Contains("ALTER TABLE LC_CIRC_A ADD CONSTRAINT LC_FK_A FOREIGN KEY (B_ID) REFERENCES LC_CIRC_B (ID) ON DELETE NO ACTION ON UPDATE SET DEFAULT", Tree);
        Assert.Contains("ALTER TABLE LC_CIRC_B ADD CONSTRAINT LC_FK_B FOREIGN KEY (A_ID) REFERENCES LC_CIRC_A (ID) ON DELETE CASCADE ON UPDATE NO ACTION", Tree);
        Assert.Contains("BLOB SUB_TYPE -5", Tree);
        Assert.Contains("COLLATE LC_COLL", Tree);
        Assert.Contains("GRANT RDB$ADMIN TO USER LC_USER3", Tree);
        // The altered default: the alter is the database file's, the column without a COLLATE spells
        // none (the alter gives the applied column PXW_CYRL), and the declared one, now the default's
        // own name, spells none either — the round-trip converges through it, live.
        Assert.Contains("ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL", Script);
        Assert.Contains("CREATE TABLE LC_WIN_TABLE (\n  CYR VARCHAR(10) CHARACTER SET WIN1251\n)", Tree);
        // The semicolon directly after WIN1251 is the pin: a COLLATE PXW_CYRL written back would stand
        // between them.
        Assert.Contains("CREATE DOMAIN LC_DOM_WIN AS VARCHAR(10) CHARACTER SET WIN1251;", Script);
        // And the round-trip's own discovery: no engine-named constraint is written with its name.
        Assert.DoesNotContain("ADD CONSTRAINT INTEG_", Tree);
        Assert.DoesNotContain("ADD CONSTRAINT INTEG_", Script);
    }
}
