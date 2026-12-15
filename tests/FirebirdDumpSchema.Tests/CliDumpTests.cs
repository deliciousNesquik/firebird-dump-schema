using System.Text;

using FirebirdSql.Data.FirebirdClient;

namespace FirebirdDumpSchema.Tests;

/// <summary>
/// A dump, end to end and offline: the command line connects through the seam — one
/// <see cref="FakeConnection"/> scripted by <see cref="FakeCatalog"/> — reads the catalog, walks it
/// once and writes. The decision order is the contract: the target is checked before anything
/// connects, a refusal ends the run before the step that would have followed it (no connection, no
/// file, no stdout), and the exit code is the matrix's. Everything here reaches no socket.
/// </summary>
public class CliDumpTests : IDisposable
{
    const string Connecting = "[INFO] Connecting (read-committed, read-only, NO WAIT)...\n";
    const string Reading = "[INFO] Reading the schema...\n";

    // The fixture's script and tree: the dialect lines, the role before the table, the stub before the
    // body, the grants last — the bytes, not their shape.
    const string ScriptTail = "SET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE P\nAS\nBEGIN END\n^\n\n"
        + "CREATE OR ALTER PROCEDURE P\nAS\nBEGIN END\n^\n\nSET TERM ; ^\n\n"
        + "GRANT R TO USER MEMBER;\n\nGRANT SELECT ON T TO USER U1;\n";
    const string Script = "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n\nCREATE ROLE R;\n\n"
        + "CREATE TABLE T (\n  ID SMALLINT\n);\n\n" + ScriptTail;
    const string TableFile = "CREATE TABLE T (\n  ID SMALLINT\n);\n\nGRANT SELECT ON T TO USER U1;\n";
    const string RoleFile = "CREATE ROLE R;\n\nGRANT R TO USER MEMBER;\n";
    const string ProcedureFile = "SET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE P\nAS\nBEGIN END\n^\n\nSET TERM ; ^\n";
    const string DatabaseFile = "SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n";

    // The walk's artifacts, in phase order — the count the Done line reports.
    const int Statements = 8;
    const int Files = 4;

    readonly LogScope log = new();
    readonly FakeCatalog catalog = new();
    readonly SeamScope seam;

    public CliDumpTests() => seam = new SeamScope(catalog.Connection);

    public void Dispose()
    {
        seam.Dispose();
        log.Dispose();
    }

    // Everything the tree holds, as the artifact paths the contract spells them: files and
    // directories, ordinal. The walk normalizes the separator — the artifact paths Layout and
    // Artifact spell are POSIX; the file system's own separator is the platform's business and
    // must not reach the assertion.
    static string[] Tree(string outDir) => Directory
        .EnumerateFiles(outDir, "*", SearchOption.AllDirectories)
        .Select(entry => Path.GetRelativePath(outDir, entry).Replace('\\', '/'))
        .Concat(Directory.EnumerateDirectories(outDir, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(outDir, entry).Replace('\\', '/')))
        .Order(StringComparer.Ordinal)
        .ToArray();

