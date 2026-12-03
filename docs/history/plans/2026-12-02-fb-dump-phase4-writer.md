# fb-dump Phase 4 — Writer & Full CLI (TDD plan)

> **Controller ratification (2026-12-02): R1–R10 ratified as written.**
> (a) R2's row-taint is the AGENTS.md exit-3 rule applied to privilege rows — the escape hatch stays `--allow-partial`.
> (b) Phase-map discrepancy resolved: Phase 4 absorbs the CLI (Tasks 31–32) because Phase 2's Tasks 11–12 already built the arg/config skeleton; the master map's later phases shift up (parity harness, then release/cutover).
> (c) ADR-0003 as proposed (keep `TriggerDdl = 19`; `isql -nodbtriggers` is the operator's switch) — the ADR file lands with Task 33.


> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make `fb-dump` dump: one run connects, reads the catalog once, walks it once, and writes — the single apply-order script to stdout, the tree to `--out` (atomic swap, in-place fallback), a targeted refresh of changed files only, `--list` — with the exit-code matrix of AGENTS.md enforced by a programmatic skip channel, the DDL-trigger residual decided by an ADR, and the product proven live against the committed self-goldens.

**Architecture:** The engine's walk becomes the run's unit: `Collector.Walk` returns a `Dump` (artifacts in walk order + every `Skip`), one object's failure dropping that object and nothing else (the Python `cli.Collector` rule, now programmatic); the script and the tree are two views over one `Dump`, so one run never walks twice. A new `Writer` (filesystem only, Firebird-ignorant) writes files as UTF-8 bytes without a BOM, replaces a tree by staging-next-to-target + rename with crash recovery, rebuilds in place when the target cannot be renamed, refreshes a tree file-by-file behind a byte compare, and refuses targets that are not fb-dump's (`--force` overrides). `Selection` resolves names/`--type` over `Categories.Of`. `Cli.Decide` grows past the connection settings in the order its doc already promises: precheck the target, report the settings, connect, read, dispatch, exit. An ADR closes the Phase 3 DDL-trigger question; a user doc gives the restore limits a home. The exit gate is the NativeAOT binary dumping the live fixture DB to exactly the committed golden bytes.

**Tech Stack:** .NET 10, the existing Phase 1–3 pieces only (`System.IO` for the writer — no new packages); xUnit v3 with temp directories; isql + the private Firebird 5.0.3 (tools/live-check) for the gate.

**Spec:** AGENTS.md (hard rules, exit codes, Known restore limits); ADR-0002 (canonical output, feature parity, 1.x manifest compatibility); the Python 1.x writer/CLI as the *behavioral* reference (`firebird-dump-schema-deprecated/fb_dump/{writer,cli,selection}.py`, `tests/{test_writer,test_review_fixes,test_expertise_fixes,test_units,test_cli,test_selection}.py`) — structure and guarantees, not bytes; `tools/live-check/README.md` (the live recipe).

**Scope boundary (master plan):** Phase 4 = writer + the *full* CLI (list, full dump, targeted export, exit codes). Phase 5 = release & cutover (CI on 3 OS, release workflow, README EN/RU, knowledge-base port, soak on real schemas, tag) — nothing of it here, except that Phase 4's `docs/applying-the-script.md` is written so the Phase 5 README can link it. The brief's "Phase 5 = CLI / Phase 8 = docs" does not match the master plan (Phases 0–5; Phase 4 is "Writer & full CLI") — this plan follows the master plan and the brief's own list of what Phase 4 must define; the docs task (33) is self-contained and moves wholesale if the controller's map differs.

## Rulings this plan takes (ratify or flip before dispatch)

> **Controller amendments (2026-12-02, post Task 26 review):**
> **R2a** — `Describe()`'s privilege label is `"N privilege skip(s) not dumped"` (not "row(s)"): the records are per grantee-group / per aggregate, not per row; the true row counts live in each `Why` and on stderr. The plan's example strings flip accordingly; test (c) gains a `Describe()` assertion.
> **R3a** — the harness can no longer fail on a skipped object (`All`/`Collect` drop the `Dump`): Task 34's gate must treat a `Skipping` warning in stderr as a gate failure.

Each is pinned by a test; flipping one after dispatch is a reviewed change, never a quiet edit.

- **R1 — Layout injection.** Every generator's path comes from `ctx.Layout` (new, additive, default `numbered`); the static `Numbered` fields go. The goldens do not move a byte.
- **R2 — Skip channel.** A `Skip` is "the catalog had it, the output lacks it". Two kinds: an *object* skip (its generator threw — its file is absent) and a *row* skip (a privilege the grants layer could not write). **Both taint**: a full dump writes nothing without `--allow-partial`; with it, writes and still exits 3. Targeted writes the rest and exits 3. **Flag — supersedes 1.x:** Python kept row skips at warning level (exit 0). Rationale: the exit code is what scripts read, and a dump missing a GRANT is as unfaithful as one missing a table. By-design omissions do **not** taint: `GrantIndex.Unmapped` (debug line), `Unconsumed` (info line), the dialect assumed 3, a collection re-read on the fallback connection, a package body / computed expression dumped *as stored* (warning, exit 0 — nothing is missing).
- **R3 — One walk.** One run = one `Collector.Walk`. The walk's warnings are emitted once because nothing else walks. The harness's `--tree` is a second *context* (stubs off) and walks again by design; the product never produces both views in one run.
- **R4 — Collision.** A case-insensitive path collision stays Phase 3's `CollectorException` (nothing grouped): exit 3, nothing written, **`--allow-partial` does not override**. **Flag — supersedes 1.x**, which wrote the first claimer's file under `--allow-partial`. Rationale: a tree with one of two same-named objects is a false record either way; the message names both. The script view has no paths and is unaffected.
- **R5 — stdout bytes.** The full dump's stdout is exactly `Dump.Script()` (one closing `\n`, no blank line — the golden's bytes); a targeted export's stdout is the listing form `-- ===== {path} =====\n{content}` per file joined by `\n` — byte-identical to `tests/Fixtures/goldens/livecheck.tree.txt`'s format. **Flag — supersedes 1.x**, whose `print` left a trailing blank line after both.
- **R6 — In-place triggers.** cwd inside the target: explicit. Parent not writable: the staging creation fails with `UnauthorizedAccessException` → in place (a read-only filesystem then propagates as `IOException`, correctly: it cannot be rebuilt in place either). Mount point / Windows directory in use: caught by the `out_dir → previous` rename failing → in place. **No `ismount`/`os.access` probe exists in .NET**; the rename failure is the mount's detector. The fallback is seam-tested (`Writer.Move`), the cwd and permission cases for real.
- **R7 — Targeted writes.** `UpdateTree` rewrites only files whose bytes differ (mtime untouched otherwise); a changed file is written under a temporary name beside it and renamed over the target — no half-written file is visible under its name in either mode. **Flag — canonical improvement over 1.x** (which rewrote every given file in place).
- **R8 — Exit codes of refusals.** `WriterException` → 1 (the Python `EXIT_INFRA`; ADR-0002 keeps exit codes). An unknown `--charset` → 2 (the factory's `ConfigException`; 1.x gave 1 from the driver — canonical improvement, kept).
- **R9 — ADR-0003.** The DDL-trigger phase stays at 19. See Task 33 and the report.
- **R10 — Diagnostics.** Every line is a `[TAG] message` line: the generic failure folds its message to one line (`CatalogText.OneLine`). Levels follow 1.x: `Connecting`/`Reading the schema`/`Done`/`Unconsumed` at Info, the settings line/`Unmapped`/fallback summary/rename fallback at Debug.

## Global Constraints (carried + phase-specific)

- All Phase 1–3 rules (AGENTS.md): `\n`-only, no BOM, invariant numbers, ordinal compares everywhere (names, strangers, paths — never the default comparer), NO-WAIT read-only transactions through `CatalogConnectionFactory` (the CLI opens **one** `ResilientCatalog` per run and disposes it in `finally`; a close failure is a Debug line), serial tests with a `LogScope` per Log-touching test class, commits with no AI mentions, the whole suite before every commit, AOT clean with no new diagnostic.
- **The writer writes bytes, never a `TextWriter`:** `File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content))` — the content is already LF by `Renderer`; a temp-then-rename for every file that lands under an existing tree name. The manifest is `layout.ToToml()` as bytes, written last.
- **Atomicity contract** (what the README-level doc may claim): a full dump's tree is swapped whole — a reader sees the old tree or the new one, except for the two syscalls between the renames when `out_dir` does not exist (a crash there is recovered on the next run: `.{name}.fb-dump-old` with a manifest and no target → moved back). In place: every entry appears atomically (rename), the tree is mixed only between the old entries' removal and the new ones' move. A targeted refresh: per file atomic, not atomic as a set (1.x parity — the full dump is the atomic one).
- **No partial writes visible:** a failure before the swap leaves the old tree intact and no staging anywhere (parent or in-place); a failure of the second rename restores the previous tree before rethrowing; the fallback path never removes the staging that holds the only copy of the new tree.
- **Ordinal everywhere in the writer:** strangers are reported in ordinal name order; the allowed set is a set of names compared ordinally; the tree's files are written in walk order (already canonical) — never sorted by the file system.
- **Exit-code matrix:**

  | Situation | Code | On disk / stdout |
  | --- | --- | --- |
  | args, layout, settings refused | 2 | nothing |
  | target refused (`WriterException`) — precheck or write | 1 | nothing (precheck) / old tree intact (write) |
  | connect or read fails (`FbException`, `CatalogCharsetException`, other) | 1 | nothing |
  | full dump with skips, no `--allow-partial` | 3 | nothing |
  | full dump with skips, `--allow-partial` | 3 | written, minus the skipped |
  | full dump, no skips | 0 | written |
  | tree path collision (any `--allow-partial`) | 3 | nothing |
  | targeted: every name found, every object written | 0 | written |
  | targeted: a name missing, or an object failed | 3 | the rest written |
  | targeted: nothing to write | 3 | nothing |
  | a write fails mid-way (swap) | 1 | old tree intact, no staging left |

- **The order of decisions in `Cli.Decide` after the settings** (each before the next): precheck `--out` → the Debug settings line → `Connecting (…)` → open the catalog → `Reading the schema...` → `ReadAll` → the mode → `Done` → dispose. The target is checked **before connecting** (a doomed `--out` is reported in milliseconds).
- **Phase 4 may make ADDITIVE edits to Phase 2/3 surfaces** where a task says so (`DdlContext.Layout`, `DdlContext.Skips`, `RenderGrants`'s optional collector, `Categories`/`Entry` made public, `ListCommand.Objects`'s filter); nothing else crosses the boundaries. The Phase 3 exact-string tests and the goldens stay green without edits.
- **Verification ladder:** exact-string unit tests → temp-directory filesystem tests (symlink/chmod cases skip where the platform or user cannot make the condition, saying why) → offline CLI end-to-end over the `FakeConnection` seam → **the live gate** (Task 34): the AOT binary's bytes against the committed goldens, the round-trip through the product, the in-place path, the fallback charset.

## Review Focus

1. **Partial-write windows** — a code path that removes the staging after the fallback was chosen (the caller left with neither tree); a rename whose failure leaves `out_dir` absent and `previous` present without the rollback; an `UpdateTree` that writes in place. → Tasks 27–29 pins: the supplied-staging fallback test, the rollback test, the temp-name assertion.
2. **Symlinks and permission edges — only what 1.x handles:** `--out` a link to a directory means its target (resolved); `_remove` unlinks a link, never its target; a link to a file at `--out` is "not a directory". Nothing else (no ownership, no ACL, no hard links). → Task 28.
3. **The writer's contract with `Log`:** exactly one warning per fallback/rename event, the `Could not remove the previous tree` warning only when it still exists, no Info from the writer itself (the CLI owns `Done`). A test asserts stderr *exactly*, not `Contains`.
4. **`update_tree`'s "unchanged" definition:** byte equality of the whole file (`ReadAllBytes` vs the content's UTF-8 bytes), nothing else — not length, not mtime, not a hash. A BOM or a CRLF on disk is a change and is rewritten. → Task 29 pins both.
5. **The skip channel's boundaries:** a generator that logs a row skip *and then* throws (the object is dropped; its row skip is recorded twice in the summary? — the task rules: `ObjectsSkipped` counts it once; `RowsSkipped` is reported as recorded, the reviewer checks the summary line reads true); `Unmapped`/`Unconsumed` never taint; the package-body warning never taints. → Task 26.
6. **One walk, one connection:** the CLI calls `Collector.Walk` once per run (the package-body warning appears once in stderr; the fake connection sees each catalog query once, `open` once, `dispose` once). → Task 31.
7. **Culture and case leaks in the writer:** `Ordinal` for every name comparison (`allowed`, strangers); the cwd check is a *path* comparison — `Path.GetRelativePath(outDir, cwd)` is `""`, or neither fully qualified nor starting with `..` — never a culture-aware `StartsWith`; numbers in messages invariant.
8. **A second walk hidden in a convenience wrapper** — `Collector.All/Collect/Script` must delegate to `Walk` (never re-implement); `Dump.Files()`/`Script()` are pure functions of the artifact list.
9. **The ADR's premise** — "COMMENT ON, GRANT, REVOKE and ALTER DATABASE do not fire DDL triggers" (README.ddl_triggers.txt, identical at 3.0/4.0/5.0; re-verified against the engine's master on 2026-12-02) and `isql -nodbtriggers` (owner/SYSDBA) — cited, not paraphrased.
10. **AOT:** no `Directory.Exists`-style API is AOT-unsafe, but `FileSystemInfo.ResolveLinkTarget`, `Directory.CreateSymbolicLink` (tests only) and `File.Move(…, overwrite)` must be checked by the publish at Task 34 — zero fb-dump diagnostics.

