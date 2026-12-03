- # fb-dump C# Rewrite — Transition Plan (Phase 0–1 detailed)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**DIRECTION CHANGE (2026-11-28, author): ADR-0002 supersedes the byte-parity decision in ADR-0001.** fb-dump 2.0 output is canonical; byte-parity with Python 1.x is dropped; feature parity, manifest-format compatibility (2.0 reads 1.x trees), and determinism stay. PythonRepr.cs and TomlDocument.cs (tomllib port) are deleted; Tomlyn's semantics are the standard; Python-verification machinery (differential suites, Python-recorded goldens, casefold fold table) is removed. isql round-trip becomes the core DDL-correctness gate. See ADR-0002 for full consequences. Tasks below retain their original text where superseded pieces are marked; the ledger and dispatches carry the amended execution truth.

**Goal:** Rewrite fb-dump 1.2.2 (Python) as fb-dump 2.0.0 (C#/.NET) with byte-identical output, via TDD, keeping the Python tool locally as a differential oracle.

**Architecture:** New repository, single console project `src/FbDump` + test project `tests/FbDump.Tests`. Port order follows the dependency graph of the Python modules: offline text-machinery first (render, layout, config, log), then catalog access + grants, then the DDL engine per category, then the writer and CLI modes. The Python modules are the behavioral spec; every task names its port source and the Python tests to port.

**Tech Stack:** .NET 10 (`net10.0`), xUnit v3, Tomlyn (TOML), `FirebirdSql.Data.FirebirdClient` (Phase 2+, ADO.NET, managed wire protocol), NativeAOT single-file publish.

**Spec:** `ADR-0001-csharp-rewrite.md` (this repo) + the Python codebase at `../firebird-dump-schema` (behavioral source of truth; its CLAUDE.md is the patch inventory).

## Global Constraints

Every task implicitly includes these. Exact values, copied verbatim from the Python source:

- **Output is canonical (ADR-0002)**: byte-equality with Python 1.x is not a requirement and not a test. Output must be deterministic (same schema → same bytes across runs of this tool), LF endings, UTF-8 without BOM, valid per the documented format. **Manifest-format compatibility**: this tool must READ `.fb-dump.toml` manifests written by the Python tool (targeted exports, safety marker). stderr diagnostics and `--help` text are free. **The tool is a full replacement, not a successor version: version numbering starts at 1.0.0 — `--version` prints `fb-dump 1.0.0`** (Meta.Version = "1.0.0"; amend the Task-1 value when wiring `--version`).
- Exit codes: `0` success, `1` infrastructure, `2` usage/config, `3` incomplete result.
- All output uses explicit `"\n"` — never `Environment.NewLine`, never `AppendLine`, never `Console.WriteLine` with platform newlines. All numbers rendered with `CultureInfo.InvariantCulture`.
- `CategoryKey` order (frozen): `role, collation, external_function, generator, exception, domain, table, index, function, view, procedure, package, trigger`.
- `Phase` enum (frozen, values 0–21): `Dialect, Role, Collation, CharacterSet, Udf, Generator, Exception, Domain, Table, TableAlter, Key, RoutineStub, Check, ForeignKey, Index, IndexState, View, Routine, Trigger, TriggerDdl, Comment, Grant`.
- PSQL terminator candidates (frozen, in order): `^~@#!%`, chosen per document (see `fb_dump/render.py`).
- Identifier regex (frozen): `^[A-Z][A-Z0-9_$]*$` → otherwise quote (`fb_dump/grants.py:58`).
- Manifest name `.fb-dump.toml`, `version = 1`; unknown version refused (`fb_dump/layout.py:38-39`).
- Log format (frozen): `[{ERROR|WARNING|INFO|DEBUG}] {message}\n` on stderr, flush, no timestamps (`fb_dump/log.py`). Levels: Quiet=0 shows errors only, Normal=1 (default), Verbose=2 shows debug.
- Config resolution: flags > env; env names `FB_DATABASE, FB_CHARSET, ISC_USER, ISC_PASSWORD, FB_ROLE, FB_ISOLATION`; charset normalized `strip().upper().replace("-","")`; `--fallback-charset == charset` → ConfigError; isolation ∈ {`read-committed`, `read-consistency`, `snapshot`}; password only ever from `ISC_PASSWORD` (`fb_dump/config.py`).
- csproj (from Task 1 on): `<IsAotCompatible>true</IsAotCompatible>`, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `<InvariantGlobalization>false</InvariantGlobalization>` (keep ICU — full Unicode identifiers).
- Commits: conventional, imperative, **no AI mentions, no `Co-Authored-By`** (author rule).
- The Python oracle lives at `../firebird-dump-schema-deprecated` and is used only to record goldens and run differential comparisons — never referenced by C# code, never shipped.
- TDD exceptions (pre-agreed): Task 0 spikes (throwaway prototypes) and Task 1 (project scaffolding/config).

## Review Focus

Failure modes the spec implies but that unit tests of a straightforward port tend to miss:

1. **`\r\n` leakage** — any output built with `AppendLine`/`WriteLine` on Windows produces CRLF and silently breaks byte parity. Expect LF-only everywhere. → Pinned by exact-string assertions in Task 4 and a no-`\r` sweep over all goldens in Task 8/12.
2. **Culture-sensitive formatting** — `START WITH 1.000` on a `de-DE` machine, or `version = 1,0` in a manifest. Expect invariant digits everywhere output is rendered. → Pinned by Task 8 (`version = 1` literal byte compare) and, in Phase 3, a `START WITH` test.
3. **Unicode case-folding divergence** — Python `str.casefold()` (ß→ss, İ→i̇) ≠ .NET `ToLowerInvariant` (ß→ß). Path-collision detection depends on it. Expect identical collision behavior. → Pinned by Task 9's fold table + tests.
4. **UTF-8 BOM** — a BOM at the start of the first tree file or the script breaks `isql` and parity. Expect no BOM anywhere. → Pinned by byte-level golden compares (Tasks 8, 12) using `File.ReadAllBytes`.
5. **Path separators** — `Path.Combine` yields `\` on Windows; tree-relative paths and the manifest must use POSIX `/`. Expect `/` in every path the tool emits. → Pinned by Task 5 assertions.

---

# Part A — Transition roadmap (Phases 0–5)

Each phase exits with: full test suite green, `dotnet publish -r osx-arm64 -p:PublishAot=true` succeeding, and (from Phase 3 on) a differential dump matching Python. Phases 2–5 each start with their own detailed TDD plan written at phase start (same format as Part B), informed by the spike results and the fixture DB.

### Phase 0 — Spikes (throwaway; no TDD, recorded in ADR-0001)

- **S1. NativeAOT × `FirebirdSql.Data.FirebirdClient`.** Scratch console app: connect to the local Firebird 4.0, `select rdb$relation_name from rdb$relations rows 5`, print. `dotnet publish -r osx-arm64 -p:PublishAot=true`; run the published binary.
  Gate: binary runs clean → NativeAOT. Any AOT/trimming failure → self-contained single-file (`PublishSingleFile=true`, `PublishTrimmed=false`); record binary size. Record ICU availability under AOT.
- **S2. Charsets.** Two connections to the legacy WIN1251 database (the one used for the 1.2.2 clause-quirk reproduction): one `Charset=WIN1251`, one `Charset=UTF8`; confirm exactly one decodes each problematic row, i.e. the Python `--fallback-charset` dual-connection strategy is reproducible with the provider.
  Gate: dual-connection fallback works; note any charset spelling differences vs fbclient (`WIN1251` etc.).
- **S0. Fixture database.** `tools/fixture/schema.sql` (isql script) creating a synthetic schema that exercises every category and every patch-inventory item: roles (+membership, DEFAULT membership), collation, UDF, generator with START WITH/INCREMENT, exception, domain (+computed source quirk), plain table, GTT (both ON COMMIT modes), identity column, all constraint kinds with mixed-case/quoted column names, partial index (FB5 `WHERE`), inactive index, view, selectable procedure + parameter defaults (`=1` no-space quirk), function (DETERMINISTIC), package with body, DML trigger, DDL trigger, database trigger, comments on every object kind, grants of every kind incl. column-level `UPDATE (A, B)`, `GRANTED BY` case. Deterministic → committed to the new repo. Dumps of this DB become the Phase 3–5 goldens (recorded from Python, committed). **Never commit dumps of real Reid databases.**

### Phase 1 — Offline core (detailed in Part B)

Repo scaffold, Log, Phase/Artifact, Render, Layout (+ SafeComponent, TOML, goldens), Casefold, Config, arg parser, `--print-layout`/`--version` end-to-end. Exit: byte-identical `--print-layout` for numbered/plain/flat/custom; no database code yet.

### Phase 2 — Catalog access & grants

Tasks (detail planned at phase start): `ICatalog` + in-memory fakes porting `tests/fakes.py` semantics (`attributes=` raw access, unknown enum property throws like firebird-lib); `GrantIndex`/`QuoteIdent`/`RenderGrants`/`RenderDatabaseGrants` (port `fb_dump/grants.py`, tests `tests/test_grants.py`); catalog record model; the raw `RDB$` queries per collection, each encoding the FB4/5 fields from the patch inventory (`RDB$CONDITION_SOURCE`, `RDB$IDENTITY_TYPE`, `RDB$SQL_SECURITY`, `RDB$TRIGGER_TYPE` bitmask, `RDB$ENGINE_NAME`, `RDB$RELATION_TYPE` 4/5) — this replaces both firebird-lib's loading and `db.py`'s patches; charset fallback (port `db.py::ResilientSchema`, `_COLLECTIONS`).
Exit: grants byte-identical on fakes; every query returns expected rows on the fixture DB.

### Phase 3 — DDL engine (largest; sub-plans per category group)

Simple categories (role, collation, UDF, generator, exception, domain) + comments → tables (`create` w/o PK/UNIQUE, `ALTER … SET GENERATED ALWAYS`/`SET INCREMENT BY`, `ALTER SQL SECURITY`, constraints PK→UNIQUE→CHECK→FK with quoted segments, GTT `ON COMMIT`) → indices (partial `WHERE`, inactive) → routines (`CREATE OR ALTER`, DETERMINISTIC, stubs via no-body header, UDR `EXTERNAL NAME`, manual `COMMENT ON FUNCTION`) → views → packages (header + `RECREATE` body) → triggers (DML/DDL-bitmask/database, ACTIVE state) → database preamble → phase assignment at every generation site (golden order test) → `Collector` + casefold path-collision failures → `--list` mode.
Exit: full tree artifacts byte-identical to Python on the fixture DB (local side-by-side runs).

### Phase 4 — Writer & full CLI

`Group`/`WriteStdout`/`WriteScript` (stable phase sort) → `ReplaceTree` (target checks, foreign-entry check, staging+rename swap, in-place fallback, `.fb-dump-old` recovery) → `UpdateTree` → `Selection` (`--type` aliases incl. `proc`/`udf`/`sequence`) → targeted stdout headers → mode wiring + `--allow-partial`/`--force` + exit codes.
Exit: script dump, tree dump, targeted refresh all byte-identical on the fixture DB; immediate re-dump produces zero diff.

### Phase 5 — Release & cutover

CI on 3 OS → release workflow (NativeAOT `linux-x64`, `win-x64`, `osx-arm64` → GitHub Release) → README EN/RU port (framing: "native C# replacement", not "upgrade") → knowledge-base port (CLAUDE.md/AGENTS.md adapted to C# architecture) → soak: isql round-trip on real schemas with meta-mcp cross-check → decide public repo name/location, tag `v1.0.0`, archive Python, retire oracle.

---

# Part B — Phase 1 detailed tasks

Working directory for all tasks: `~/Projects/firebird-dump-schema` — the C# repo takes this directory name (ruling by the author, 2026-11-27); the Python oracle repo is renamed `~/Projects/firebird-dump-schema-deprecated`. The product/binary name stays `fb-dump`. `dotnet` 10 SDK required (`global.json` pins it).

### Task 0: Spikes S1/S2 (+ record results in ADR-0001)

**Files:** Create (scratch, outside the new repo): `/private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/spike-aot/`, `/private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/spike-charset/`. Modify: `../firebird-dump-schema-deprecated/ADR-0001-csharp-rewrite.md` (record outcomes under "Spikes required before implementation").

- [ ] **Step 1: S1** — build & publish the AOT console app per the Phase 0 gate; run the binary. Record outcome (NativeAOT vs self-contained fallback) + binary size + ICU notes.
- [ ] **Step 2: S2** — dual-charset connections vs the WIN1251 DB; compare with `uv run fb-dump -d <dsn> --charset WIN1251 --fallback-charset UTF8 <object>` output. Record outcome.
- [ ] **Step 3: Update ADR-0001** with both outcomes; if S1 fails, the Phase 5 release task switches to self-contained single-file.

### Task 1: Scaffold the solution

**Files:** Create: `FbDump.sln`, `global.json`, `Directory.Build.props`, `.editorconfig`, `.gitignore` (dotnet-standard + goldens are NOT ignored), `src/FbDump/FbDump.csproj`, `src/FbDump/Program.cs`, `tests/FbDump.Tests/FbDump.Tests.csproj`, `tests/FbDump.Tests/SmokeTests.cs`.

Config/scaffolding — agreed TDD exception; one smoke test proves the toolchain.

- [ ] **Step 1:** `dotnet new sln` + `dotnet new classlib`/`xunit` (xUnit v3 template) per the file layout; `src/FbDump` is an exe (`OutputType=Exe`, top-level `Program.cs` calls `Cli.Main(args)` returning `int`).
- [ ] **Step 2:** Apply the Global-Constraints csproj flags to both projects; `global.json` pins SDK `10.0.xxx` (`dotnet --version`).
- [ ] **Step 3: Smoke test**

```csharp
public class SmokeTests
{
    [Fact]
    public void Test_toolchain_runs() => Assert.True(true);
}
```

- [ ] **Step 4:** `dotnet test` → 1 passed. `dotnet build` → 0 warnings (TreatWarningsAsErrors). Commit: `chore: scaffold .NET 10 solution`.

### Task 2: ExitCode + Log

**Files:** Create: `src/FbDump/ExitCode.cs`, `src/FbDump/Log.cs`. Test: `tests/FbDump.Tests/LogTests.cs`.
**Interfaces:** Produces: `enum ExitCode { Success=0, Infrastructure=1, Usage=2, Incomplete=3 }`; `static class Log { SetWriter(TextWriter), SetLevel(Level), Error(string), Warning(string), Info(string), Debug(string) }` with `enum Level { Quiet=0, Normal=1, Verbose=2 }`; default writer = `Console.Error`, default level Normal.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Info_goes_to_stderr_with_tag_and_newline()
{ var w = new StringWriter(); Log.SetWriter(w); Log.SetLevel(Level.Normal);
  Log.Info("hello"); Assert.Equal("[INFO] hello\n", w.ToString()); }

[Theory] [InlineData(Level.Quiet, "[ERROR] e\n")]          // warnings/info suppressed
[InlineData(Level.Verbose, "[ERROR] e\n[WARNING] w\n[INFO] i\n[DEBUG] d\n")]
public void Level_gates_output(Level level, string expected)
{ /* set level, emit e/w/i/d in order, assert exact string */ }

[Fact] public void Exit_codes_match_python() =>
    Assert.Equal(new[] { 0, 1, 2, 3 },
        new[] { (int)ExitCode.Success, (int)ExitCode.Infrastructure, (int)ExitCode.Usage, (int)ExitCode.Incomplete });
```

- [ ] **Step 2:** `dotnet test` → FAIL (types missing).
- [ ] **Step 3:** Implement `ExitCode`, `Log` (port `fb_dump/log.py:13-41` exactly: tag prefix `[{TAG}] `, `\n`, flush after each line).
- [ ] **Step 4:** `dotnet test` → PASS. Commit: `feat: exit codes and stderr log`.

### Task 3: Phase enum + Artifact record

**Files:** Create: `src/FbDump/Phase.cs`, `src/FbDump/Artifact.cs`. Test: `tests/FbDump.Tests/ModelTests.cs`.
**Interfaces:** Produces: `enum Phase { Dialect=0, …, Grant=21 }` (exact order in Global Constraints); `sealed record Artifact(string Path, string Sql, bool Psql = false, Phase Phase = Phase.Table)` — `Path` is tree-relative, POSIX separators.

- [ ] **Step 1: Failing test** — assert `Enum.GetNames<Phase>()` equals the 22-name list from Global Constraints and `(int)Phase.Grant == 21`; assert `new Artifact("07_TABLES/A.sql", "X")` has `Psql == false`, `Phase == Phase.Table`.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS. Commit: `feat: phase enum and artifact model`.

### Task 4: Render (PSQL blocks, terminators)

**Files:** Create: `src/FbDump/Render.cs`. Test: `tests/FbDump.Tests/RenderTests.cs`.
**Interfaces:** Consumes: `Statement` = `(string Sql, bool Psql)`. Produces: `static string Render(IEnumerable<Statement> statements)` — port of `fb_dump/render.py` **line-for-line** (`_TERMINATORS = "^~@#!%"`, `_StripTerminator`, `_Terminator`, `_EndsInLineComment` with its odd-quote counting: `"--" in last && last.Count('\'' , 0, last.IndexOf("--")) % 2 == 0`).

- [ ] **Step 1: Failing tests** — exact strings (traced from render.py):

```csharp
[Fact] public void Non_psql_statement_gets_semicolon() =>
    Assert.Equal("CREATE DOMAIN D INTEGER;\n", Render.Render([("CREATE DOMAIN D INTEGER", false)]));

[Fact] public void Consecutive_psql_shares_one_block() =>
    Assert.Equal("SET TERM ^ ;\n\nCREATE PROCEDURE A\nAS\nBEGIN\nEND\n^\n\nCREATE PROCEDURE B\nAS\nBEGIN\nEND\n^\n\nSET TERM ; ^\n",
        Render.Render([("CREATE PROCEDURE A\nAS\nBEGIN\nEND", true), ("CREATE PROCEDURE B\nAS\nBEGIN\nEND", true)]));

[Fact] public void Terminator_falls_back_when_caret_in_body() =>
    Assert.Contains("SET TERM ~ ;", Render.Render([("CREATE PROCEDURE P\nAS\nBEGIN\n/* a ^ b */\nEND", true)]));

[Fact] public void Comment_line_closes_psql_block() =>
    Assert.Equal("SET TERM ^ ;\n\nP\n^\n\nSET TERM ; ^\n\n-- note\n", Render.Render([("P", true), ("-- note", false)]));

[Fact] public void Trailing_line_comment_puts_semicolon_on_own_line() =>
    Assert.Equal("SELECT 1 -- note\n;\n", Render.Render([("SELECT 1 -- note", false)]));

[Fact] public void Strips_trailing_terminator_char() =>
    Assert.Equal("SET TERM ^ ;\n\nEND\n^\n\nSET TERM ; ^\n", Render.Render([("END^", true)]));
```

(Write the last two as plain full-string assertions during implementation — the exact expected values must be re-derived from `render.py` before writing the test, not adjusted afterwards.)
- [ ] **Step 2:** FAIL. **Step 3:** port render.py verbatim (it is 68 lines; keep helper names `StripTerminator/Terminator/EndsInLineComment`). **Step 4:** PASS. Commit: `feat: statement renderer with SET TERM handling`.

### Task 5: Layout presets + PathFor

**Files:** Create: `src/FbDump/Layout.cs` (start: presets + PathFor only). Test: `tests/FbDump.Tests/LayoutTests.cs`.
**Interfaces:** Produces: `enum CategoryKey { Role, Collation, ExternalFunction, Generator, Exception, Domain, Table, Index, Function, View, Procedure, Package, Trigger }` + canonical `Keys` order (Global Constraints); `static string[] CategoryKeys`; `sealed record Layout(IReadOnlyDictionary<CategoryKey,string> Dirs, string FileTemplate = "{name}.sql", IReadOnlyDictionary<CategoryKey,string>? FileOverrides = null, string DatabaseFile = "DATABASE.sql")`; `static Layout Preset(string name)` (`numbered`/`plain`/`flat`); `string PathFor(CategoryKey key, string name)`.
Preset dir values (exact, from `fb_dump/layout.py:44-64`): plain = `ROLES, COLLATIONS, EXTERNAL_FUNCTIONS, GENERATORS, EXCEPTIONS, DOMAINS, TABLES, INDICES, FUNCTIONS, VIEWS, PROCEDURES, PACKAGES, TRIGGERS`; numbered = `{i:02d}_{DIR}` for i = 1..13 (→ `01_ROLES` … `13_TRIGGERS`); flat = all `""` + `FileTemplate="{name}.{type}.sql"`.

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Numbered_places_account_in_07_tables() =>
    Assert.Equal("07_TABLES/ACCOUNT.sql", Layout.Preset("numbered").PathFor(CategoryKey.Table, "ACCOUNT"));

[Theory]
[InlineData("plain",  "TABLES/ACCOUNT.sql")]
[InlineData("flat",   "ACCOUNT.table.sql")]
public void Preset_paths(string preset, string expected) =>
    Assert.Equal(expected, Layout.Preset(preset).PathFor(CategoryKey.Table, "ACCOUNT"));

[Fact] public void Root_category_has_no_leading_slash() =>
    Assert.Equal("MY_ROLE.sql", Layout.Preset("flat").PathFor(CategoryKey.Role, "MY_ROLE"));

[Fact] public void File_override_wins() { /* numbered + files: index = "{name}.index.sql" → "08_INDICES/ACC.index.sql" */ }
```

- [ ] **Step 2:** FAIL. **Step 3:** implement; template fill = literal replace of `{name}` (via `SafeComponent`, Task 6 — stub `SafeComponent` as identity now) and `{type}` with the canonical key string (`external_function` etc., snake_case, matching Python). Path joined with `"/"`. **Step 4:** PASS. Commit: `feat: layout presets and path resolution`.

### Task 6: SafeComponent

**Files:** Modify: `src/FbDump/Layout.cs`. Test: `tests/FbDump.Tests/LayoutTests.cs` (add).
**Interfaces:** Produces: `static string SafeComponent(string name)` — port of `fb_dump/layout.py:79-91` exactly: strip ends → map chars in `/\\:*?"<>|` or `< 32` → `_` → `TrimEnd('.', ' ')` (empty → `"_"`) → if stem (before first `.`) upper-cased ∈ {CON, PRN, AUX, NUL, CONIN$, CONOUT$, COM1–9, LPT1–9} append `_`.

- [ ] **Step 1: Failing tests** — table-driven: `("a/b","a_b")`, `("a\\b","a_b")`, `("a:b","a_b")`, `("x..","x")`, `(" ","_")`, `("con.sql","con_.sql")`, `("CON","CON_")`, `("COM1","COM1_")`, `("a\x01b","a_b")`, `("  name  ","name")`, `("Таблица","Таблица")` (non-ASCII passes through).
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS. Commit: `feat: safe file-name components`.

### Task 7: Layout TOML load + validation

**Files:** Modify: `src/FbDump/Layout.cs`. Test: `tests/FbDump.Tests/LayoutTests.cs` (add). Reference: `fb_dump/layout.py:148-260` (`load`, `load_manifest`, `from_dict`, `_unsafe`, `_normalize_dir`, `_check_template`, `_str_table`).
**Interfaces:** Consumes: Tomlyn. Produces: `static Layout FromToml(string toml, string source)`; `static Layout? LoadManifest(string treeDir)` (returns null if no `.fb-dump.toml`); `sealed class LayoutException : Exception`. Rules (exact): unknown `version` ≠ 1 → refuse; keys outside {version, base, file, database, dirs, files} → refuse; `base` must be a known preset; `dirs` values: no absolute paths, no `..`, no drive letters, no `: * ? " < > |` ((`/` nests, `""` = root)); templates accept only `{name}`/`{type}` placeholders; category names in `[dirs]`/`[files]` accept only known keys (snake_case) → unknown = error.

- [ ] **Step 1: Failing tests** — valid custom doc (README example: `base = "plain"`, `dirs.table = "Tables"`, `dirs.index = "Tables/Indices"`, `files.index = "{name}.index.sql"`, `role = ""`) parses to expected `Layout`; errors: `version = 2`, `base = "nope"`, `dirs.table = "../x"`, `dirs.table = "/abs"`, `file = "{email}.sql"`, unknown key `foo = 1` → each throws `LayoutException`.
- [ ] **Step 2:** FAIL. **Step 3:** implement over Tomlyn (`TomlTable` model). **Step 4:** PASS. Commit: `feat: layout TOML loading and validation`.

### Task 8: ToToml byte parity (golden fixtures)

**Files:** Modify: `src/FbDump/Layout.cs`. Create: `tests/Parity/Goldens/layout-{numbered,plain,flat,custom}.toml` (recorded from Python). Test: `tests/FbDump.Tests/LayoutParityTests.cs`.
**Interfaces:** Produces: `string ToToml()` — deterministic, port of `fb_dump/layout.py` `Layout.to_toml` (read it during the task; every line, key order, quoting style identical).

- [ ] **Step 1: Record goldens** (not TDD — data capture):

```bash
cd ../firebird-dump-schema-deprecated
uv run fb-dump --print-layout                          > ../firebird-dump-schema/tests/Parity/Goldens/layout-numbered.toml
uv run fb-dump --layout plain --print-layout           > ../firebird-dump-schema/tests/Parity/Goldens/layout-plain.toml
uv run fb-dump --layout flat  --print-layout           > ../firebird-dump-schema/tests/Parity/Goldens/layout-flat.toml
printf 'base = "plain"\n\n[dirs]\ntable = "Tables"\nindex = "Tables/Indices"\n\n[files]\nindex = "{name}.index.sql"\n' > /private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/custom-layout.toml
uv run fb-dump --layout /private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/custom-layout.toml --print-layout > ../firebird-dump-schema/tests/Parity/Goldens/layout-custom.toml
```

- [ ] **Step 2: Failing tests** — for each fixture: `Assert.Equal(File.ReadAllBytes(fixture), Encoding.UTF8.GetBytes(layout.ToToml() + "\n"))` where `layout` = `Preset(name)` (or `FromToml(custom)` for custom); plus `Assert.DoesNotContain('\r', text)` on all four (Review Focus #1/#4).
- [ ] **Step 3:** implement `ToToml` (port `to_toml` exactly — `version = 1` written as the literal string `version = 1`, invariant). **Step 4:** PASS. Commit: `feat: manifest serialization with Python-parity goldens`.

### Task 9: Casefold (Python-parity Unicode folding)

**Files:** Create: `tools/gen-casefold.py` (generator, runs under `uv`), `src/FbDump/CaseFold.cs` (+ generated `src/FbDump/CaseFoldTable.g.cs`). Test: `tests/FbDump.Tests/CaseFoldTests.cs`.
**Interfaces:** Produces: `static string CaseFold(string s)` — semantics of Python `str.casefold()` (Unicode full case folding), used from Phase 3 on for path-collision detection.

- [ ] **Step 1: Failing tests** — `CaseFold("ß") == "ss"`; `CaseFold("İ") == "i̇"` (i + combining dot); `CaseFold("ABC") == "abc"`; `CaseFold("Таблица") == "таблица"`; property: for the generated table's every code point, `CaseFold(chr)` equals `python -c 'print(casefold)'` (spot-check 20 entries committed as test data).
- [ ] **Step 2:** FAIL. **Step 3:** generator script computes, via the Python oracle, every code point where Python `casefold` ≠ `ToLowerInvariant` result, emits a sorted `(uint rune, string fold)` table + binary-search lookup; fast path: ASCII → `ToLowerInvariant`. Run generator, commit generated file. **Step 4:** PASS. Commit: `feat: python-parity casefold with generated fold table`.

### Task 10: Settings + Config.Resolve

**Files:** Create: `src/FbDump/Config.cs`. Test: `tests/FbDump.Tests/ConfigTests.cs`.
**Interfaces:** Produces: `sealed record Settings(string Database, string? User, string? Password, string? Role, string Charset, string? FallbackCharset, string Isolation)`; `static Settings Resolve(IReadOnlyDictionary<string,string?> env, string? database = null, string? user = null, string? role = null, string? charset = null, string? fallbackCharset = null, string? isolation = null)`; `sealed class ConfigException : Exception`. Port `fb_dump/config.py` exactly (env names, `_NormCharset`, ISOLATIONS, DEFAULTS — all pinned in Global Constraints).

- [ ] **Step 1: Failing tests** — port `tests/test_config.py` (41 lines): flag beats env; whitespace-only database → `ConfigException`; `" win-1251 "` → `WIN1251`; fallback == charset → `ConfigException`; `"SNAPSHOT"` → `"snapshot"`; unknown isolation → `ConfigException` listing options; password read only from `ISC_PASSWORD`.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS. Commit: `feat: connection settings resolution`.

### Task 11: Arg parser + validation

**Files:** Create: `src/FbDump/Cli/Args.cs`, `src/FbDump/Cli/Validator.cs`. Test: `tests/FbDump.Tests/ArgsTests.cs`. Reference: `fb_dump/cli.py:34-236` (`_build_parser`, `_validate`).
**Interfaces:** Produces: `sealed record Args(string? Database, string? User, string? Role, string? Charset, string? FallbackCharset, string? Isolation, string? OutDir, string? Layout, bool PrintLayout, bool AllowPartial, bool Force, string? Type, bool List, bool Quiet, bool Verbose, IReadOnlyList<string> Names)`; `static Args? Parse(string[] argv, TextWriter err)` — null = usage error (message already printed); `static void Validate(Args a)` throwing `UsageException`. Hand-rolled parser (no System.CommandLine): long options with `=` or space values, short flags `-q/-v` combinable? (match argparse: not combined — `-qv` is an error), `--` terminator not used by Python — skip. Port `_validate` rules exactly (read them during the task: e.g. `--type` without `NAME…`/`--list`, targeted mode + `--allow-partial`, etc.).

- [ ] **Step 1: Failing tests** — table of `(argv, expected Args or UsageException)`: minimal `-d DSN`; `-d DSN ACCOUNT --type table`; `--print-layout`; `-o out --layout my.toml`; `-d DSN -q`; errors: no `-d`, unknown `--type x` (validate), `--layout` with targeted names when contradictory (validate per cli.py), `--allow-partial` with names (per _validate).
- [ ] **Step 2:** FAIL. **Step 3:** implement parser + validator (usage errors print `[ERROR] …`-style message to the error writer — exact text may differ from argparse). **Step 4:** PASS. Commit: `feat: argument parsing and validation`.

### Task 12: Main wiring — `--print-layout`, `--version`, offline end-to-end parity

**Files:** Create: `src/FbDump/Cli/Cli.cs` (`static int Main(string[] argv, TextWriter stdout, TextWriter stderr)`), rewrite `Program.cs` to call it with console streams (stdout wrapped: `new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }`, `"\n"` newlines). Modify: `src/FbDump/Meta.cs` (`Version = "1.0.0"` per the positioning amendment in ADR-0002 — full replacement, not a successor version). Test: `tests/FbDump.Tests/CliParityTests.cs`.
**Interfaces:** Consumes: everything above. Produces: offline CLI behaviors; exit mapping `UsageException|ConfigException|LayoutException → 2`.

- [ ] **Step 1: Failing tests** — in-process: `--print-layout` stdout bytes == `tests/Parity/Goldens/layout-{numbered,plain,flat,custom}.toml` bytes (Review Focus #4: byte compare catches BOM); `--layout plain --print-layout -d ignored` does NOT require a database (Python: print-layout exits before config — verify in `cli.py:238+` and port that short-circuit); `--version` → `fb-dump 2.0.0\n`, exit 0; `-h` → exit 0; missing database with a dumping invocation → exit 2; stdout has no `\r` in any case.
- [ ] **Step 2:** FAIL. **Step 3:** implement `Main` for the offline subset only (parse → validate → layout choice (`--layout` preset/file) → print). **Step 4:** PASS + full suite green. **Step 5:** `dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true` succeeds; run the binary `--print-layout | cmp - tests/Parity/Goldens/layout-numbered.toml` → identical. Commit: `feat: offline CLI with print-layout parity`.

## Phase 1 exit criteria

- `dotnet test` green; `dotnet build` warning-free; AOT publish clean.
- `--print-layout` byte-identical to Python for 4 layouts; `--version`, `-h`, usage errors behave per exit-code table.
- No database code has been written (that is Phase 2).