    // One run of the full dump, everything else default: the exit code, stdout and stderr as text.
    Result Run(params string[] argv)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["-d", "DSN", .. argv], NoEnv, stdout, stderr);
        return new(code, stdout.ToString(), stderr.ToString());
    }

    static readonly IReadOnlyDictionary<string, string?> NoEnv = new Dictionary<string, string?>();

    sealed record Result(ExitCode Code, string Out, string Err);

    // The password is asked when the settings resolve — once, and only by a run that gets that far.
    // This is the behavior the run owes the user: --help, --version, --print-layout and every
    // refusal before the settings never reach the question (CliTests pins those exits).
    [Fact]
    public void A_full_dump_asks_for_the_password_once_when_the_settings_are_resolved()
    {
        var asked = 0;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["-d", "DSN"], NoEnv, stdout, stderr,
            password: () => { asked++; return "typed"; });
        Assert.Equal(ExitCode.Success, code);
        Assert.Equal(1, asked);
    }

    // ---- the full dump to stdout ----

    [Fact]
    public void A_full_dump_prints_the_script_in_the_apply_order_and_exits_0()
    {
        var r = Run();

        Assert.Equal(ExitCode.Success, r.Code);
        // The script, byte for byte: dialect lines, role (phase 1) before table (phase 8), stub before
        // body in one SET TERM block, grants last.
        Assert.Equal(Script, r.Out);
        Assert.StartsWith("SET SQL DIALECT 3;\n", r.Out);
        Assert.True(r.Out.IndexOf("CREATE ROLE R;\n", StringComparison.Ordinal) < r.Out.IndexOf("CREATE TABLE T", StringComparison.Ordinal),
            "the role must come before the table");
        Assert.Equal(2, r.Out.Split("CREATE OR ALTER PROCEDURE P").Length - 1);
        // One closing newline, no listing form, LF only, no BOM.
        Assert.EndsWith("GRANT SELECT ON T TO USER U1;\n", r.Out);
        Assert.False(r.Out.EndsWith("\n\n", StringComparison.Ordinal), "stdout ends in a blank line");
        Assert.DoesNotContain("-- =====", r.Out);
        Assert.DoesNotContain('\r', r.Out);
        Assert.False(Encoding.UTF8.GetBytes(r.Out).AsSpan(0, 3).SequenceEqual("\uFEFF"u8), "stdout starts with a BOM");
    }

    [Fact]
    public void A_full_dump_reports_connecting_reading_and_done_at_the_normal_level()
    {
        var r = Run();
        Assert.Equal(Connecting + Reading + $"[INFO] Done: {Statements} statement(s) printed as a script\n", r.Err);
    }

    [Fact]
    public void A_quiet_full_dump_says_nothing()
    {
        var r = Run("-q");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void A_verbose_full_dump_reports_the_resolved_settings_before_it_connects()
    {
        var r = Run("-v");
        Assert.Equal(
            "[DEBUG] database=DSN user=(driver default) role=- charset=UTF8 fallback=- isolation=read-committed\n"
            + Connecting + Reading + $"[INFO] Done: {Statements} statement(s) printed as a script\n",
            r.Err);
    }

    // ---- the full dump to a tree ----

    [Fact]
    public void A_full_dump_writes_the_tree_and_its_manifest()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + Reading + $"[INFO] Done: {Files} file(s) written to {out_}\n", r.Err);

        var numbered = Layout.Preset("numbered");
        Assert.Equal([".fb-dump.toml", "01_ROLES", "01_ROLES/R.sql", "07_TABLES", "07_TABLES/T.sql",
            "11_PROCEDURES", "11_PROCEDURES/P.sql", "DATABASE.sql"], Tree(out_));
        Assert.Equal(numbered.ToToml(), File.ReadAllText(Path.Combine(out_, Layout.ManifestName)));
        Assert.Equal(DatabaseFile, File.ReadAllText(Path.Combine(out_, "DATABASE.sql")));
        Assert.Equal(RoleFile, File.ReadAllText(Path.Combine(out_, "01_ROLES/R.sql")));
        Assert.Equal(TableFile, File.ReadAllText(Path.Combine(out_, "07_TABLES/T.sql")));
        // The tree keeps one definition per routine: stubs are the script's.
        Assert.Equal(ProcedureFile, File.ReadAllText(Path.Combine(out_, "11_PROCEDURES/P.sql")));
        // The file's bytes on disk, against the constant's UTF-8: ReadAllBytes, so a BOM or a CRLF
        // the writer ever added fails here — a check over the constant alone cannot see the disk.
        Assert.Equal(Encoding.UTF8.GetBytes(TableFile), File.ReadAllBytes(Path.Combine(out_, "07_TABLES/T.sql")));
    }

    [Fact]
    public void A_layout_asks_for_its_directories()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");

        var r = Run("-o", out_, "--layout", "plain");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal([".fb-dump.toml", "DATABASE.sql", "PROCEDURES", "PROCEDURES/P.sql", "ROLES", "ROLES/R.sql",
            "TABLES", "TABLES/T.sql"], Tree(out_));
        Assert.Equal(Layout.Preset("plain").ToToml(), File.ReadAllText(Path.Combine(out_, Layout.ManifestName)));
        Assert.Equal(TableFile, File.ReadAllText(Path.Combine(out_, "TABLES/T.sql")));
    }

    [Fact]
    public void A_full_dump_rebuilds_a_tree_whose_manifest_records_another_layout()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        var flat = Layout.Preset("flat");
        File.WriteAllText(Path.Combine(out_, Layout.ManifestName), flat.ToToml());
        File.WriteAllText(Path.Combine(out_, "R.role.sql"), "-- an older flat tree\n");
        File.WriteAllText(Path.Combine(out_, "T.table.sql"), "-- an older flat tree\n");

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Success, r.Code);
        var numbered = Layout.Preset("numbered");
        Assert.Equal(numbered.ToToml(), File.ReadAllText(Path.Combine(out_, Layout.ManifestName)));
        Assert.Equal(
            [".fb-dump.toml", "01_ROLES", "07_TABLES", "11_PROCEDURES", "DATABASE.sql"],
            Directory.GetFileSystemEntries(out_).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(TableFile, File.ReadAllText(Path.Combine(out_, "07_TABLES/T.sql")));
    }

    // ---- all-or-nothing, and the partial escape ----

    [Fact]
    public void A_broken_object_writes_nothing_and_exits_3()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        catalog.BrokenTable("BROKEN");

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out); // the script is not printed either
        Assert.False(Directory.Exists(out_), "the target of a discarded dump must be absent");
        Assert.EndsWith(
            "[WARNING] Skipping table BROKEN: table BROKEN column ID is an identity column with a default, which no declaration makes\n"
            + "[ERROR] the dump is incomplete (1 object(s) skipped); nothing written (--allow-partial produces the incomplete result anyway)\n",
            r.Err);
        Assert.StartsWith(Connecting, r.Err);
    }

    [Fact]
    public void Allow_partial_writes_the_rest_and_exits_3()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        catalog.BrokenTable("BROKEN");

        var r = Run("-o", out_, "--allow-partial");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(
            Connecting + Reading
            + "[WARNING] Skipping table BROKEN: table BROKEN column ID is an identity column with a default, which no declaration makes\n"
            + $"[INFO] Done: {Files} file(s) written to {out_}; 1 object(s) skipped\n",
            r.Err);
        Assert.Equal([".fb-dump.toml", "01_ROLES", "01_ROLES/R.sql", "07_TABLES", "07_TABLES/T.sql",
            "11_PROCEDURES", "11_PROCEDURES/P.sql", "DATABASE.sql"], Tree(out_));
    }

    [Fact]
    public void A_row_skip_taints_the_dump_without_allow_partial()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        catalog.GrantOfUnknownGranteeType("X", "T");

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.False(Directory.Exists(out_));
        Assert.EndsWith(
            "[ERROR] the dump is incomplete (1 privilege skip(s) not dumped); nothing written (--allow-partial produces the incomplete result anyway)\n",
            r.Err);
    }

    [Fact]
    public void A_row_skip_with_allow_partial_writes_and_exits_3()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        catalog.GrantOfUnknownGranteeType("X", "T");

        var r = Run("-o", out_, "--allow-partial");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal(
            Connecting + Reading
            + "[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n"
            + $"[INFO] Done: {Files} file(s) written to {out_}; 1 privilege skip(s) not dumped\n",
            r.Err);
        Assert.Equal([".fb-dump.toml", "01_ROLES", "01_ROLES/R.sql", "07_TABLES", "07_TABLES/T.sql",
            "11_PROCEDURES", "11_PROCEDURES/P.sql", "DATABASE.sql"], Tree(out_));
    }

    [Fact]
    public void A_row_skip_leaves_the_script_written_with_allow_partial()
    {
        catalog.GrantOfUnknownGranteeType("X", "T");

        var r = Run("--allow-partial");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.EndsWith("GRANT SELECT ON T TO USER U1;\n", r.Out);
        Assert.EndsWith(
            "[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n"
            + $"[INFO] Done: {Statements} statement(s) printed as a script; 1 privilege skip(s) not dumped\n",
            r.Err);
    }

    // ---- a write that fails mid-swap: the matrix's weakest row ----

    [Fact]
    public void A_write_that_fails_mid_swap_exits_1_and_leaves_the_old_tree_and_no_staging()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Assert.Equal(ExitCode.Success, Run("-o", out_).Code);
        var table = Path.Combine(out_, "07_TABLES/T.sql");
        var before = Tree(out_);

        // The second rename fails (a mount point, a directory in use): the rollback puts the old
        // tree back, the staging goes, and the run is infrastructure — exit 1, the matrix's row.
        var realMove = Writer.Move;
        try
        {
            Writer.Move = (from, to) =>
            {
                if (Path.GetFileName(from).EndsWith(Writer.StagingSuffix, StringComparison.Ordinal))
                {
                    throw new IOException("the second rename failed");
                }
                realMove(from, to);
            };
            var r = Run("-o", out_);
            Assert.Equal(ExitCode.Infrastructure, r.Code);
            Assert.Equal("", r.Out);
            Assert.Equal(Connecting + Reading + "[ERROR] IOException: the second rename failed\n", r.Err);
        }
        finally
        {
            Writer.Move = realMove;
        }

        Assert.Equal(before, Tree(out_));
        Assert.Equal(Encoding.UTF8.GetBytes(TableFile), File.ReadAllBytes(table));
        Assert.Equal(
            ["tree"],
            Directory.GetFileSystemEntries(dir.Path).Select(entry => Path.GetFileName(entry))
                .Order(StringComparer.Ordinal).ToArray());
    }

    // ---- the tree's collision row: exit 3, nothing written, --allow-partial does not lift it ----

    [Fact]
    public void A_path_collision_is_incomplete_with_nothing_written_and_allow_partial_does_not_lift_it()
    {
        // The pin on the matrix's collision row: Files() must be evaluated inside the try that maps
        // a CollectorException to Incomplete. Hoisted out of the try — the natural tidy-up — the same
        // refusal would surface as exit 1, and a tree's reader would read infrastructure where the
        // truth is "the result cannot be complete". The assertions are the exit code and the stderr
        // line, nothing weaker; the two names differ in case only.
        catalog.Table("ACCOUNT");
        catalog.Table("account");
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        var collision = "[ERROR] table ACCOUNT and table account both write \"07_TABLES/ACCOUNT.sql\" and "
            + "\"07_TABLES/account.sql\": file paths compare case-insensitively (ADR-0002)\n";

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.False(Directory.Exists(out_), "a refused dump must leave no tree");
        Assert.Equal(Connecting + Reading + collision, r.Err);

        // --allow-partial overrides skips, never the collision: one of two same-named files is a
        // false record either way.
        r = Run("-o", out_, "--allow-partial");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.False(Directory.Exists(out_));
        Assert.Equal(Connecting + Reading + collision, r.Err);

        // The script has no paths, so no collision: the same two names print, exit 0 — the lowercase
        // name quoted, as the renderer quotes any identifier the engine would fold.
        var script = Run();
        Assert.Equal(ExitCode.Success, script.Code);
        Assert.DoesNotContain("=====", script.Out);
        Assert.Contains("CREATE TABLE ACCOUNT", script.Out);
        Assert.Contains("CREATE TABLE \"account\"", script.Out);
    }

    // ---- the package body is no skip ----

    [Fact]
    public void A_package_with_a_stale_body_warns_once_and_exits_0()
    {
        catalog.Package("PKG", "package header", "package body", validBody: false);

        var r = Run();
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Contains("package body", r.Out);
        Assert.Equal(1, r.Err.Split("[WARNING] package").Length - 1);
        Assert.StartsWith(Connecting, r.Err);

        // The tree's run walks once all the same: one warning, the file written, exit 0.
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        var tree = Run("-o", out_);
        Assert.Equal(ExitCode.Success, tree.Code);
        Assert.Equal(1, tree.Err.Split("[WARNING] package").Length - 1);
        Assert.True(File.Exists(Path.Combine(out_, "12_PACKAGES/PKG.sql")));
    }

    // ---- --list ----

    [Fact]
    public void List_prints_type_tab_name_for_every_object_and_exits_0()
    {
        var r = Run("--list");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("role\tR\ntable\tT\nprocedure\tP\n", r.Out);
        // The listing is data: no Done line after it.
        Assert.Equal(Connecting + Reading, r.Err);
    }

    [Fact]
    public void List_narrows_to_the_type_given()
    {
        var r = Run("--list", "--type", "proc");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("procedure\tP\n", r.Out);
    }

    [Fact]
    public void List_of_a_type_the_fixture_has_none_of_prints_nothing_and_exits_0()
    {
        var r = Run("--list", "--type", "udf");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Out);
    }

    // ---- the targeted export ----

    [Fact]
    public void A_targeted_export_prints_the_matched_objects_file_and_exits_0()
    {
        // Firebird folds unquoted identifiers to upper case: the spelling on the command line is not
        // the name in the catalog. The match is case-insensitive; the output spells the catalog's.
        catalog.Table("ACCOUNT");

        var r = Run("account");
        Assert.Equal(ExitCode.Success, r.Code);
        // The listing form — the tree golden's own — and nothing else: no preamble file, no blank
        // line after the last block.
        Assert.Equal("-- ===== 07_TABLES/ACCOUNT.sql =====\nCREATE TABLE ACCOUNT (\n  ID SMALLINT\n);\n", r.Out);
        Assert.False(r.Out.EndsWith("\n\n", StringComparison.Ordinal), "stdout ends in a blank line");
        Assert.Equal(Connecting + Reading
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);
    }

    [Fact]
    public void The_type_narrows_the_names_to_its_category()
    {
        var r = Run("P", "--type", "proc");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal($"-- ===== 11_PROCEDURES/P.sql =====\n{ProcedureFile}", r.Out);
        Assert.Equal(Connecting + Reading
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);

        // The same name under a type it does not have answers nothing: missing, and nothing to write.
        r = Run("P", "--type", "table");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + Reading + "[WARNING] Object not found: P\n" + "[ERROR] Nothing to write\n", r.Err);
    }

    [Fact]
    public void A_name_in_two_categories_prints_two_blocks_in_walk_order_and_says_so_once()
    {
        catalog.Table("X");
        catalog.Procedure("X");

        var r = Run("X");
        Assert.Equal(ExitCode.Success, r.Code);
        // The walk's order: the table (phase 8) before the procedure (phase 12), each in its own file.
        Assert.Equal(
            "-- ===== 07_TABLES/X.sql =====\nCREATE TABLE X (\n  ID SMALLINT\n);\n\n"
            + "-- ===== 11_PROCEDURES/X.sql =====\nSET TERM ^ ;\n\nCREATE OR ALTER PROCEDURE X\nAS\nBEGIN END\n^\n\nSET TERM ; ^\n",
            r.Out);
        Assert.Equal(Connecting + Reading
            + "[INFO] \"X\" matched several categories: procedure, table\n"
            + "[INFO] Done: 2 file(s) printed, 0 unchanged; 2 object(s), 0 skipped, 0 not found\n", r.Err);
    }

    [Fact]
    public void A_missing_name_warns_writes_the_found_object_and_exits_3()
    {
        var r = Run("T", "NOPE");
        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("-- ===== 07_TABLES/T.sql =====\n" + TableFile, r.Out);
        Assert.Equal(Connecting + Reading + "[WARNING] Object not found: NOPE\n"
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 1 not found\n", r.Err);
    }

    [Fact]
    public void A_targeted_export_says_what_the_full_dump_says_about_unknown_subject_types()
    {
        // The grants index is read whole whatever the mode: a privilege whose subject type no bucket
        // takes sits in Unmapped here too, and the debug line the full dump says must not go missing
        // because only a slice of the catalog is walked. It never taints — Unmapped is the one
        // by-design omission of either mode.
        catalog.GrantOnUnknownSubjectType("X", "NOWHERE");

        var r = Run("T", "-v");
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(
            "[DEBUG] database=DSN user=(driver default) role=- charset=UTF8 fallback=- isolation=read-committed\n"
            + Connecting + Reading
            + "[DEBUG] 1 privilege(s) of unknown subject types were ignored\n"
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n",
            r.Err);
    }

    [Fact]
    public void A_byte_identical_refresh_writes_nothing_and_touches_no_mtime()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Assert.Equal(ExitCode.Success, Run("-o", out_).Code);
        var table = Path.Combine(out_, "07_TABLES/T.sql");
        var time = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(table, time);

        var r = Run("T", "-o", out_);

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + Reading
            + $"[INFO] Done: 0 file(s) written to {out_}, 1 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);
        // The time the test set is the proof nothing was written at all.
        Assert.Equal(time, File.GetLastWriteTimeUtc(table));
    }

    [Fact]
    public void A_no_op_refresh_is_a_no_op_on_disk()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Assert.Equal(ExitCode.Success, Run("-o", out_).Code);
        // Every entry under this directory, bytes included: the scope is what sees a file appear
        // beside or inside the tree, the hex is what adds a byte change to it. A rewrite that
        // produced the same bytes is invisible here on purpose; catching it is the mtime test's job.
        string[] Snapshot() => Directory
            .EnumerateFiles(dir.Path, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(dir.Path, entry) + ":" + Convert.ToHexString(File.ReadAllBytes(entry)))
            .Concat(Directory.EnumerateDirectories(dir.Path, "*", SearchOption.AllDirectories)
                .Select(entry => Path.GetRelativePath(dir.Path, entry)))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var before = Snapshot();

        var r = Run("T", "-o", out_);

        Assert.Equal(ExitCode.Success, r.Code);
        // Not one entry appeared, changed, or went: no staging beside the tree, no entry changed inside it.
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_hand_edited_file_is_rewritten_to_the_dump_s_bytes_and_the_rest_is_untouched()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Assert.Equal(ExitCode.Success, Run("-o", out_).Code);
        var entries = Tree(out_);
        File.AppendAllText(Path.Combine(out_, "07_TABLES/T.sql"), "/* edit */\n");
        var database = Path.Combine(out_, "DATABASE.sql");
        var role = Path.Combine(out_, "01_ROLES/R.sql");
        var procedure = Path.Combine(out_, "11_PROCEDURES/P.sql");
        var manifest = Path.Combine(out_, Layout.ManifestName);
        var time = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        foreach (var path in new[] { database, role, procedure, manifest })
        {
            File.SetLastWriteTimeUtc(path, time);
        }

        var r = Run("T", "-o", out_);

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(Connecting + Reading
            + $"[INFO] Done: 1 file(s) written to {out_}, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);
        // The edit is gone: the file is the full dump's bytes again — and only that file changed:
        // the tree's entry set is the one the first dump left (a temp beside T.sql would show here).
        Assert.Equal(entries, Tree(out_));
        Assert.Equal(Encoding.UTF8.GetBytes(TableFile), File.ReadAllBytes(Path.Combine(out_, "07_TABLES/T.sql")));
        Assert.Equal(Encoding.UTF8.GetBytes(DatabaseFile), File.ReadAllBytes(database));
        Assert.Equal(Encoding.UTF8.GetBytes(RoleFile), File.ReadAllBytes(role));
        Assert.Equal(Encoding.UTF8.GetBytes(ProcedureFile), File.ReadAllBytes(procedure));
        Assert.Equal(Encoding.UTF8.GetBytes(Layout.Preset("numbered").ToToml()), File.ReadAllBytes(manifest));
        foreach (var path in new[] { database, role, procedure, manifest })
        {
            Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        }
    }

    [Fact]
    public void A_targeted_export_to_a_foreign_target_is_refused_before_anything_connects()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        File.WriteAllText(Path.Combine(out_, "precious.txt"), "keep\n");

        var r = Run("T", "-o", out_);

        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(
            $"[ERROR] {Path.GetFullPath(out_)} is not empty and was not written by fb-dump (no {Layout.ManifestName}); "
            + "refusing to touch it — pass --force to override\n",
            r.Err);
        Assert.Empty(catalog.Calls); // the precheck runs before the connection, targeted or not
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(out_, "precious.txt")));
    }

    [Fact]
    public void A_forced_foreign_target_takes_the_files_and_stays_unmarked()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        File.WriteAllText(Path.Combine(out_, "precious.txt"), "keep\n");

        var r = Run("T", "-o", out_, "--force");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + Reading
            + $"[WARNING] {Path.GetFullPath(out_)} was not written by fb-dump; files were added but the directory stays unmarked (no {Layout.ManifestName})\n"
            + $"[INFO] Done: 1 file(s) written to {out_}, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(out_, "precious.txt")));
        Assert.Equal(Encoding.UTF8.GetBytes(TableFile), File.ReadAllBytes(Path.Combine(out_, "07_TABLES/T.sql")));
        Assert.False(File.Exists(Path.Combine(out_, Layout.ManifestName)), "a forced entry stays unmarked");
    }

    [Fact]
    public void A_new_directory_gets_the_manifest()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("fresh");

        var r = Run("T", "-o", out_);

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(Connecting + Reading
            + $"[INFO] Done: 1 file(s) written to {out_}, 0 unchanged; 1 object(s), 0 skipped, 0 not found\n", r.Err);
        Assert.Equal([".fb-dump.toml", "07_TABLES", "07_TABLES/T.sql"], Tree(out_));
        Assert.Equal(Encoding.UTF8.GetBytes(Layout.Preset("numbered").ToToml()),
            File.ReadAllBytes(Path.Combine(out_, Layout.ManifestName)));
    }

    [Fact]
    public void A_targeted_export_writes_the_recorded_layout_and_refuses_a_mismatch()
    {
        catalog.Table("ACCOUNT");
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        var flat = Layout.Preset("flat");
        File.WriteAllBytes(Path.Combine(out_, Layout.ManifestName), Encoding.UTF8.GetBytes(flat.ToToml()));

        var r = Run("ACCOUNT", "-o", out_);
        Assert.Equal(ExitCode.Success, r.Code);
        // The tree's own layout decides where the file goes: a refresh does not re-lay-out the tree.
        Assert.Equal([".fb-dump.toml", "ACCOUNT.table.sql"], Tree(out_));
        Assert.Equal(Encoding.UTF8.GetBytes("CREATE TABLE ACCOUNT (\n  ID SMALLINT\n);\n"),
            File.ReadAllBytes(Path.Combine(out_, "ACCOUNT.table.sql")));
        Assert.Equal(Encoding.UTF8.GetBytes(flat.ToToml()), File.ReadAllBytes(Path.Combine(out_, Layout.ManifestName)));

        // An explicit --layout must be the recorded one — the Phase 1 usage error, before any connection.
        var manifest = Path.Combine(out_, Layout.ManifestName);
        var callsBefore = catalog.Calls.Count;
        r = Run("ACCOUNT", "-o", out_, "--layout", "plain");
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal($"[ERROR] --layout differs from the layout recorded in {manifest}; "
            + "drop --layout to reuse it, or run a full dump to rebuild the tree\n", r.Err);
        Assert.Equal(callsBefore, catalog.Calls.Count);
    }

    [Fact]
    public void A_targeted_export_of_every_name_missing_writes_nothing_and_exits_3()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");

        var r = Run("NOPE", "ALSO_NOPE", "-o", out_);

        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + Reading
            + "[WARNING] Object not found: NOPE\n"
            + "[WARNING] Object not found: ALSO_NOPE\n"
            + "[ERROR] Nothing to write\n", r.Err);
        Assert.False(Directory.Exists(out_), "nothing to write means nothing on disk");
    }

    [Fact]
    public void A_broken_matched_object_writes_the_others_and_exits_3()
    {
        catalog.BrokenTable("BROKEN");

        var r = Run("T", "BROKEN");

        Assert.Equal(ExitCode.Incomplete, r.Code);
        // BROKEN is dropped by the walk; the match that survived is written.
        Assert.Equal("-- ===== 07_TABLES/T.sql =====\n" + TableFile, r.Out);
        Assert.Equal(Connecting + Reading
            + "[WARNING] Skipping table BROKEN: table BROKEN column ID is an identity column with a default, which no declaration makes\n"
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 2 object(s), 1 skipped, 0 not found\n", r.Err);
    }

    [Fact]
    public void A_row_skip_in_a_matched_object_taints_the_done_line_and_exits_3()
    {
        // The exit uses Dump.Complete, which counts the row skips too: the Done line must say so as
        // well, or the "0 skipped" above the exit 3 reads as a contradiction of the [WARNING] line.
        catalog.GrantOfUnknownGranteeType("X", "T");

        var r = Run("T");

        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("-- ===== 07_TABLES/T.sql =====\n" + TableFile, r.Out);
        Assert.Equal(Connecting + Reading
            + "[WARNING] Privilege on T for grantee \"X\" of unknown type 99 was not dumped\n"
            + "[INFO] Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 0 not found"
            + "; 1 privilege skip(s) not dumped\n", r.Err);
    }

    [Fact]
    public void A_targeted_export_connects_once_reads_once_and_walks_once()
    {
        catalog.BrokenTable("BROKEN");
        catalog.Package("PKG", "package header", "package body", validBody: false);

        // The package is named first; the walk's order puts the tables first anyway.
        var r = Run("PKG", "T", "BROKEN");

        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal(1, catalog.Calls.Count(call => call == "open"));
        Assert.Equal(1, catalog.Calls.Count(call => call == "begin"));
        // The read-only transaction ends by rollback — there is nothing to keep.
        Assert.Equal(1, catalog.Calls.Count(call => call == "rollback"));
        Assert.Equal(1, catalog.Calls.Count(call => call == "dispose"));
        // One read: the same collections the full dump reads, in the same order — the names narrow
        // the walk, never the read.
        Assert.Equal(
        [
            Queries.Dialect, Queries.Database,
            Queries.Roles, Queries.Collations,
            Queries.CatalogColumns, Queries.FunctionsFirebird3, Queries.FunctionArguments,
            Queries.Generators, Queries.Exceptions, Queries.Domains, Queries.FieldDimensions,
            Queries.TablesFirebird3, Queries.TableColumns, Queries.FieldDimensions, Queries.TableDependencies,
            Queries.IndicesFirebird4, Queries.IndexSegments,
            Queries.ViewsFirebird3, Queries.ViewColumns,
            Queries.ProceduresFirebird3, Queries.ProcedureParameters,
            Queries.PackagesFirebird3, Queries.TriggersFirebird3,
            Queries.Privileges, Queries.CharacterSets,
            Queries.Constraints, Queries.ConstraintSegments, Queries.CheckSources, Queries.NotNullColumns,
        ], catalog.Commands.Select(command => command.CommandText).ToArray());
        // One walk, so the walk's warnings once each — and the listing carries only the matches'
        // files, in the walk's order (the table before the package, BROKEN dropped), never the
        // command line's.
        Assert.Equal(1, r.Err.Split("[WARNING] Skipping table BROKEN").Length - 1);
        Assert.Equal(1, r.Err.Split("[WARNING] package").Length - 1);
        Assert.StartsWith("-- ===== 07_TABLES/T.sql =====\n", r.Out);
        Assert.DoesNotContain("DATABASE.sql", r.Out);
        Assert.True(r.Out.IndexOf("07_TABLES/T.sql", StringComparison.Ordinal)
            < r.Out.IndexOf("12_PACKAGES/PKG.sql", StringComparison.Ordinal), "the walk's order, not the given order");
        Assert.EndsWith("[INFO] Done: 2 file(s) printed, 0 unchanged; 3 object(s), 1 skipped, 0 not found\n", r.Err);
    }

    [Fact]
    public void A_collision_between_matched_objects_is_incomplete_and_writes_nothing()
    {
        catalog.Table("ACCOUNT");
        catalog.Table("account");
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");

        var r = Run("ACCOUNT", "account", "-o", out_);

        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.False(Directory.Exists(out_));
        Assert.Equal(Connecting + Reading
            + "[ERROR] table ACCOUNT and table account both write \"07_TABLES/ACCOUNT.sql\" and \"07_TABLES/account.sql\": "
            + "file paths compare case-insensitively (ADR-0002)\n", r.Err);
    }

    // ---- the target is checked before anything connects ----

    [Fact]
    public void A_foreign_target_is_refused_before_anything_connects()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        File.WriteAllText(Path.Combine(out_, "precious.txt"), "keep\n");

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(
            $"[ERROR] {Path.GetFullPath(out_)} is not empty and was not written by fb-dump (no {Layout.ManifestName}); "
            + "refusing to touch it — pass --force to override\n",
            r.Err);
        Assert.Empty(catalog.Calls); // no open, no begin, no command
        Assert.Equal("keep\n", File.ReadAllText(Path.Combine(out_, "precious.txt")));
    }

    [Fact]
    public void Our_tree_with_a_stranger_is_refused_before_anything_connects()
    {
        using var dir = new TempDirectory();
        var out_ = dir.File("tree");
        Directory.CreateDirectory(out_);
        File.WriteAllText(Path.Combine(out_, Layout.ManifestName), Layout.Preset("numbered").ToToml());
        Directory.CreateDirectory(Path.Combine(out_, ".git"));

        var r = Run("-o", out_);
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Contains("a full dump would delete", r.Err);
        Assert.Empty(catalog.Calls);
    }

    // ---- the connection and its failure ----

    [Fact]
    public void A_failed_open_is_infrastructure_and_nothing_else_happens()
    {
        catalog.OpenError = new IOException("no server");

        var r = Run();
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal(Connecting + "[ERROR] IOException: no server\n", r.Err);
        // The factory let the half-open connection go; the run never read a row.
        Assert.Equal(["open", "dispose"], catalog.Calls);
        Assert.Empty(catalog.Commands);
    }

    [Fact]
    public void An_undecodable_blob_gets_the_two_line_charset_hint()
    {
        // Cyrillic "Аа" as WIN1251 stores it — bytes UTF8 refuses, and no fallback was given.
        catalog.Role("R", [0xC0, 0xE0]);

        var r = Run();
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal("", r.Out);
        var lines = r.Err.Split('\n');
        Assert.Equal(5, lines.Length); // the two Info lines, the two hints, and the trailing empty piece
        Assert.Equal(Connecting, lines[0] + "\n");
        Assert.Equal(Reading, lines[1] + "\n");
        Assert.StartsWith("[ERROR] Cannot decode metadata: ", lines[2]);
        Assert.DoesNotContain('\n', lines[2]);
        Assert.Equal(
            "[ERROR] The database charset is probably not UTF8: pass --charset (e.g. WIN1251), "
            + "or --fallback-charset for mixed-encoding metadata",
            lines[3]);
    }

    [Fact]
    public void A_quiet_undecodable_blob_keeps_both_lines_of_the_charset_hint()
    {
        // Quiet silences the Info lines, not the errors — and both lines of the hint are errors:
        // the diagnosis without its advice is no hint at all.
        catalog.Role("R", [0xC0, 0xE0]);

        var r = Run("-q");
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        Assert.Equal("", r.Out);
        var lines = r.Err.Split('\n');
        Assert.Equal(3, lines.Length); // the two hints and the trailing empty piece
        Assert.StartsWith("[ERROR] Cannot decode metadata: ", lines[0]);
        Assert.Equal(
            "[ERROR] The database charset is probably not UTF8: pass --charset (e.g. WIN1251), "
            + "or --fallback-charset for mixed-encoding metadata\n",
            lines[1] + "\n");
    }

    [Fact]
    public void The_catalog_is_disposed_once_even_when_the_read_fails()
    {
        catalog.ThrowOnRead(Queries.Roles, new InvalidOperationException("the roles went away"));

        var r = Run();
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        // The read failed after the walk began; the connection still ends once, and completely:
        // rolled back, the transaction let go, then the attachment.
        Assert.Equal(["rollback", "transaction dispose", "dispose"], catalog.Calls[^3..]);
    }

    [Fact]
    public void A_dispose_that_fails_is_a_debug_line_only()
    {
        catalog.DisposeError = new IOException("dispose failed");

        var r = Run();
        Assert.Equal(ExitCode.Success, r.Code);
        // The failure of letting the connection go is not the run's: the run is done, its output written.
        Assert.Equal(Connecting + Reading + $"[INFO] Done: {Statements} statement(s) printed as a script\n", r.Err);
    }

    [Fact]
    public void A_dispose_that_fails_says_so_under_verbose()
    {
        catalog.DisposeError = new IOException("dispose failed");

        var r = Run("-v");
        Assert.EndsWith("[DEBUG] Could not close the connection cleanly: dispose failed\n", r.Err);
    }

    // ---- one connection, one transaction, one read ----

    [Fact]
    public void The_transaction_is_read_only_and_never_waits()
    {
        Run();
        Assert.Equal(
            FbTransactionBehavior.Read | FbTransactionBehavior.NoWait
            | FbTransactionBehavior.ReadCommitted | FbTransactionBehavior.RecVersion,
            catalog.Behavior);
    }

    [Fact]
    public void Snapshot_isolation_is_concurrency()
    {
        Run("--isolation", "snapshot");
        Assert.Equal(FbTransactionBehavior.Read | FbTransactionBehavior.NoWait | FbTransactionBehavior.Concurrency, catalog.Behavior);
    }

    [Fact]
    public void The_catalog_is_read_exactly_once()
    {
        // The reader's walk: the database's two rows, the catalog's own columns (asked for when the
        // first version-dependent form is chosen), then every collection in the canonical order — the
        // field dimensions as often as a collection needs them, once for the domains and once for the
        // tables' columns. Nothing twice over, nothing re-read.
        var r = Run();
        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal(
        [
            Queries.Dialect, Queries.Database,
            Queries.Roles, Queries.Collations,
            Queries.CatalogColumns, Queries.FunctionsFirebird3, Queries.FunctionArguments,
            Queries.Generators, Queries.Exceptions, Queries.Domains, Queries.FieldDimensions,
            Queries.TablesFirebird3, Queries.TableColumns, Queries.FieldDimensions, Queries.TableDependencies,
            Queries.IndicesFirebird4, Queries.IndexSegments,
            Queries.ViewsFirebird3, Queries.ViewColumns,
            Queries.ProceduresFirebird3, Queries.ProcedureParameters,
            Queries.PackagesFirebird3, Queries.TriggersFirebird3,
            Queries.Privileges, Queries.CharacterSets,
            Queries.Constraints, Queries.ConstraintSegments, Queries.CheckSources, Queries.NotNullColumns,
        ], catalog.Commands.Select(command => command.CommandText).ToArray());
        Assert.Equal(1, catalog.Calls.Count(call => call == "open"));
    }

    [Fact]
    public void A_multiline_failure_is_one_error_line()
    {
        catalog.ThrowOnRead(Queries.Roles, new IOException("boom\nbang"));

        var r = Run();
        Assert.Equal(ExitCode.Infrastructure, r.Code);
        var errors = r.Err.Split('\n').Count(line => line.StartsWith("[ERROR] ", StringComparison.Ordinal));
        Assert.Equal(1, errors);
        Assert.Contains("[ERROR] IOException: boom bang\n", r.Err);
    }

    // ---- the settings are refused before anything connects ----

    [Fact]
    public void An_unknown_charset_is_a_usage_error_before_anything_connects()
    {
        var r = Run("--charset", "NOPE");
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        // The factory's refusal, moved into the settings: it comes before the Connecting line and
        // before the password question a real run would have asked first — the settings' own
        // refusal is answered with no question at all.
        Assert.StartsWith("[ERROR] unknown character set \"NOPE\"; choose from ", r.Err);
        Assert.Contains("UTF8", r.Err);
        Assert.Equal(1, r.Err.Split('\n').Length - 1); // the one line and its closing newline
        Assert.DoesNotContain("[INFO]", r.Err);
        Assert.Empty(catalog.Calls);

        // The fallback charset is refused the same way.
        r = Run("--fallback-charset", "NOPE");
        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.StartsWith("[ERROR] unknown character set \"NOPE\"; choose from ", r.Err);
        Assert.Empty(catalog.Calls);
    }

    // ---- a closed stderr takes the code away with it ----

    [Fact]
    public void The_dump_s_exit_code_comes_out_even_when_stderr_is_gone()
    {
        // A script reads the exit code; a stderr pipe that closed must not turn the run into a crash —
        // and must not turn a refusal into success either.
        Assert.Equal(ExitCode.Success, Cli.Run(["-d", "DSN"], NoEnv, new StringWriter(), new ThrowingWriter("stderr is gone")));

        using var dir = new TempDirectory();
        var file = dir.Write("a-file", "not a directory\n");
        Assert.Equal(ExitCode.Infrastructure,
            Cli.Run(["-d", "DSN", "-o", file], NoEnv, new StringWriter(), new ThrowingWriter("stderr is gone")));
    }

    // ---- the include/exclude filters ----

    [Fact]
    public void A_full_dump_with_an_include_writes_only_the_matching_objects()
    {
        var r = Run("--include", "T*");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n\n"
            + "CREATE TABLE T (\n  ID SMALLINT\n);\n\nGRANT SELECT ON T TO USER U1;\n", r.Out);
        Assert.Equal(Connecting + Reading
            + "[INFO] Done: 4 statement(s) printed as a script; 2 object(s) filtered out\n", r.Err);
    }

    [Fact]
    public void An_exclude_only_command_line_is_a_denied_list_over_everything()
    {
        var r = Run("--exclude", "P");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Equal("SET SQL DIALECT 3;\n\n-- Default character set: UTF8\n\nCREATE ROLE R;\n\n"
            + "CREATE TABLE T (\n  ID SMALLINT\n);\n\nGRANT R TO USER MEMBER;\n\nGRANT SELECT ON T TO USER U1;\n", r.Out);
        Assert.Equal(Connecting + Reading
            + "[INFO] Done: 6 statement(s) printed as a script; 1 object(s) filtered out\n", r.Err);
    }

    [Fact]
    public void The_list_with_the_same_filters_lists_exactly_what_the_dump_would_write()
    {
        var list = Run("--list", "--include", "T*");
        using var dir = new TempDirectory();
        var code = Cli.Run(["-d", "DSN", "--include", "T*", "-o", dir.Path], NoEnv, new StringWriter(), new StringWriter());

        Assert.Equal(ExitCode.Success, list.Code);
        Assert.Equal(ExitCode.Success, code);
        Assert.Equal("table\tT\n", list.Out);
        var sql = Directory.EnumerateFiles(dir.Path, "*.sql", SearchOption.AllDirectories)
            .Select(File.ReadAllText).ToList();
        Assert.Contains(sql, content => content.Contains("CREATE TABLE T"));
        Assert.DoesNotContain(sql, content => content.Contains("CREATE ROLE R"));
        Assert.DoesNotContain(sql, content => content.Contains("CREATE OR ALTER PROCEDURE P"));
    }

    [Fact]
    public void A_selection_that_matches_nothing_writes_nothing_and_exits_3()
    {
        var r = Run("--include", "NOPE*");

        Assert.Equal(ExitCode.Incomplete, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains("[WARNING] --include \"NOPE*\" matched no object", r.Err);
        Assert.Contains("[ERROR] nothing to write", r.Err);
        Assert.DoesNotContain("Done:", r.Err);
    }

    [Fact]
    public void A_type_alone_dumps_just_that_category()
    {
        var r = Run("--type", "procedure");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.DoesNotContain("CREATE TABLE T", r.Out);
        Assert.DoesNotContain("CREATE ROLE R", r.Out);
        Assert.Contains("CREATE OR ALTER PROCEDURE P", r.Out);
        Assert.Contains("; 2 object(s) filtered out", r.Err);
    }

    [Fact]
    public void The_privileges_of_a_filtered_object_are_not_reported_as_system_objects()
    {
        catalog.Grant("U2", 'S', "T");
        var r = Run("--include", "P");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.DoesNotContain("not in the dump", r.Err);
        Assert.DoesNotContain("GRANT SELECT ON T", r.Out);
    }

    [Fact]
    public void Filters_cannot_be_combined_with_object_names()
    {
        var r = Run("--include", "T*", "SOMETABLE");

        Assert.Equal(ExitCode.Usage, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal("[ERROR] --include/--exclude cannot be combined with object names\n", r.Err);
    }

    // ---- the computed columns' apply order and warnings ----

    [Fact]
    public void A_computed_read_moves_its_table_behind_the_read()
    {
        catalog.Table("LC_DEP_A", "ID");
        catalog.Table("LC_DEP_Z", "ID");
        catalog.ComputedReads("LC_DEP_A", "Z_AMOUNT", "LC_DEP_Z");

        // The name order would be A then Z; the read moves Z first — in the listing, which is the
        // dry run, and no warning: the order took the dependency.
        var r = Run("--list");

        Assert.Equal(ExitCode.Success, r.Code);
        var lines = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(Array.IndexOf(lines, "table\tLC_DEP_Z") < Array.IndexOf(lines, "table\tLC_DEP_A"),
            "the read table must come before its reader: " + string.Join(", ", lines));
        Assert.Equal(Connecting + Reading, r.Err);
    }

    [Fact]
    public void A_computed_read_of_a_table_the_filters_left_out_warns()
    {
        catalog.Table("LC_DEP_A", "ID");
        catalog.Table("LC_DEP_Z", "ID");
        catalog.ComputedReads("LC_DEP_A", "Z_AMOUNT", "LC_DEP_Z");

        var r = Run("--include", "LC_DEP_A");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.Contains("[WARNING] computed column LC_DEP_A.Z_AMOUNT reads table LC_DEP_Z, "
            + "which the selection left out of the dump; the CREATE TABLE of LC_DEP_A is refused at apply "
            + "unless LC_DEP_Z exists there", r.Err);
        Assert.DoesNotContain("CREATE TABLE LC_DEP_Z", r.Out);
    }

    [Fact]
    public void A_computed_columns_loop_keeps_the_name_order_and_warns()
    {
        catalog.Table("LOOP_A", "ID");
        catalog.Table("LOOP_B", "ID");
        catalog.ComputedReads("LOOP_A", "X", "LOOP_B");
        catalog.ComputedReads("LOOP_B", "Y", "LOOP_A");

        var r = Run();

        Assert.Equal(ExitCode.Success, r.Code);
        // The loop's tables stay in the name order the no-filter dump always had.
        var lines = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var loopA = Array.FindIndex(lines, line => line.StartsWith("CREATE TABLE LOOP_A", StringComparison.Ordinal));
        var loopB = Array.FindIndex(lines, line => line.StartsWith("CREATE TABLE LOOP_B", StringComparison.Ordinal));
        Assert.True(loopA >= 0 && loopB >= 0 && loopA < loopB, "the loop keeps its name order");
        Assert.Contains("[WARNING] computed columns read each other in a loop no table order can apply: "
            + "LOOP_A.X reads LOOP_B, LOOP_B.Y reads LOOP_A; the tables keep their name order and the first "
            + "CREATE TABLE is refused at apply; add the columns by hand once the tables exist", r.Err);
    }

    [Fact]
    public void A_targeted_export_says_nothing_about_the_computed_reads()
    {
        catalog.Table("LC_DEP_A", "ID");
        catalog.Table("LC_DEP_Z", "ID");
        catalog.ComputedReads("LC_DEP_A", "Z_AMOUNT", "LC_DEP_Z");

        var r = Run("LC_DEP_A");

        Assert.Equal(ExitCode.Success, r.Code);
        Assert.DoesNotContain("[WARNING]", r.Err);
    }

    // ---- the project's config file ----

    [Fact]
    public void A_config_file_supplies_the_database_and_the_list_stays_the_dry_run()
    {
        using var dir = new TempDirectory();
        var config = dir.Write("fb-dump.toml", "database = \"DSN\"\n");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["--config", config, "--list"], NoEnv, stdout, stderr);

        Assert.Equal(ExitCode.Success, code);
        Assert.Contains("table\tT", stdout.ToString());
        Assert.Contains("procedure\tP", stdout.ToString());
        Assert.Equal(Connecting + Reading, stderr.ToString());
    }

    [Fact]
    public void The_config_file_s_password_key_is_refused_with_a_pointer_to_the_environment()
    {
        using var dir = new TempDirectory();
        var config = dir.Write("fb-dump.toml", "password = \"oops\"\n");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["--config", config], NoEnv, stdout, stderr);

        Assert.Equal(ExitCode.Usage, code);
        Assert.Equal("", stdout.ToString());
        Assert.Equal("[ERROR] " + config + ": the password has no config key — it cannot live in a file "
            + "that is meant to be committed; set ISC_PASSWORD, or answer the prompt\n", stderr.ToString());
    }

    [Fact]
    public void An_explicit_config_that_does_not_exist_is_refused_by_its_path()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["--config", "/nowhere/fb-dump.toml", "-d", "DSN"], NoEnv, stdout, stderr);

        Assert.Equal(ExitCode.Usage, code);
        Assert.Contains("/nowhere/fb-dump.toml", stderr.ToString());
        Assert.Contains("does not exist", stderr.ToString());
    }
}