---

### Task 25: The layout reaches every generator

**Files:**
- Modify: `src/FbDump/Ddl/DdlContext.cs` (additive `Layout Layout { get; init; }`, default `Layout.Preset(Layout.DefaultPreset)`; `For(snapshot, isKeyword, stubs = false, Layout? layout = null)` sets it), `src/FbDump/Ddl/{SimpleCategories,Domains,Tables,Constraints,Indices,Routines,ViewsPackagesTriggers,DatabasePreamble}.cs` — delete the `static readonly Layout Numbered` fields; `ctx.Layout.PathFor(CategoryKey.X, name)` and `ctx.Layout.DatabaseFile` at every path site (24 sites, `grep -n Numbered src/FbDump/Ddl` → 0 hits after).
- Test: `tests/FbDump.Tests/Ddl/CollectorTests.cs` (add).

**Interfaces:**
- `DdlContext.Layout`: "the layout the paths of this run come from — numbered unless the run says otherwise; the tree's manifest records the same one".
- `DdlContext.For(CatalogSnapshot snapshot, Func<string, bool>? isKeyword, bool stubs = false, Layout? layout = null)` — the harness's three-argument calls compile unchanged and mean numbered.

**Steps:**
- [ ] **Step 1: Failing tests** — (a) the one-object-per-category snapshot under `DdlContext.For(snapshot, Keywords.IsKeyword, layout: Layout.Preset("flat"))` collects `["DATABASE.sql", "R.role.sql", "C.collation.sql", "U.external_function.sql", "G.generator.sql", "E.exception.sql", "D.domain.sql", "T.table.sql", "IX.index.sql", "F.function.sql", "V.view.sql", "P.procedure.sql", "PKG.package.sql", "TR.trigger.sql"]`; (b) a custom layout (`LayoutLoader.FromToml("base = \"plain\"\ndatabase = \"00_DATABASE.sql\"\n[dirs]\ntable = \"Таблицы\"\n[files]\nindex = \"{name}.index.sql\"", "t")`) puts a table **and its constraints' artifacts** in one file `Таблицы/T.sql`, the index at `INDICES/IX.index.sql`, the preamble at `00_DATABASE.sql`, and the charset alters/comments at the same `00_DATABASE.sql`; (c) the collision message under `plain` (controller erratum 2026-12-02: the plain preset's dir is `TABLES` — uppercase like the plan's own `INDICES` example; pinned by CollectorTests): `table MY and table my both write "TABLES/MY.sql" and "TABLES/my.sql": file paths compare case-insensitively (ADR-0002)`; (d) `DdlContext.For(snapshot, null)` has `Layout == Layout.Preset("numbered")`.
- [ ] **Step 2:** `dotnet test -- --filter-class FbDump.Tests.CollectorTests` → FAIL. **Step 3:** implement; the static fields go. **Step 4:** the **whole** suite green — `GoldensTests`, every Phase 3 exact-string test and `tests/Fixtures/goldens/*` untouched (that is the proof the default moved nothing); `dotnet build` 0 warnings.
- [ ] **Step 5:** Commit `feat: the layout reaches every generator`.

**Reviewer:** a site still reading a static layout; `For`'s parameter optional; the harness (`tools/live-check/Program.cs`) compiles unchanged; no golden diff.

### Task 26: The walk survives one object and records what it dropped

**Files:**
- Create: `src/FbDump/Skip.cs`, `src/FbDump/Ddl/Dump.cs`.
- Modify: `src/FbDump/Ddl/Collector.cs` (`Walk` public, the catch, the wrappers; the `CollectorException` doc's "Phase 4's CLI turns this into…" → the truth), `src/FbDump/Ddl/DdlContext.cs` (`Skips`), `src/FbDump/Catalog/Grants/GrantRenderer.cs` (`RenderGrants` optional collector — additive), `src/FbDump/Ddl/Grants.cs` (passes `ctx.skips`), `src/FbDump/Ddl/DatabasePreamble.cs` (the count becomes a `Skip`).
- Test: `tests/FbDump.Tests/Ddl/DumpTests.cs` (new), `tests/FbDump.Tests/Catalog/GrantsTests.cs` (add), `tests/FbDump.Tests/Ddl/DatabasePreambleTests.cs` (add).

**Interfaces:**
```csharp
/// Something the catalog has and the output lacks — the run's result is incomplete (ExitCode.Incomplete).
/// What names the owner ("table ACCOUNT", "database", "privilege on T"); Why is one line, the warning's own text.
public sealed record Skip(string What, string Why);

/// One walk's result: everything written and everything not. The two views are pure functions of the artifact list.
public sealed class Dump
{
    public IReadOnlyList<Artifact> Artifacts { get; }        // walk order; a skipped object's are absent
    public IReadOnlyList<Skip> ObjectsSkipped { get; }       // the walk's catch: a generator threw, the object's file is absent
    public IReadOnlyList<Skip> RowsSkipped { get; }          // the context's: a privilege row the grants layer could not write
    public bool Complete => ObjectsSkipped.Count == 0 && RowsSkipped.Count == 0;
    /// "" when complete; else "1 object(s) skipped", "2 privilege row(s) not dumped", or both joined by "; ".
    public string Describe();
    public IReadOnlyList<(string Path, string Content)> Files();   // the tree view: grouped per path, walk order; throws CollectorException
    public string Script();                                        // the script view: sorted by phase, rendered
}

public static class Collector
{
    public static Dump Walk(CatalogSnapshot snapshot, DdlContext ctx);                                          // the whole database
    internal static Dump Walk(CatalogSnapshot snapshot, DdlContext ctx, IReadOnlyList<Categories.Entry> entries, bool preamble); // a subset (targeted)
    // unchanged signatures, now one line each over Walk: All → .Artifacts, Collect → .Files(), Script(snapshot, ctx) → .Script()
}
```
- `DdlContext` gains `public IReadOnlyList<Skip> Skips => skips; internal readonly List<Skip> skips = [];` — "the rows the run could not write; the grants layer records them, the walk copies them into `RowsSkipped`".
- `GrantRenderer.RenderGrants(IEnumerable<PrivilegeRow> privileges, string ns, string subject, string? owner = null, Func<string, bool>? isKeyword = null, IList<Skip>? skips = null)` — at each existing warning site one entry is added: `new Skip($"privilege on {subject}", "the grantee type could not be read")` / `new Skip($"privilege on {subject}", $"grantee {Layout.Quote(name)} of unknown type {type}")`; the warning texts are unchanged (GrantsTests pin them). `RenderDatabaseGrants` keeps `(Stmts, Skipped)`.
- `DatabasePreamble`: `if (skipped > 0) { Log.Warning(<unchanged>); ctx.skips.Add(new Skip("database-level privileges", $"{skipped.ToString(CultureInfo.InvariantCulture)} of an unknown kind were not dumped")); }`.
- The catch, per bunch (the database's first, then every object): `catch (Exception ex)` → `Log.Warning($"Skipping {owner}: {CatalogText.OneLine(ex.Message)}")` + `ObjectsSkipped.Add(new Skip(owner, CatalogText.OneLine(ex.Message)))`; the walk goes on. Everything is caught (1.x's rule: one object must not sink the run); the exit code and the warning make it visible.
- `Files()` carries Phase 3's claim logic verbatim (claims keyed `ToLowerInvariant`, `CollectorException` with the same message).

**Steps:**
- [ ] **Step 1: Failing tests** — (a) two tables, one with an identity column carrying a default (the `Tables.Column` fail-loud input) → `Artifacts` holds only the good table's, `ObjectsSkipped == [Skip("table BROKEN", "table BROKEN column ID is an identity column with a default, which no declaration makes")]`, stderr exactly `[WARNING] Skipping table BROKEN: table BROKEN column ID is an identity column with a default, which no declaration makes\n`, `Complete == false`, `Describe() == "1 object(s) skipped"`; (b) a privilege on table T with `UserType == 99` → T is in the dump, `RowsSkipped == [Skip("privilege on T", "grantee \"X\" of unknown type 99")]`, the GrantsTests warning line once, `Describe() == "1 privilege row(s) not dumped"`; both kinds together → `"1 object(s) skipped; 1 privilege row(s) not dumped"`; (c) a database-level unknown privilege → `RowsSkipped` holds `("database-level privileges", "2 of an unknown kind were not dumped")`; (d) **the package body is no skip:** `HasValidBody == false` → `Complete == true`, the body statement in `Script()`, stderr exactly `[WARNING] package "PKG"'s header was altered after its body was written; the RECREATE PACKAGE BODY may be refused at apply\n` — **once** after `Walk` + `Script()` + `Files()` (R3: the views do not walk); (e) `Walk(snapshot, ctx, [the table's entry], preamble: false)` → only that table's artifacts, no database file; (f) the wrappers equal the views and `Collect` still throws the Phase 3 `CollectorException`; (g) `RenderGrants` without the collector behaves as before (GrantsTests unchanged) and with it records one entry per skipped row.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite; `GrantsTests` untouched except the added rows.
- [ ] **Step 5:** Commit `feat: the walk survives one object and records what it dropped`.

**Reviewer:** Focus 5 and 8; `CatalogText.OneLine` on every recorded message (one line per `[WARNING]`); the catch wraps the preamble's bunch too (it has no fail-loud path by design — no test contrives one; read the clause); the `Dump` copies `ctx.skips` at the end of the walk, so a row skip recorded by an object that then threw is counted in both lists (ruled: the summary reads true either way).

### Task 27: Writer I — the target's rules and the swap

**Files:**
- Create: `src/FbDump/Writer.cs`.
- Modify: `src/FbDump/Layout.cs` (additive `TopLevelEntries()`, `OwnsRootFile(string)`).
- Test: `tests/FbDump.Tests/WriterTests.cs` (new — holds a `LogScope` for the writer's warnings), `tests/FbDump.Tests/LayoutTests.cs` (add).

**Interfaces:**
```csharp
/// The output location cannot be used as it stands: a file where a directory is wanted, a directory that is not ours, entries a full dump would delete. The CLI maps it to ExitCode.Infrastructure.
public sealed class WriterException(string message) : Exception(message);

public static class Writer
{
    internal const string InPlaceStaging = ".fb-dump-new";           // inside the target, for the in-place rebuild
    internal const string StagingSuffix = ".fb-dump-new";            // parent/.{name}.fb-dump-new
    internal const string PreviousSuffix = ".fb-dump-old";           // parent/.{name}.fb-dump-old

    /// The seam over Directory.Move — the one filesystem step a test must be able to fail (a mount point, a directory in use). Static state like CatalogConnectionFactory's seams; a test that replaces it restores it in finally.
    internal static Action<string, string> Move { get; set; } = (from, to) => Directory.Move(from, to);

    /// The same checks ReplaceTree/UpdateTree run, before the catalog is read. layout null = no unowned-entries check (a targeted export deletes nothing).
    public static void Precheck(string outDir, bool force = false, Layout? layout = null);

    /// out_dir with exactly files + the manifest; the count of files written (manifest excluded). Swap path; the in-place rebuild is Task 28.
    public static int ReplaceTree(IReadOnlyList<(string Path, string Content)> files, string outDir, string manifest, bool force = false, Layout? layout = null);
}
```
- `Layout.TopLevelEntries()` → `{ DatabaseFile } ∪ { Dirs.Values.Where(d => d.Length > 0).Select(d => d.Split('/')[0]) }`; `Layout.OwnsRootFile(name)` → true for `DatabaseFile`; else for each category whose dir is `""`: the suffix of its template (`Path.GetExtension`), and true when there is none or `name.ToLowerInvariant().EndsWith(suffix.ToLowerInvariant(), StringComparison.Ordinal)`; else false.
- Resolution: `Path.GetFullPath(outDir)`; then, when the result is a link whose target exists, the final target (`ResolveLinkTarget(true)`) — `--out` being a link to a directory means that directory, as 1.x's `resolve()` meant.
- `CheckTarget`: exists and is not a directory (`File.Exists` or a link to a file) → `WriterException($"{outDir} exists and is not a directory")`; foreign (a directory with ≥ 1 entry and no manifest) and `!force` → `WriterException($"{outDir} is not empty and was not written by fb-dump (no {Layout.ManifestName}); refusing to touch it — pass --force to override")`.
- `CheckUnownedEntries(outDir, layout, force)`: null layout or no directory → return. `allowed = layout.TopLevelEntries() ∪ {ManifestName, InPlaceStaging}` plus the recorded layout's (`LayoutLoader.LoadManifest`; a `LayoutException` → none recorded — the tree is still "ours" by its manifest's presence). An entry is ours when its name is in `allowed`, or it is not a directory and `layout.OwnsRootFile(name)` or the recorded one does. Strangers: names, ordinal order; any and `!force` → `WriterException($"{outDir} contains entries a full dump would delete: {first 5, ", "-joined}{", …" when more} — move them out (keep the tree in its own directory) or pass --force")`.
- The swap, in order: (1) recovery — `Directory.Exists(previous) && !Directory.Exists(outDir) && File.Exists(previous/manifest)` → `Move(previous, outDir)`; (2) the two checks; (3) `Directory.CreateDirectory(parent)`, then — inside the access-denied `try` of Task 28 — `Remove(staging)`, `Remove(previous)`, `Directory.CreateDirectory(staging)`; (4) write the files then the manifest into staging (`WriteFiles`: `Path.Combine(root, relative.Split('/'))`, `Directory.CreateDirectory` of the parent, `File.WriteAllBytes`) — any exception → `Remove(staging)`, rethrow; (5) target absent → `Move(staging, outDir)`, done; (6) `Move(outDir, previous)`, `Move(staging, outDir)`; if the second fails: `Move(previous, outDir)` and rethrow (the outer handler then removes the staging); (7) `try { Directory.Delete(previous, recursive: true) } catch { }`; still there → `Log.Warning($"Could not remove the previous tree {previous}; delete it by hand")`.
- `internal static void Remove(string path)`: a directory and not a link → `Directory.Delete(path, recursive: true)`; a file or a link (to anything) → `File.Delete`; nothing → no-op. Every removal of a tree entry goes through it (Task 28's in-place loop included).

**Steps:**
- [ ] **Step 1: Failing tests** (temp directories; each asserts the parent's listing exactly) — creates (`DATABASE.sql` bytes == `Encoding.UTF8.GetBytes("SET SQL DIALECT 3;\n")`, the manifest bytes == `ToToml()`, no empty category directories, parent == `["schema"]`); replaces (A gone, B present, no leftovers); refuses a foreign directory (`precious.txt` survives) unless forced; target is a file (the file untouched); unowned entries (`.git/`, `README.md`, `stray.sql` → the message names `.git, README.md, stray.sql`; forced → all gone); switching layouts is not foreign (numbered → plain; `07_TABLES` gone); a flat tree owns its root files; crash recovery (`.schema.fb-dump-old` with a manifest and no `schema`, a junk `.schema.fb-dump-new` → restored, replaced, parent == `["schema"]`); a stale `.fb-dump-old` without a manifest is garbage, not restored; a failure while writing (`[("X","a"), ("X/Y.sql","b")]` — the second mkdir fails) leaves the old tree intact, the exception propagates, parent == `["schema"]`; the rollback when the second move fails (`Writer.Move` throws `IOException` when `from` ends with `.fb-dump-new` → old content back, nothing left, the exception propagates); the undeletable previous (a `0o500` subdirectory inside the old tree, `force: true` → the warning line exactly `[WARNING] Could not remove the previous tree {previous}; delete it by hand\n`, the new tree in place; skip on Windows/root, chmod back in `finally`); `Precheck` refuses a foreign dir and our tree with `.git` without creating anything, passes for a targeted export (`layout: null`); `TopLevelEntries`/`OwnsRootFile` rows (`flat`: `ANY.table.sql` true; `numbered`: `notes.sql` false, `DATABASE.sql` true; a template without an extension → everything true).
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite; 0 warnings.
- [ ] **Step 5:** Commit `feat: the writer replaces a tree by a swap`.

**Reviewer:** Focus 1, 2, 7; every message is one line; `Remove` is the only remover; the manifest is written after the files (a crash during the files leaves a staging without a manifest — never a restored "previous").

### Task 28: Writer II — the in-place rebuild

> **Controller note (2026-12-02, from the Task 27 review):** swap-step (3)'s `Remove(previous)` sits inside the access-denied `try`, but an `UnauthorizedAccessException` there can mean "run N left an undeletable `previous`" (its step (7) warned), not "the parent is not writable". The fallback warning must not assert the parent diagnosis for that state — either fold the OS message into the Debug line (`CatalogText.OneLine`) so both readings stay true, or branch on it; pick one and pin it with a test (previous undeletable → in place, the warning names what actually happened).

**Files:** Modify `src/FbDump/Writer.cs`. Test: `tests/FbDump.Tests/WriterTests.cs` (add).

**Interfaces:**
- `static bool NeedsInPlace(string outDir, string cwd)`: `Path.GetRelativePath(outDir, cwd)` is `""`, or is neither fully qualified (another root — Windows drives) nor starting with `..` (the cwd is the target or under it).
- `static int ReplaceInPlace(files, outDir, manifest, string? staging)`: own staging = `outDir/.fb-dump-new` — `Remove`, create, write files + manifest, any exception → `Remove(staging)`, rethrow; a supplied staging already holds them. Then every entry of `outDir` except the staging → `Remove`; every entry of the staging → `Move(entry, outDir/name)`; the staging itself removed (`Directory.Delete` for own, `Remove` for supplied). Returns the count.
- `ReplaceTree` after the checks: `if (NeedsInPlace(outDir, Environment.CurrentDirectory)) { Log.Debug($"{outDir} cannot be renamed (the current directory is inside it); rebuilding it in place"); return ReplaceInPlace(files, outDir, manifest, null); }`. The three staging steps of the swap's (3) sit in a `try` whose `catch (UnauthorizedAccessException)` logs the same Debug line ("the parent is not writable") and goes in place with no staging. The first rename (`out_dir → previous`): `catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)` → `Log.Debug($"{outDir} cannot be renamed ({CatalogText.OneLine(ex.Message)}); rebuilding it in place")`, `inPlace = true` — and the in-place call sits **after** the try/catch that removes the staging on failure (R6, Focus 1).

**Steps:**
- [ ] **Step 1: Failing tests** — cwd inside the tree (`Environment.CurrentDirectory = out` in try/finally; `Path(".")`): the directory survives (`Directory.Exists` of the cwd, `DATABASE.sql` NEW inside it), the old file gone, no `.fb-dump-old`, no `.fb-dump-new`, parent == `["schema"]`, stderr under Verbose == `[DEBUG] {out} cannot be renamed (the current directory is inside it); rebuilding it in place\n`; a link `link → real` as `--out`: `real` holds the new tree, `link` is still a link, no `.link.fb-dump-*`; the parent not writable (`chmod 0o555`; skip on Windows and where chmod has no effect — root): in place, parent == `["schema"]`; the target cannot be renamed (the seam throws `IOException` for `from == outDir`): in place **from the supplied staging** — both files present, old gone, parent == `["schema"]`, the Debug line with the folded message; a failure during the in-place staging write (cwd inside + `[("X","a"),("X/Y.sql","b")]`): old tree intact, no `.fb-dump-new` inside, the exception propagates; `Remove` on a symlink to a file (the link goes, the target stays), a symlink to a directory (the link goes, the target's content stays), a missing path (no-op) — skip where a symlink cannot be created, saying why; `--out` a link to a *file* → "exists and is not a directory".
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite.
- [ ] **Step 5:** Commit `feat: the writer rebuilds a tree in place when it cannot be swapped`.

**Reviewer:** Focus 1, 2; the fallback is chosen before any cleanup can run; the cwd test restores the cwd before the temp directory is disposed; `NeedsInPlace` takes the cwd as a parameter (testable without process state).

### Task 29: Writer III — the targeted refresh, the listing form

**Files:** Modify `src/FbDump/Writer.cs`. Test: `tests/FbDump.Tests/WriterTests.cs` (add), `tests/FbDump.Tests/GoldensTests.cs` (add one).

**Interfaces:**
```csharp
/// Writes only the files whose bytes differ; stale files are left alone (a full dump prunes them). The manifest is added to a directory that was new or lost it; a foreign directory entered with --force stays unmarked. Returns (Written, Unchanged).
public static (int Written, int Unchanged) UpdateTree(IReadOnlyList<(string Path, string Content)> files, string outDir, string manifest, bool force = false);

/// The files one after another, a "-- ===== path =====" line before each, joined by "\n" — the form of the committed tree golden and of a targeted export to stdout.
public static string Listing(IReadOnlyList<(string Path, string Content)> files);
```
- `UpdateTree`: resolve; `CheckTarget(outDir, force)`; `foreign = IsForeign(outDir)`; `Directory.CreateDirectory(outDir)`; per file: exists and `File.ReadAllBytes(path)` equals the content's bytes → `Unchanged++`; else write to `Path.Combine(dir, "." + fileName + ".fb-dump-new")` and `File.Move(temp, path, overwrite: true)` → `Written++`. Then foreign → `Log.Warning($"{outDir} was not written by fb-dump; files were added but the directory stays unmarked (no {Layout.ManifestName})")`; else no manifest → write it. A later full dump of that directory still needs `--force` (it is foreign).
- `Listing`: `string.Join("\n", files.Select(f => $"-- ===== {f.Path} =====\n{f.Content}"))`.

**Steps:**
- [ ] **Step 1: Failing tests** — touches only the given files (A rewritten; B and `DATABASE.sql` keep their bytes **and** the old `LastWriteTimeUtc` the test set); a byte-identical file is not rewritten (`(0, 1)`, mtime unchanged); a file differing by one byte, by a BOM, by a CRLF is rewritten (Focus 4); a new directory gets the manifest; a foreign directory is refused, forced → files added, no manifest, the warning line exactly; our tree that lost its manifest gets it back (the given bytes); nested paths create their directories; no `.fb-dump-new` left beside any written file; `Listing` of `[("DATABASE.sql","SET SQL DIALECT 3;\n"),("07_TABLES/T.sql","CREATE TABLE T (A INT);\n")]` == `"-- ===== DATABASE.sql =====\nSET SQL DIALECT 3;\n\n-- ===== 07_TABLES/T.sql =====\nCREATE TABLE T (A INT);\n"`; **the golden round-trip:** `Listing(<the files GoldensTests parses from livecheck.tree.txt>) == livecheck.tree.txt` byte for byte.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite.
- [ ] **Step 5:** Commit `feat: targeted refresh rewrites only changed files; the listing form`.

**Reviewer:** Focus 1, 4; the mtime assertions set the time explicitly (`File.SetLastWriteTimeUtc`) rather than sleeping.

### Task 30: Selection

**Files:**
- Create: `src/FbDump/Selection.cs` (`CategoryAliases`, `Selection`).
- Modify: `src/FbDump/Ddl/Collector.cs` (`Categories` and `Entry` become public — no other change), `src/FbDump/ListCommand.cs` (`Objects(snapshot, CategoryKey? type = null)`), `src/FbDump/Cli/ArgParser.cs` (`TypeChoices` derived from `CategoryAliases` — the same 17 strings in the same order; a test pins the agreement).
- Test: `tests/FbDump.Tests/Ddl/SelectionTests.cs` (new), `tests/FbDump.Tests/Ddl/ListTests.cs` (add), `tests/FbDump.Tests/ArgsTests.cs` (add).

**Interfaces:**
```csharp
public static class CategoryAliases
{
    /// Every --type value: the 13 keys and their aliases — external-function, external_function, udf → ExternalFunction; sequence → Generator; proc → Procedure. Ordinal.
    public static bool TryParse(string alias, out CategoryKey key);
    public static readonly string[] Names;   // sorted ordinal — what --type accepts and the usage text lists
}
public sealed record Selection(IReadOnlyList<Categories.Entry> Matches, IReadOnlyList<string> Missing);
public static class Selection
{
    /// Names match the walk's objects case-insensitively (ordinal), trimmed; a name found in several categories matches several times; repeats collapse by (key, name). Matches in walk order; Missing are the given names with no match, as given.
    public static Selection Resolve(CatalogSnapshot snapshot, IReadOnlyList<string> names, CategoryKey? type);
}
```
- `ListCommand.Objects(snapshot, type)` filters by the key; the printing is Task 31's.

**Steps:**
- [ ] **Step 1: Failing tests** — port `test_selection.py`: `["account"]` over tables `ACCOUNT`, `Account`, a procedure `ACCOUNT` → three matches in walk order (table ACCOUNT, table Account, procedure ACCOUNT), none missing; `--type proc` narrows to the procedure; `["NOPE","RDB$X","RDB$PRIMARY1","calc"]` → missing the first three as given, the procedure CALC matched (system objects and enforcers are no objects of the walk); duplicates collapse (`["CALC","IX_ACC","calc"]` → index IX_ACC, procedure CALC); a multi-category hit logs `[INFO] "ACCOUNT" matched several categories: procedure, table\n` once per name; a blank name is missing; `CategoryAliases.TryParse` rows and `Names == ArgParser.TypeChoices`; `--list --type udf` lists only the external functions, `--type trigger` the triggers.
- [ ] **Step 2:** FAIL. **Step 3:** implement (no re-sort: `Categories.Of` is already the order 1.x sorted into). **Step 4:** PASS; whole suite.
- [ ] **Step 5:** Commit `feat: selection of objects by name and type`.

**Reviewer:** `OrdinalIgnoreCase` on the trimmed given name (1.x's `== or .upper()==`); `Missing` keeps the spelling given; the info line's category list ordinal.

### Task 31: CLI I — the connection, `--list`, the full dump

**Files:**
- Modify: `src/FbDump/Cli/Cli.cs` (`Decide` after the settings; `Run`'s catch chain: `WriterException` → 1 plain, `CatalogCharsetException` → the two-line hint, the generic fold; the class doc loses "ends there in this build"; `NoDump` deleted).
- Create: `tests/FbDump.Tests/Support/FakeCatalog.cs` — scripts every query a dump runs, for a server without the FB4/5 columns (the Firebird 3 forms `Form` picks when `Queries.CatalogColumns` answers no rows): the database's two rows, and the collections a test names (a role with a membership, a table with columns, a procedure; a broken object on request). Row shapes as in `CatalogReaderTests`/`TableMappingTests`.
- Test: `tests/FbDump.Tests/CliDumpTests.cs` (new — `LogScope` + `SeamScope(fake)` per test); `tests/FbDump.Tests/CliTests.cs`, `tests/FbDump.Tests/ProgramTests.cs` (the `NoDump` pins and the "stops before the database" theory replaced; the offline pins stay untouched).
- **No test reaches a socket.** Every offline test that used `-d DSN` as "the stub's stop" (`CliTests.DumpCommandLines`, `StreamCases`, `The_exit_code_comes_out_even_when_stderr_is_gone`, `ProgramTests.The_exit_code_is_the_process_exit_code`) now names a target the precheck refuses — `-d DSN -o <a foreign temp directory>` → 1, before any connection — or becomes seam-driven in `CliDumpTests`. The rule stays "everything offline: no database is reached, even where one is named".

**Interfaces — `Decide`, after `Config.Resolve`:**
1. `if (args.OutDir is { } outDir) Writer.Precheck(outDir, args.Force, args.Names.Count > 0 ? null : layout);`
2. `Log.Debug($"database={s.Database} user={s.User ?? "(driver default)"} role={s.Role ?? "-"} charset={s.Charset} fallback={s.FallbackCharset ?? "-"} isolation={s.Isolation}")`
3. `Log.Info($"Connecting ({s.Isolation}, read-only, NO WAIT)...")`
4. `using var catalog = ResilientCatalog.Open(settings)` inside `try/finally`, the finally's `Dispose` wrapped: a failure → `Log.Debug($"Could not close the connection cleanly: {CatalogText.OneLine(ex.Message)}")`.
5. `Log.Info("Reading the schema...")`; `var snapshot = catalog.ReadAll();`; `if (catalog.FallbackCollections is { Count: > 0 } reRead) Log.Debug($"collections read through the fallback connection ({s.FallbackCharset}): {string.Join(", ", reRead)}")` (the T16 note).
6. `var type = args.Type is { } t && CategoryAliases.TryParse(t, out var k) ? k : (CategoryKey?)null;` — the null branch is unreachable (the parser's `TypeChoices` is the same table; Task 30 pins the agreement). `--list`: `foreach (var (type, name) in ListCommand.Objects(snapshot, type)) stdout.Write($"{type}\t{name}\n");` → `Success`.
7. Full: `var ctx = DdlContext.For(snapshot, Keywords.IsKeyword, stubs: args.OutDir is null, layout); var dump = Collector.Walk(snapshot, ctx);` then `if (ctx.Grants().Unmapped is { Count: > 0 } unmapped) Log.Debug($"{unmapped.Count.ToString(CultureInfo.InvariantCulture)} privilege(s) of unknown subject types were ignored")`, `if (ctx.Grants().Unconsumed() is { Count: > 0 } left) Log.Info($"Privileges on {left.Count.ToString(CultureInfo.InvariantCulture)} object(s) not in the dump (system objects) were not written")`.
8. `if (!dump.Complete && !args.AllowPartial)` → `Log.Error($"the dump is incomplete ({dump.Describe()}); nothing written (--allow-partial produces the incomplete result anyway)")` → `Incomplete`.
9. stdout: `stdout.Write(dump.Script()); Log.Info($"Done: {n} statement(s) printed as a script{(dump.Complete ? "" : "; " + dump.Describe())}")` → `Complete ? Success : Incomplete`.
10. tree: `Writer.ReplaceTree(dump.Files(), outDir, layout.ToToml(), args.Force, layout)` — `CollectorException` → `Incomplete` with its message; `WriterException` → `Infrastructure` with its message; `Log.Info($"Done: {count} file(s) written to {outDir}{…}")` → as 9.
- `Run`: `catch (WriterException ex) → Fail(ex.Message, Infrastructure)`; `catch (CatalogCharsetException ex) → Fail("Cannot decode metadata: " + OneLine, Infrastructure); Fail("The database charset is probably not {charset}: pass --charset (e.g. WIN1251), or --fallback-charset for mixed-encoding metadata", Infrastructure)` (the charset from the settings, resolved before); the generic catch folds `ex.Message` through `CatalogText.OneLine`.

**Steps:**
- [ ] **Step 1: Failing tests** (offline, over the seam) — full dump to stdout: exit 0; stdout == the hand-written script (first line `SET SQL DIALECT 3;`, the role before the table, the stub before the body, the grant last, no `-- =====`, one closing `\n`, no `\r`, no BOM as bytes); stderr at Normal exactly `[INFO] Connecting (read-committed, read-only, NO WAIT)...\n[INFO] Reading the schema...\n[INFO] Done: {n} statement(s) printed as a script\n`, empty under `-q`, with the `[DEBUG] database=… user=… role=- charset=UTF8 fallback=- isolation=read-committed\n` line under `-v`; full dump to a tree: the files with exact bytes and the manifest == `Layout.Preset("numbered").ToToml()`; `--layout plain` → `TABLES/T.sql`; a tree whose manifest records `flat` + no names → the asked-for layout rebuilds it and the old root files are gone; all-or-nothing: a broken object → exit 3, stdout empty, the target directory absent, stderr ends `[WARNING] Skipping table BROKEN: …\n[ERROR] the dump is incomplete (1 object(s) skipped); nothing written (--allow-partial produces the incomplete result anyway)\n`; with `--allow-partial` → written without BROKEN's file, exit 3, `Done: … ; 1 object(s) skipped`; a row skip (an unknown grantee type on the scripted privilege) → exit 3 without, written with; the package-body warning → exit 0 and exactly one `[WARNING] package` line (R3); `--list`: `role\tR\ntable\tT\nprocedure\tP\n` exactly, `--list --type proc` → one line, `--type udf` → empty stdout exit 0; the target is checked before connecting: foreign dir → exit 1, no `open` in `fake.Calls`; our tree + `.git` → exit 1 with "a full dump would delete", no `open`; connection failures map to 1 (`OpenError = new IOException("no server")` → `[ERROR] IOException: no server\n`; a scripted undecodable BLOB → the two-line hint); the catalog is disposed once even when the read fails (`Calls` ends with `rollback`, `transaction dispose`, `dispose`), a throwing `DisposeError` → the Debug line only; the transaction flags through the CLI: `fake.Behavior == Read | NoWait | ReadCommitted | RecVersion`, `--isolation snapshot` → `Concurrency`; one catalog read: each query text appears once in `fake.Commands`; an exception message with a newline → one `[ERROR]` line; `--charset NOPE` → exit 2 with the factory's `unknown character set "NOPE"; choose from …` line (R8), no `open`; the existing offline `CliTests` stay green.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite; AOT publish (the dump reachable from the entry point now) — zero fb-dump diagnostics.
- [ ] **Step 5:** Commit `feat: the dump connects, reads and writes`.

**Reviewer:** Focus 6 and the decision order (each before the next — a test per refusal point asserts the later steps did not happen: no `open`, no file, no stdout); `Done` is the CLI's line, never the writer's; the charset hint's two lines under `-q` too.

### Task 32: CLI II — the targeted export

**Files:** Modify `src/FbDump/Cli/Cli.cs`. Test: `tests/FbDump.Tests/CliDumpTests.cs` (add).

**Interfaces — the targeted branch (names given):**
- `var selection = Selection.Resolve(snapshot, args.Names, type); foreach (var name in selection.Missing) Log.Warning($"Object not found: {name}");`
- `var dump = Collector.Walk(snapshot, DdlContext.For(snapshot, Keywords.IsKeyword, stubs: false, layout), selection.Matches, preamble: false);`
- `var files = dump.Files();` — `CollectorException` (two matched objects, one path) → `Incomplete` with its message, nothing written; `if (files.Count == 0)` → `Log.Error("Nothing to write")` → `Incomplete`.
- stdout: `stdout.Write(Writer.Listing(files));` tree: `var (written, unchanged) = Writer.UpdateTree(files, outDir, layout.ToToml(), args.Force);` (`WriterException` → 1 via `Run`).
- `Log.Info($"Done: {written} file(s) {(outDir is null ? "printed" : $"written to {outDir}")}, {unchanged} unchanged; {selection.Matches.Count} object(s), {dump.ObjectsSkipped.Count} skipped, {selection.Missing.Count} not found")` → `dump.Complete && selection.Missing.Count == 0 ? Success : Incomplete`.
- `layout` is `ChooseLayout`'s (Phase 1: the tree's recorded one; `--layout` must match it).

**Steps:**
- [ ] **Step 1: Failing tests** — `account` matches `ACCOUNT`: stdout == `-- ===== 07_TABLES/ACCOUNT.sql =====\n{the file's exact content}` (no trailing blank line), exit 0, `Done: 1 file(s) printed, 0 unchanged; 1 object(s), 0 skipped, 0 not found`; `--type proc` narrows; a name in two categories → two blocks in walk order and `[INFO] "ACCOUNT" matched several categories: procedure, table\n`; `NOPE` → `[WARNING] Object not found: NOPE\n`, exit 3, the found object written; into a tree: the file rewritten byte-identically is a no-op (`Done: 0 file(s) written to …, 1 unchanged`, mtime unchanged), a hand-edited file (`/* edit */` appended) → `1 written, 0 unchanged` and the file equals the full dump's again; the other files and the manifest untouched; a foreign dir without `--force` → exit 1 at the precheck, no `open`; with `--force` → added, unmarked, the warning; a new dir → the manifest written; a tree recording `flat` → the file at `ACCOUNT.table.sql`; `--layout plain` against it → the Phase 1 usage error; every name missing → `[ERROR] Nothing to write\n`, exit 3, nothing on disk; a broken matched object → `Skipping table BROKEN`, exit 3, the others written; the no-op is a no-op on disk (`Directory.GetFileSystemEntries` unchanged); one connection, one walk (the fake's `Calls`, the warnings once).
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS; whole suite.
- [ ] **Step 5:** Commit `feat: the targeted export`.

**Reviewer:** the listing carries the matched objects' files only (no `DATABASE.sql`); the tree refresh deletes nothing; the layout is the recorded one; `--allow-partial` is unreachable here (the validator).

### Task 33: ADR-0003 and the restore limits' user-facing home

**Files:**
- Create: `docs/adr/0003-ddl-trigger-phase-stays.md`, `docs/applying-the-script.md`.
- Modify: `AGENTS.md` — the first Known-restore-limits bullet's last sentence ("Whether that residual deserves reordering is a Phase 4 writer decision (ADR to follow); no INACTIVE workaround is required for restore.") → "Decided in ADR-0003: the phase stays; the residual is exactly the creation of the DDL and database triggers that follow a DDL trigger in ordinal order within phase 19 — nothing else fires them. `isql -nodbtriggers` (owner/SYSDBA) applies the script with no database trigger firing."; a link to `docs/applying-the-script.md` under the heading.

**The ADR (the decision this plan proposes):**
- Title: *ADR-0003: DDL triggers keep their phase — the script's tail fires nothing*. Status: Proposed; the controller's review flips it to Accepted.
- Context: Phase 3's finding (TriggerDdl 19 precedes Comment 20/Grant 21) and the engine fact — README.ddl_triggers.txt (3.0/4.0/5.0 identical; master re-read 2026-12-02): "COMMENT ON, GRANT, REVOKE and ALTER DATABASE do not fire DDL triggers", and "the parameters -nodbtriggers (GBAK and ISQL) and -T (NBACKUP) also works for them … only by database owner and SYSDBA". What a DDL trigger created by the script therefore sees: only the `CREATE OR ALTER TRIGGER` of the DDL and database triggers after it in ordinal order within phase 19 (the fixture: `LC_TRG_ANY_DDL` is first in the phase and fires on `LC_TRG_CONN`, `LC_TRG_DDL`, `LC_TRG_DISC`, `LC_TRG_TSTART`). Every definition precedes the phase; the tail is silent. A database trigger fires on its own event (connect/disconnect/transaction start) from the moment it exists — by its nature, as in the original database; the script neither can nor should suppress that.
- Decision: keep the frozen phase order. No reordering, no INACTIVE workaround, no warning. The user doc states the residual and the isql switch.
- Options considered: (1) TriggerDdl after Grant — breaks `COMMENT ON TRIGGER` (the comment would precede its definition: "unknown trigger"), fixes nothing (the tail already fires nothing; within a phase the ordinal order remains); (2) a new phase for the DDL triggers' comments — the same residual remains, for a frozen-contract change; (3) create INACTIVE + `ALTER TRIGGER … ACTIVE` at the end — activation is DDL (`ALTER TRIGGER` fires the already-active peers), the dumped text stops being the schema's, AGENTS.md rules no INACTIVE workaround; (4) the operator's tool: `isql -nodbtriggers`.
- Consequences: the script is unchanged (the goldens do not move); the residual is irreducible for any script that creates active DDL triggers — the original database saw the same events when the peers were created; an audit trigger's log after a restore holds one `CREATE TRIGGER` event per peer created after it and nothing else.

**`docs/applying-the-script.md`** (user-facing, English; Phase 5's README links it): the two artifacts (the script applies; the tree is a description, not a migration); the apply order and why routines are created twice; "written for an empty database" (about a quarter of the statements fail on a second run; `CREATE OR ALTER` where Firebird has it); the known limits in user terms from AGENTS.md's list — a computed column calling a PSQL routine; a computed column over another table; a view over another view; the DDL-trigger residual and `isql -nodbtriggers`; a package whose header was altered after its body (the warning, what it means at apply); what exit 3 means and `--allow-partial`.

**Steps:**
- [ ] **Step 1:** write the ADR and the doc; update AGENTS.md. **Step 2:** a doc test? — none (docs); the whole suite stays green untouched. **Step 3:** Commit `docs: the ddl trigger phase stays, and the script's limits get a user-facing home`.

**Reviewer:** Focus 9; the ADR cites, the user doc states consequences and switches, not engine internals; AGENTS.md keeps its voice (binding record, one bullet changed, one link added).

### Task 34: The exit gate — the product against the fixture database

**Files:**
- Modify: `tools/live-check/README.md` (a "The product (Phase 4)" section with the recipe below), `AGENTS.md` (the phase close: nothing of "not implemented" remains anywhere — `grep -rn "not implemented" src tests` → 0).
- Create: `tools/live-check/phase4-gate-2026-12-xx.txt` — the committed evidence (every command's output).
- Test: `tests/FbDump.Tests/ProgramTests.cs` (the process rows re-shaped per Task 31's no-socket rule; one added: the built binary, `-d DSN -o <foreign dir>` → exits 1 with one `[ERROR]` line and empty stdout, the foreign file untouched).

**The recipe (every step's output goes into the evidence file):**
```bash
T=<tmp>/opencode/spike-fb/t34; ROOT=<tmp>/opencode/spike-fb/root
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
export ISC_PASSWORD=masterkey; DSN='localhost/30550:livecheck'
dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true          # exit 0, no diagnostic line
BIN=$PWD/src/FbDump/bin/Release/net10.0/osx-arm64/publish/fb-dump
# 1. the script = the committed golden, bytes
$BIN -d $DSN -u SYSDBA -q > $T/script.sql 2> $T/script.err; echo "exit $?"; wc -c $T/script.err   # 0, then 0 bytes: no warning on the fixture
cmp $T/script.sql tests/Fixtures/goldens/livecheck.script.sql        # no output
# 2. the tree = the committed tree golden's files (+ the manifest)
rm -rf $T/tree $T/golden; mkdir -p $T/golden
# the committed tree golden split into its files (the one blank line the join puts before a header is dropped)
awk -v d="$T/golden" '
  function flush() { if (h) { print held > f; h = 0 } }
  /^-- ===== / { if (h && held != "") print held > f; h = 0; p = substr($0, 10, length($0) - 15); f = d "/" p
                 dir = p; sub(/\/[^\/]*$/, "", dir); system("mkdir -p " d "/" dir); next }
  { flush(); held = $0; h = 1 }
  END { flush() }' tests/Fixtures/goldens/livecheck.tree.txt
$BIN -d $DSN -u SYSDBA -q -o $T/tree; echo "exit $?"                # 0
diff -r $T/tree $T/golden                                            # only "Only in $T/tree: .fb-dump.toml"
cmp $T/tree/.fb-dump.toml <($BIN --print-layout)                    # no output
# 3. determinism: another directory, then over the first (the swap)
$BIN -d $DSN -u SYSDBA -q -o $T/tree2 && diff -r $T/tree $T/tree2   # no output
cp -R $T/tree $T/before; $BIN -d $DSN -u SYSDBA -q -o $T/tree && diff -r --exclude=.fb-dump.toml $T/before $T/tree   # no output
# 4. the targeted refresh: a no-op, then a repair
$BIN -d $DSN -u SYSDBA LC_PARENT -o $T/tree                          # "Done: 0 file(s) written to …, 1 unchanged; 1 object(s), 0 skipped, 0 not found"
echo '/* edit */' >> $T/tree/07_TABLES/LC_PARENT.sql; $BIN -d $DSN -u SYSDBA LC_PARENT -o $T/tree   # 1 written, 0 unchanged
cmp $T/tree/07_TABLES/LC_PARENT.sql $T/golden/07_TABLES/LC_PARENT.sql                                     # no output
# 5. --list, and the exit codes live
$BIN -d $DSN -u SYSDBA -q --list | wc -l; $BIN -d $DSN -u SYSDBA -q --list --type trigger
mkdir $T/foreign; touch $T/foreign/notes.txt; $BIN -d $DSN -u SYSDBA -q -o $T/foreign; echo "exit $?"   # 1; notes.txt still there
$BIN -d $DSN -u SYSDBA -q -o $T/foreign --force; echo "exit $?"                                           # 0
mkdir $T/tree/.git; $BIN -d $DSN -u SYSDBA -q -o $T/tree; echo "exit $?"                                 # 1; .git still there
$BIN -d $DSN -u SYSDBA -q NO_SUCH_OBJECT -o $T/tree; echo "exit $?"                                      # 3
# 6. the in-place path, and snapshot isolation — the same bytes
rmdir $T/tree/.git                                                  # the stranger of step 5 goes before any dump is allowed again
(cd $T/tree && $BIN -d $DSN -u SYSDBA -v -o . 2>&1 | grep -c "rebuilding it in place")                   # 1
diff -r --exclude=.fb-dump.toml $T/tree $T/golden                    # no output
$BIN -d $DSN -u SYSDBA -q --isolation snapshot > $T/snap.sql; cmp $T/snap.sql $T/script.sql               # no output
# 7. the round-trip through the product — with the ADR's switch, and once without it
for mode in "-nodbtriggers" ""; do
  rm -f "$ROOT/db/t34-roundtrip.fdb"; printf "CREATE DATABASE 'localhost/30550:%s' USER SYSDBA PASSWORD 'masterkey' DEFAULT CHARACTER SET UTF8;\nquit;\n" "$ROOT/db/t34-roundtrip.fdb" > $T/create.sql
  $FB/bin/isql -b -user SYSDBA -password masterkey -q -i $T/create.sql
  $FB/bin/isql $mode -b -user SYSDBA -password masterkey -ch UTF8 "localhost/30550:$ROOT/db/t34-roundtrip.fdb" -i $T/script.sql > $T/apply.log 2>&1; echo "apply exit ($mode): $?"   # 0
  grep -c SQLSTATE $T/apply.log; echo "SQLSTATE lines above: 0"
  $BIN -d "localhost/30550:$ROOT/db/t34-roundtrip.fdb" -u SYSDBA -q > $T/redump.sql; cmp $T/redump.sql tests/Fixtures/goldens/livecheck.script.sql   # no output
done
# 8. the fallback charset through the product
rm -rf $T/cs; $BIN -d localhost/30550:spike_charset -u SYSDBA --charset WIN1251 --fallback-charset UTF8 -o $T/cs; echo "exit $?"   # 0, two [WARNING] collection lines
```
- [ ] **Step 1:** restart the private server per the README; `isql -i tools/live-check/seed.sql` only if the seed database is missing (the goldens were pinned from it — a re-seed must reproduce the same bytes, step 1 says). **Step 2:** run the recipe; any diff stops the task and is a reviewed change (a golden is regenerated only from the very dump that was diffed, per the README). **Step 3:** the evidence file; the README section; the AGENTS.md sweep. **Step 4:** the whole suite green; `dotnet publish` clean. **Step 5:** Commit `test: the product dumps the fixture database to the committed bytes`.

**Reviewer:** the evidence is the product's (the AOT binary), not the harness's; step 7 applies with `-nodbtriggers` (the ADR's switch is proven, not just cited) — and once without it, to show the residual is harmless (the fixture's DDL triggers are empty): both apply with exit 0.

## Phase 4 exit criteria

- Full suite green; build 0 warnings; `dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true` clean with the whole dump reachable — no fb-dump diagnostic.
- **The bytes:** the AOT binary's `-d livecheck` stdout is byte-identical to `tests/Fixtures/goldens/livecheck.script.sql`; its tree's files are byte-identical to the files of `livecheck.tree.txt`, plus `.fb-dump.toml` == `--print-layout`. Two dumps agree; a re-dump over the first changes nothing.
- **The modes:** `--list` (and `--type`) print the walk; a targeted refresh of an unchanged object writes nothing (mtime untouched) and of a changed one repairs it; the in-place path rebuilds `.` from inside; `--isolation snapshot` gives the same bytes; the fallback charset writes a tree with its warnings.
- **The exit codes, live:** 0 / 1 (foreign, unowned) / 1 with `--force` → 0 / 3 (a missing name).
- **The round-trip through the product:** the product's script applies with `isql -nodbtriggers -b` (and without the switch) to a fresh database; the product's re-dump equals the golden.
- `docs/adr/0003-ddl-trigger-phase-stays.md` (Accepted), `docs/applying-the-script.md`, AGENTS.md updated; the evidence file under `tools/live-check/`; no "not implemented" anywhere.
- Nothing of Phase 5 is here: no README port, no CI, no release workflow.

## Live facts and gaps carried into this phase

- **(Ledger, from the Task 28 fix round)** `NeedsInPlace` resolves the final target only when `outDir` itself is a link. A real directory under a symlinked ANCESTOR (`/tmp/x/schema` on macOS, where `/tmp` → `private/tmp`) still compares lexical-vs-canonical and can miss the cwd-inside fallback: the tree is written correctly (the swap renames follow inodes), but the shell left standing in it gets stranded when the swap deletes the old tree. Closing it needs component-wise canonicalization of `outDir` (or of both sides) — its own ruling, not a quiet edit. Worst case is the stranded shell; `fb-dump -o .` is immune.

- **The fixture exercises the residual, not the warnings.** `livecheck` has two DDL triggers (`LC_TRG_ANY_DDL` first in phase 19 by ordinal order, so it fires on its four peers' creation) and no package with a stale body (`RDB$VALID_BODY_FLAG` false), no privilege of an unknown kind or grantee type, no object its generators refuse. The exit gate therefore shows exit 0 paths; the package-body warning, the row skip and the object skip are unit-proven only (Tasks 26, 31) — their live shapes wait for a real schema (Phase 5's soak).
- **The filesystem edges are the platform's, not the fixture's.** cwd-inside and the rename-failure fallback are proven for real on macOS and through the seam; a mount point and the Windows directory-in-use case have no live proof here — Phase 5's CI on 3 OS runs the cwd case on Windows; the mount stays seam-tested and documented.
- **The fallback charset's only live trigger** is the server's "cannot transliterate" on `spike_charset` with `--charset WIN1251` (Phase 2 fact; step 8). The strict-decode trigger (bytes a modern engine never writes) stays unclosable by SQL on 5.0.3 (phase2-live-facts.md, finding 6).
- **The dialect assumed 3** (MON$DATABASE unreadable by a user without monitoring access) is live-proven in Phase 2 (fact 1); the CLI's `[WARNING]` for it is the reader's own line, unchanged.
- **Firebird 3/4 forms and Windows paths** stay Phase 5 CI's; `= 1` column defaults and binary-written metadata are older-engine data the fixture cannot hold.
- **The private server's root** lives under the opencode temp directory, which macOS may clean; `tools/live-check/README.md` lists the files whose absence had a symptom and the recreate command.
- **The Phase 2 ledger's "Phase 4 note from T16"** is the debug summary of the fallback collections (Phase 2 plan, Task 16: "the CLI prints this in Phase 4") — Task 31, step 5.
- **Closed before Phase 5 (2026-12-02, the Phase 4 closing wave).** Two items the whole-phase review carried as open are done and owed nothing here: the mid-read failure the transaction facts carried (`FakeDatabase.ThrowAt`) landed in Phase 2 (`ef77818`, the seam came with the fake database) — this page holds no `ThrowAt` entry to strike, and none is needed; and the `ReportPrevious` dedup with the staging/previous-tree temp-cleanup rules landed as the Task 30 rider (`4451efd`, the warnings live in Writer.cs's comments). Nothing else on this page is open debt.
