# fb-dump Phase 5 — Parity Harness, CI, Release & Cutover (TDD/workflow plan)

> **Controller notes (2026-12-02):** (a) The cutover's GitHub mechanics are the user's decision and are
> written into Task 42's runbook verbatim (rename `deliciousNesquik/fb-dump` → `fb-dump-python`, archive,
> recreate under the freed name, push, release) — the plan prepares everything; the push/release are the
> user's manual steps. (b) **R1 (version) needs ratification** — the brief binds `2.0.0`, but ADR-0002's
> positioning amendment and `Meta.Version` say `1.0.0`; the plan binds the brief and amends the ADR.
> Ratify or flip before Task 42.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the rewrite: a differential harness that runs the Python 1.x oracle and the C# 2.0 product against the same fixture databases and reports the diff against the *documented* canonical deltas (zero unexpected diffs = pass); GitHub Actions CI on the 3-OS matrix (offline suite + builds + AOT publish per RID — no Firebird in CI); a tag-triggered release workflow (NativeAOT per RID → GitHub Release with artifacts and checksums); the public-repo surface (README, LICENSE, version 2.0.0); and the clean-break cutover runbook — push-ready, with the user's push and release as one-step manual actions.

**Architecture:** The harness (`tools/parity/`) treats both tools symmetrically as subprocesses that write trees: `uv run fb-dump` (1.x, from its own clone — its uv project is the oracle's environment) and the AOT `fb-dump` (2.0). Both trees are parsed by one statement splitter into per-object statement lists, classified by one kind classifier into `(category, kind)` multisets, compared per object, and every difference is either excused by a `deltas.toml` row (each row cites its document) or reported as UNEXPECTED with a non-zero exit. What is compared: the object inventory (tree file sets), per-object statement kinds, and counts. What is normalized away: identifier quoting, `POSITION n`, event-list order, type spellings inside a kind — the canonical spelling deltas ADR-0002 sanctions. What is *not* compared: statement order and bytes — the isql round-trip (the canonical DDL-correctness gate) owns order; the committed goldens own bytes. CI is one workflow, one job per OS, `fail-fast: false`: checkout → pinned SDK → build (0 warnings) → full offline suite → AOT publish for that OS's RID → the published binary answers `--version` (a smoke, offline). The release workflow runs the same matrix on a `v*` tag, adds a version-consistency gate and per-RID verification, then one job merges artifacts, hashes them, and creates the GitHub Release with `gh`. The live gate (fixture DB + Firebird server) stays a documented local runbook step — same shape as Phase 4's Task 34.

**Tech Stack:** Python 3.11+, stdlib only (the harness imports nothing from `fb_dump` — it runs the oracle as `uv run fb-dump`); `deltas.toml` read with `tomllib`. Workflows: `actions/checkout@v7`, `actions/setup-dotnet@v6` (`cache: true`, `cache-dependency-path: '**/*.csproj'`), `actions/upload-artifact@v4` / `actions/download-artifact@v5` (current majors at planning, 2026-12; verify at execution), `gh release create` (no third-party release action). .NET 10 NativeAOT per the official prerequisites — Ubuntu: `apt-get install clang`; Windows: the "Desktop development with C++" workload (the hosted windows-latest image carries it — cited in the workflow, verified on first run); macOS: Xcode CLT (present on runners).

**Spec:** AGENTS.md (hard rules, exit codes, Known restore limits); ADR-0001 (platform), ADR-0002 (canonical output; feature parity; 1.x-manifest compatibility), ADR-0003 (the DDL-trigger residual); `docs/applying-the-script.md` (the limits list — the deltas table's citation source); the Python 1.x oracle at `../firebird-dump-schema-deprecated` (runnable, `uv run fb-dump --version` → `fb-dump 1.2.2`, categories.py's emission shapes read for the delta design); `tools/live-check/README.md` (the private server, the seeds, the Phase 4 gate recipe); the master plan's Phase 5 (surviving scope: harness, CI, release, README, cutover; real-schema soak is future work).

**Scope boundary:** Fixture-only parity — the harness runs `livecheck` and `livecheck_d1` (both seeded by committed SQL under `tools/live-check/`); no real Reid database, ever. Real-schema soak with meta-mcp cross-check is explicitly future work (noted in the README and the parity README, not a task). The actual `git remote add`/push/rename/release execution is the user's runbook, not a task. Phase 5 touches production code only where a task says so: `Meta.cs` (version), `Writer.cs` (Task 39), the Phase 2/3 surfaces the riders touch — nothing else.

## Rulings this plan takes (ratify or flip before dispatch)

> **Controller amendment (2026-12-02, user decision): the product is renamed `firebird-dump-schema`.**
> Repo/forjour = `firebird-dump-schema` (GitHub, new repo — the Python `fb-dump` stays under its own name and is archived at cutover; no rename dance needed). Projects/namespaces: `FbDump` → `FirebirdDumpSchema` (sln, src, tests, namespaces, AGENTS.md, every reference). **The CLI command stays `fb-dump`** (`<AssemblyName>fb-dump</AssemblyName>` on the main project) — replacement continuity per ADR-0002 holds; the product's NAME is `firebird-dump-schema`, its COMMAND is `fb-dump`. Repo kit modeled on `~/Projects/firebird-trace-analyzer`: README with badges, `LICENSE.md` (**PolyForm Noncommercial 1.0.0**), `CODE_OF_CONDUCT.md`, `GLOSSARY.md`, `.github/workflows/{tests,release,docs}.yml`, `build/build.sh` (self-contained per-OS builds → `build/artifacts/`), Astro docs site in `docs/` + `docs.yml`. New task **35b** (below) lands the rename; Tasks 38/40/41 follow the trace-analyzer workflow names and kit.

### Task 35b: The rename — FirebirdDumpSchema, the repo kit's namesakes

**Files:** Rename `FbDump.sln` → `FirebirdDumpSchema.sln`; `src/FbDump/` → `src/FirebirdDumpSchema/`; `tests/FbDump.Tests/` → `tests/FirebirdDumpSchema.Tests/`; every namespace `FbDump…` → `FirebirdDumpSchema…`; `AGENTS.md` (commands, paths, the product name); `tools/live-check/live-check.csproj` (project reference); docs/ADRs' product-name mentions (the COMMAND stays `fb-dump` — ADR-0002's continuity clause now reads as the command clause).
**Steps:** mechanical rename (dotnet sln/csproj edits + namespace sweep) → build 0 warnings → whole suite green → AOT publish clean (`fb-dump` binary name preserved) → the parity harness's `--bin` default path updated → commit `refactor: the product is firebird-dump-schema; the command stays fb-dump`.
**Reviewer:** zero `FbDump` references outside git history; the binary on disk is still `fb-dump`; the parity harness compiles; goldens untouched.


> **Controller ratification (2026-12-02): R1–R6 ratified as written.**
> On R1: the 2026-11-28 positioning amendment predates the cutover decision. The C# repo taking the `fb-dump` name on GitHub — replacing the published 1.x line — is succession of the published artifact, and 2.0.0 communicates exactly that. Task 42's dated ADR amendment records the supersession; `Meta.Version` flips to `"2.0.0"` with the release workflow gating the tag against the binary's own `--version`.

Each is pinned by a test or by the committed evidence; flipping one after dispatch is a reviewed change, never a quiet edit.

- **R1 — Version 2.0.0.** The brief binds 2.0.0; ADR-0002's positioning amendment (2026-11-28) said "version numbering starts at 1.0.0", and `Meta.Version = "1.0.0"` ships. The plan binds the brief: Task 42 amends ADR-0002's Related-decisions section with a dated note ("Amended 2026-12-02, controller: the version starts at 2.0.0 — the clean-break cutover replaces the published 1.x line at the same repository name") and flips `Meta.Version` to `"2.0.0"`. No test pins the old string (checked: `CliTests` asserts only that `--version` early-exits). The release workflow gates the tag against the binary's own `--version`. **This is the one ruling to ratify explicitly.**
- **R2 — No Firebird in CI.** Decision (a) of the brief. The offline suite (1675 tests) never reaches a socket and runs identically on all 3 OS; the live gate's value is byte-proof against the committed goldens, which needs the private Firebird 5 root (`tools/live-check/README.md`) — a macOS-local recipe (framework paths, `databases.conf` aliases, port 30550). Ubuntu's apt carries Firebird 3.0 only, and the fixture needs 5 (`RDB$CONDITION_SOURCE`, partial indices); FB4/5 server in CI would mean a maintained install matrix on 3 OS for a gate that is already proven per commit locally — flakiness without new coverage. The carried Windows items land as follows: the cwd-in-subdirectory live case → the Windows matrix runs the writer's cwd/in-place unit tests against a real Windows filesystem (they are filesystem-only by design); FB3/4 catalog forms → the offline fakes (`FakeCatalog` scripts FB3's no-FB4/5-columns shape; Task 38 verifies FB4-form coverage and extends a fake row if missing). The Windows-live and mount-point cases stay documented local items. Every push proves the 3 RIDs publish — which de-risks the release workflow before a tag is ever pushed.
- **R3 — The parity contract.** Compared: (1) the object inventory — each tree's file set, normalized by layout (both run `--layout numbered`; paths compare after `SafeComponent`, POSIX separators); (2) per object, the multiset of statement kinds (see Task 35's table); (3) counts per category. Normalized away (identical rules on both sides, before classification): quoted vs unquoted identifiers (uppercased), `POSITION n`, event-list order (sorted, deduped — ADR-0002's declared-order spelling vs firebird-lib's bit order), `START WITH 0` truthiness. **Not** compared: bytes and statement order — the goldens and the isql round-trip own those (ADR-0002's verification basis). A delta row may excuse a *pair of differing spellings*, never an absence: a kind present on one side only is always a diff.
- **R4 — The deltas table is data, and every row cites.** `tools/parity/deltas.toml`: `[[delta]]` rows with `id`, `python` regex, `csharp` regex, the shared `kind` they both map to, and a `reason` that names its document (`docs/adr/*.md`, `docs/applying-the-script.md`, `tools/live-check/README.md`). A row without a citation is a review rejection. Seeded from code reading (Task 36), grown only from observed live diffs (Task 37) — a row added for a diff nobody documented is a reviewed canonical decision, not harness tuning.
- **R5 — The oracle's location and its afterlife.** The harness takes `--oracle DIR` (default `../firebird-dump-schema-deprecated`, the uv project that provides `fb-dump` 1.x). **The cutover deletes that clone (runbook step 6) — after it, parity runs re-clone the oracle from `github.com/deliciousNesquik/fb-dump-python`** (the renamed archive; Task 37's README documents this). Until the runbook's steps 2–6 run, the clone stays untouched — it is the harness's oracle and the seed of truth for 1.x behavior.
- **R6 — Ledger placements.** (1) Symlinked-ancestor canonicalization: fixed in Phase 5 (Task 39) — it is a real user-facing bug (a stranded shell), unit-testable offline via the `/tmp` → `/private/tmp` alias. (2) Strict-decode seed gap (unclosable by SQL on 5.0.3, phase2-live-facts finding 6): soak note — README's limits pointer + parity README's "what the fixture cannot cover" + future-work line. (3) GoldensTests parser dedupe: rider on Task 37 (the harness's tree parser and the test-side parser share one helper). (4) `Events()` re-decode refactor + the `FbDump.csproj` "revisit provider AOT annotations" note: riders on Task 38. (5) Evidence-fidelity minors and the ExitCode/AGENTS qualifiers: closed in Phase 4, nothing owed — restated here so the ledger page retires clean.

## Global Constraints (carried + phase-specific)

- All Phase 1–4 rules (AGENTS.md): `\n`-only, no BOM, invariant numbers, ordinal compares, NO-WAIT read-only transactions, serial tests with `LogScope`, commits with no AI mentions, the whole suite before every commit, AOT clean with no new diagnostic after any production edit.
- **No socket in unit tests, still.** Tasks 35, 36, 38's tests, and every C# test this phase adds are offline. The harness's live run (Task 37) is a runbook step with committed evidence, exactly like Phase 4's gate — never a unit test, never CI.
- **The harness never imports the oracle.** Subprocess `uv run fb-dump …` with cwd at `--oracle`; stdlib only; Python 3.11+ (`tomllib`); the harness's own files are LF, UTF-8, no BOM. The harness's tests (Task 35/36) run via `uv run --with pytest pytest tools/parity` from the C# repo root — an ephemeral env; the oracle's own pytest config (coverage gate) is never triggered.
- **Evidence under `tools/`:** the parity report and the bite-proof land as `tools/parity/parity-<date>.txt`, same discipline as `phase4-gate-2026-12-02.txt` — the file's header names the commit under test, and a diff is a reviewed change, never regenerated in passing.
- **Exit codes:** unchanged (0/1/2/3); the harness's own exit contract is 0 = zero unexpected diffs, 1 = any unexpected diff or a tool/run failure (its stderr says which).
- **Version single-source:** `Meta.Version` only — no csproj `<Version>`; the release notes file must exist before a tag; the release workflow refuses a tag whose number does not match the binary's `--version`.
- **Repo hygiene:** `TestResults/`, `bin/`, `obj/`, `.superpowers/`, `.venv/` are already ignored (verified against the dotnet-new gitignore) — nothing new enters `git status` that a task does not commit on purpose; `tests/Fixtures/` stays tracked.
- **Workflow pins:** checkout/setup-dotnet/upload-artifact/download-artifact pinned to the majors named in Tech Stack with a header comment recording the date they were checked; no third-party actions beyond the official `actions/*` set.

## Review Focus

1. **Normalization must not mask a regression.** The differ reports a kind present on one side only as a diff, always. The only thing a delta row can do is map two *present* spellings onto one kind. A reviewer's first question about any `EXPECTED` line: "is the other side's statement actually there?"
2. **Splitter fidelity.** The statement splitter is snapshot-tested against the committed `livecheck.tree.txt` (75 files; per-file statement counts pinned). A mis-split that silently drops statements makes the whole harness vacuous — it would report parity between two half-parsed trees.
3. **Delta-row drift.** Every row cites; a live diff that becomes EXPECTED without a document behind it is the canonical decision being made silently — refuse it.
4. **CI honesty.** No `continue-on-error` anywhere; the publish step failing must fail the job; Windows skips must print their skip reason (the AGENTS.md rule); the suite runs serially in one job per OS (no sharding — `Log` is static state; the same `dotnet test` invocation as local).
5. **The cutover's ordering.** The oracle clone is deleted only after steps 2–4 are verified; the runbook states it as a hard constraint, and the parity README cross-references it (R5).
6. **The version gate.** `Meta.Version`, the tag, and the release notes file agree — enforced by a workflow step, not by discipline.

---

### Task 35: The parity harness's core — split, classify, record

**Files:**
- Create: `tools/parity/parity_check.py` (runner + splitter + classifier + record model; stdlib only), `tools/parity/README.md` (stub — completed in Task 37).
- Test: `tools/parity/tests/test_split_classify.py` (run: `uv run --with pytest pytest tools/parity` from the repo root).

**Interfaces:**
```python
# Statement splitting — the render rules in reverse, applied identically to both sides' tree files.
def split_statements(file_text: str) -> list[str]:
    """One entry per statement: PSQL statements are the SET TERM blocks' bodies
    (terminator stripped, wrapper lines dropped); plain statements are the
    `;\\n`-terminated units. Blank lines and the `-- ===== path =====` headers
    the tree golden joins with are not statements. The rules mirror
    fb_dump/render.py (the one renderer both tools descend from)."""

def classify(category: str, statement: str, rules) -> str:
    """The kind token for one statement of one object, e.g. 'create-table',
    'constraint-pk', 'grant', 'comment', 'recreate-package-body'. `rules` is the
    loaded deltas.toml (Task 36); Task 35 ships it as an empty table — the
    classifier's default rule list must classify BOTH tools' real output on the
    fixture without any delta row (the spelling deltas normalize away)."""

# The record model — what the differ (Task 36) consumes.
@dataclass
class ObjectRecord:
    category: str          # "table", "procedure", ... — from the numbered dir name
    name: str              # file stem, uppercased
    kinds: dict[str, int]  # kind -> count (a multiset)

def parse_tree(tree_dir: str) -> dict[tuple[str, str], ObjectRecord]:
    """Walk a dumped tree (numbered layout): every *.sql file becomes one
    ObjectRecord keyed (category, name); DATABASE.sql becomes ("database", "DATABASE")."""
```
- The kind table (frozen by this task's tests, one test per row of both tools' real shapes): `create-role`, `create-collation`, `declare-udf`, `create-sequence`, `create-exception`, `create-domain`, `create-table`, `alter-identity` (`SET GENERATED ALWAYS`), `alter-increment` (`SET INCREMENT BY`), `alter-sql-security`, `constraint-pk|unique|check|fk`, `create-index`, `alter-index-inactive`, `stub-external` (`… EXTERNAL NAME`), `create-function`, `create-procedure`, `create-view`, `create-package`, `recreate-package-body`, `create-trigger`, `comment`, `grant`, and for DATABASE.sql: `set-dialect`, `charset-note` (`-- Default character set:`), `alter-charset-default`, `comment-database`, `comment-charset`.
- Normalization inside `classify` (before the rules): identifiers unquoted and uppercased; `POSITION n` dropped; trigger event lists sorted + deduped (`AFTER INSERT OR UPDATE` ≡ `AFTER UPDATE OR INSERT` — the declared-order vs bit-order delta, cited in the task comment to `ViewsPackagesTriggers.cs` and `categories.py:_ddl_trigger_event`); `1.x`'s always-`POSITION {n or 0}` (categories.py:352) vs 2.0's POSITION-only-when-nonzero — masked by the same rule.

**Steps:**
- [ ] **Step 1: Failing tests** — (a) splitter rows on literal strings: a two-statement plain file; a PSQL file with `SET TERM ^ ; … ^  SET TERM ; ^` and a terminator that fell back (`SET TERM ~ ;`); the tree golden's join form (`-- ===== 07_TABLES/X.sql =====` headers between files); a trailing line comment (`-- note\n;\n`) stays one statement. (b) the snapshot: **parse the committed `tests/Fixtures/goldens/livecheck.tree.txt`** → 75 object records; pin per-category counts (9 tables' worth of records including `DATABASE.sql`, 11 triggers, 6 procedures, 2 packages with `recreate-package-body` present, …) and a handful of exact per-object kind multisets (a table with named + unnamed constraints; an inactive index (`create-index` + `alter-index-inactive`); a UDR procedure (`stub-external` only); a package with a body; the database record's kinds). (c) classifier rows: the same kind from both spellings — `ALTER TABLE "T" ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID)` and `ALTER TABLE T ADD PRIMARY KEY (ID)` both → `constraint-pk` (the mapping lives in the default rules; deltas.toml records the *citations*, Task 36); `CREATE OR ALTER TRIGGER X ACTIVE AFTER UPDATE OR INSERT POSITION 0` ≡ `… BEFORE INSERT OR UPDATE` → `create-trigger` after event normalization; `CREATE SEQUENCE`/`START WITH` truthiness rows. (d) `parse_tree` on a synthetic mini-tree (committed strings): a name with a blank survives; a `flat` layout is refused with a clear error (the harness pins `numbered`).
- [ ] **Step 2:** FAIL. **Step 3:** implement (splitter ≈ 60 lines, classifier a rule list, `parse_tree` a walk). **Step 4:** PASS; `uv run --with pytest pytest tools/parity` green; the C# suite untouched and green (nothing here is C#).
- [ ] **Step 5:** Commit `feat: the parity harness splits and classifies both dumps`.

**Reviewer:** Focus 2; the snapshot against `livecheck.tree.txt` is the fidelity proof; no `fb_dump` import anywhere (`grep -n "fb_dump" tools/parity` → only in comments); the kind table is closed (an unknown statement raises, never silently kindless).

### Task 36: The deltas table and the differ

**Files:**
- Create: `tools/parity/deltas.toml`, extend `tools/parity/parity_check.py` (the differ, the report writer, the exit contract, the CLI).
- Test: `tools/parity/tests/test_differ.py` (add).

**Interfaces:**
```toml
# tools/parity/deltas.toml — a difference 1.x and 2.0 may show, with the document that decides it.
# A row excuses a PAIR of spellings (both sides' statements exist, spelled differently); it never
# excuses an absence. Adding a row for an undocumented diff is a canonical decision (R4).
[[delta]]
id = "unnamed-engine-constraint"
python = '^ALTER TABLE (\S+) ADD CONSTRAINT \S+ (PRIMARY KEY|UNIQUE|CHECK|FOREIGN KEY)'
csharp = '^ALTER TABLE (\S+) ADD (PRIMARY KEY|UNIQUE|CHECK|FOREIGN KEY)'
kind = "constraint-{1}"     # the shared token; {n} = capture groups, both sides' captures must agree
reason = "a constraint the declaration left unnamed: 1.x writes the engine's INTEG_<n>, 2.0 writes the constraint unnamed — tools/live-check/README.md ('the one defect the gate had caught'), ADR-0002 (canonical)"
# Seeded with the rows code reading predicts; Task 37 grows it only from observed diffs:
#   trigger-event-order (categories.py bit order vs declared order — normalization also masks it;
#     the row documents WHY the mask is sound, citing both sources),
#   index-deactivate-spelling (fill the exact 1.x spelling from the first live run),
#   generator-start-with (1.x's `if start:` truthiness vs 2.0's default test).
```
```python
# The CLI (all flags have defaults so the runbook command stays short):
#   python3 tools/parity/parity_check.py [--bin PATH] [--oracle DIR]
#     [--dsn-livecheck DSN] [--dsn-d1 DSN | --skip-d1] [--user SYSDBA]
#     [--report FILE]        # default: stdout; the runbook passes tools/parity/parity-<date>.txt
# Password: ISC_PASSWORD env only (both tools read it themselves). Exit 0 = every case ran both
# tools (exit 0 each), the file sets are equal, zero UNEXPECTED diffs. Exit 1 otherwise; stderr
# says which case and which diff.
def diff_trees(py: dict, cs: dict, deltas) -> list[Diff]:
    """Per (category, name) in either tree: kinds-only-on-one-side → Diff(kind, side, None);
    counts differing or spellings not mapping to one kind → Diff(kind, 'py', 'cs'). Every Diff
    records whether a delta row excused it (row id) or it is UNEXPECTED."""

def write_report(...) -> str:
    """Header: date, the C# commit (git rev-parse HEAD), $BIN --version, the oracle's HEAD and
    `fb-dump --version`; per case: object counts both sides, the file-set diff, each Diff line as
    'EXPECTED(delta-id) ...' or 'UNEXPECTED ...'; the summary line 'unexpected: N'."""
```

**Steps:**
- [ ] **Step 1: Failing tests** — (a) a missing kind (`py` has `grant`, `cs` doesn't) is UNEXPECTED even when a delta row exists for that kind's spelling — the row maps two *present* spellings, never an absence (R3/Focus 1); (b) the unnamed-constraint row: a tree pair whose table constraints differ exactly as the row spells → `EXPECTED(unnamed-engine-constraint)`, and with the capture groups disagreeing (PK vs CHECK) → UNEXPECTED; (c) a row whose `python` pattern matches but `csharp`'s statement is absent → UNEXPECTED; (d) the report: on a fixed synthetic pair, the exact header lines and the `unexpected: N` summary; (e) the exit contract: zero unexpected → 0; one unexpected → 1 with the case named on stderr; a tool exiting 3 (a partial dump) → exit 1 before any diffing (a partial tree is not comparable — the report says so); (f) `deltas.toml` loader: a row without `reason` or without both patterns raises (the citation rule is enforced by the loader, not by hope).
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS (`uv run --with pytest pytest tools/parity`).
- [ ] **Step 5:** Commit `feat: the documented deltas table drives the parity verdict`.

**Reviewer:** Focus 1 and 3; every row in `deltas.toml` as shipped carries a `reason` naming a real document (open each one); `{n}` capture agreement is checked (a row that maps PK to CHECK is a hole, not a mapping).

> **Controller amendment (2026-12-02, from the Task 36 review and its fix-round re-review):** the plan's premise "1.x writes the engine's INTEG_<n>" is refuted by the oracle's own dependency — firebird-lib 2.0.1 omits any `INTEG_`-prefixed constraint name (`schema.py:3969-3971`), so 1.x's unnamed-constraint spelling equals 2.0's after normalization, and the plan-verbatim `python` regex (`ADD CONSTRAINT \S+`) can never match 1.x's real output; the unnamed-constraint rows become identical-anchored documentation. The bite-proof row is **`trigger-event-order`** — six real fixture pairs (LC_TRG_AU, BI, INACTIVE, UDR, UIOU, VIEW; 1.x spells `FOR {relation} {state}` + bit-order events + always POSITION, 2.0 spells `{state} {events} ON {relation}` in declared order, POSITION only when nonzero): with the row → `EXPECTED(trigger-event-order)` → exit 0; commented out → those six pairs `UNEXPECTED` → exit 1. **`trigger-sql-security`** (the real LC_TRG_AIOUD pair) is the second load-bearing row, same two directions. The `fk-referential-rules` pair is NOT a bite: normalize()'s NO ACTION fold (both sides) leaves the real LC_FK_PARENT spellings equal, so the constraint rows are documentation pinning a shared spelling — a genuinely different action still surfaces UNEXPECTED, but no row flip is needed to show it. Task 37 step 3 and the exit criterion below read accordingly.

### Task 37: The live differential run — the fixture passes, with committed evidence

**Files:**
- Create: `tools/parity/parity-2026-12-xx.txt` (the evidence), complete `tools/parity/README.md` (the runbook).
- Modify: `tests/FbDump.Tests/GoldensTests.cs` (rider: one shared `GoldenTree.Parse` helper replaces the duplicated tree-file parsing; byte behavior unchanged).
- Modify: `docs/applying-the-script.md` — only if a live diff exposes a limit the doc under-states (reviewed change if so).

**The recipe (every step's output goes into the evidence file):**
```bash
# 0. the private server per tools/live-check/README.md (start; the seeds exist; no re-seed needed —
#    the C# side's byte check below is the proof), then:
T=<tmp>/opencode/spike-fb/t37
export ISC_PASSWORD=masterkey
dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true        # exit 0, no diagnostic line
BIN=$PWD/src/FbDump/bin/Release/net10.0/osx-arm64/publish/fb-dump
# 1. the C# side is the committed golden first (the gate's own proof, reused as the parity precheck):
$BIN -d localhost/30550:livecheck -u SYSDBA -q | cmp - tests/Fixtures/goldens/livecheck.script.sql
# 2. the differential run, both cases:
python3 tools/parity/parity_check.py --bin $BIN \
  --report tools/parity/parity-2026-12-xx.txt; echo "exit $?"     # 0
#    (the harness runs, per case: `uv run fb-dump -d <dsn> -u SYSDBA -o <tmp>/py-<case>` from
#     --oracle, and `$BIN -d <dsn> -u SYSDBA -o <tmp>/cs-<case>`; both trees parsed, compared.)
# 3. the bite proof — the machinery must be shown to bite:
#    comment the trigger-event-order row out of deltas.toml, rerun step 2 to a scratch
#    report → exit 1, the report names the six trigger pairs UNEXPECTED; restore the row,
#    rerun → 0. Both outputs go into the evidence file. (trigger-sql-security is the
#    second load-bearing row — the LC_TRG_AIOUD pair flips with it the same way.)
# 4. the oracle answers for itself (its version line, its tree's file count vs the C# count).
```

**Steps:**
- [ ] **Step 1:** server up per the README; step 1 of the recipe green (no diff). **Step 2:** run the recipe; every UNEXPECTED diff stops the task — each one is either (a) a documented canonical delta → add its cited `deltas.toml` row (a reviewed change, the row lands in this task's commit) or (b) a real gap → fix in the product or in the oracle understanding, never excuse silently. Grow the table from what the run *actually showed* (R4). **Step 3:** the bite proof (recipe step 3) — both runs' outputs in the evidence file. **Step 4:** `tools/parity/README.md`: the runbook (server, seeds, the exact commands, how to read a report, what EXPECTED/UNEXPECTED mean, the post-cutover oracle note — re-clone from `fb-dump-python`, R5), and "what the fixture cannot cover" (the strict-decode trigger, package-body staleness, unknown-grantee rows — soak/future work). **Step 5:** the GoldensTests rider: one `GoldenTree.Parse` helper, the duplicated parsers gone, `dotnet test` green byte-identically. **Step 6:** the whole C# suite green; Commit `test: the fixture passes the differential harness with zero unexpected diffs`.
- [ ] **Step 7 (only if diffs demanded product changes):** the fix commits land BEFORE this task's evidence commit, each with its own suite-green proof.

**Reviewer:** Focus 1, 3, 5; the evidence is the AOT binary's (not `dotnet run`'s); the bite proof shows `exit 1` with the diffs named — a harness that cannot fail proves nothing; every table row added here cites its document; the evidence file's header names the commit under test.

### Task 38: CI — the 3-OS matrix, no Firebird

**Files:**
- Create: `.github/workflows/ci.yml`.
- Modify (riders): `tests/FbDump.Tests/Support/FakeCatalog.cs` and/or the reader tests — verify FB4-form coverage (a server with `RDB$SQL_SECURITY` but without FB5's `RDB$CONDITION_SOURCE`); add one fake row/case if missing. `src/FbDump/` — the `Events()` re-decode refactor (behavior-preserving; the trigger tests stay green untouched). `src/FbDump/FbDump.csproj` — the provider-AOT-annotation revisit: check whether a `FirebirdSql.Data.FirebirdClient` release ≥ 10.3.4 ships AOT annotations; if yes and the IL2104/IL3053 summaries go, narrow the `NoWarn`; if no, replace the csproj comment's "Revisit (Phase 5)" with the dated finding.

**The workflow (shape, not line-by-line YAML):**
```yaml
name: ci
on: { push: { branches: [main] }, pull_request: {} }
concurrency: { group: ci-${{ github.ref }}, cancel-in-progress: true }
permissions: { contents: read }
jobs:
  build:
    strategy:
      fail-fast: false
      matrix: { os: [ubuntu-latest, macos-latest, windows-latest] }
    runs-on: ${{ matrix.os }}
    steps:
      # checkout@v7, setup-dotnet@v6 (global-json-file: global.json, cache: true,
      #   cache-dependency-path: '**/*.csproj') — pins with a dated header comment.
      # ubuntu only: sudo apt-get install clang   (the official AOT prerequisite)
      # dotnet build                               # 0 warnings (TreatWarningsAsErrors)
      # dotnet test                                # the whole serial suite; one job per OS, no sharding
      # dotnet publish src/FbDump -c Release -r <rid> -p:PublishAot=true
      #   # rid by OS: ubuntu→linux-x64, macos→osx-arm64, windows→win-x64; zero fb-dump diagnostics
      # the binary answers --version (shell: bash everywhere, incl. Windows/Git Bash)
      # actions/upload-artifact@v4 → fb-dump-<rid> (the release workflow re-publishes; this artifact
      #   is for inspection, not for release)
```
- No Firebird anywhere (R2); the header comment cites this plan's R2 and the official AOT prerequisites per RID.

**Steps:**
- [ ] **Step 1: Failing checks before the file exists** — (a) the riders: FB4-form coverage check (grep the fakes for a `RDB$SQL_SECURITY`-without-`RDB$CONDITION_SOURCE` shape; if absent, add the scripted case and its test); the `Events()` refactor with the trigger tests untouched; the provider annotation check (query the provider's assembly for `[assembly: AotCompatible]`-era attributes or its release notes; record the finding). **Step 2:** riders green (whole suite), commit `refactor: the trigger events decode once, and the fb4 forms have a fake` (split per what actually changed). **Step 3:** write `ci.yml` per the shape above; validate: YAML parses (`python3 -c "import yaml,sys; yaml.safe_load(open('.github/workflows/ci.yml'))"`), the action pins carry the dated comment, and **each matrix command is proven locally**: build/test/publish run here on macOS (osx-arm64) verbatim; the linux-x64 command is proven in Docker in Task 40's ladder (reference it); win-x64's proof is CI itself on the first push — the plan says so, honestly (R2, risk note). **Step 4:** the whole suite green; Commit `ci: the three-os matrix builds, tests and publishes without a database`.

**Reviewer:** Focus 4; no `continue-on-error`; the Windows matrix actually runs the writer's cwd/in-place tests (they are filesystem-only — verify the skip list on a Windows-less machine by reading the tests' skip conditions: chmod cases skip, cwd cases do not); the ledger items (Windows cwd case → matrix; FB3/4 forms → fakes) are marked closed here or moved with a reason.

### Task 39: The writer resolves symlinked ancestors (ledger ruling)

**Files:**
- Modify: `src/FbDump/Writer.cs` (`NeedsInPlace` and the resolution step of Task 27/28 — component-wise canonicalization of `outDir` and the cwd before the compare; `Path.GetFullPath` resolves links only at the *final* component today).
- Test: `tests/FbDump.Tests/WriterTests.cs` (add).

**Interfaces:** unchanged signatures — `NeedsInPlace(string outDir, string cwd)` compares two fully component-resolved paths (each ancestor resolved via `FileSystemInfo.ResolveLinkTarget(recursive: false)` walk, falling back to the lexical component where resolution fails); the in-place fallback now triggers when a *symlinked ancestor* makes the lexical compare miss the cwd-inside case.

**Steps:**
- [ ] **Step 1: Failing test** — a directory created under a symlinked ancestor (macOS: the temp root under `/tmp` → `/private/tmp` is exactly the carried case; construct the link explicitly where `/tmp` is not a link, skip on Windows with the reason): a tree written at `<link>/schema`, the test's cwd set inside `<link>/schema` → `ReplaceTree` takes the in-place path (the Debug line "cannot be renamed (the current directory is inside it)"), the directory survives, no `.fb-dump-old` — before the fix, the lexical compare (canonical temp root vs linked spelling) misses it and the swap strands the cwd. **Step 2:** FAIL (verify it fails on macOS for the carried reason). **Step 3:** implement the component-wise walk; the AOT publish after — zero fb-dump diagnostics (`ResolveLinkTarget` per-component is the API Phase 4 already proved). **Step 4:** PASS; whole suite green (the Phase 4 writer tests untouched — this widens the fallback's trigger set, changes no message). **Step 5:** Commit `fix: the writer resolves symlinked ancestors before the cwd check`.

**Reviewer:** the resolution walk is bounded and failure-tolerant (an unresolvable component → lexical, as today); no behavior change when no link exists (the existing WriterTests are the proof); AGENTS.md's ledger bullet for this item is struck in Task 43's phase close.

### Task 40: The release workflow — tag → artifacts → GitHub Release

**Files:**
- Create: `.github/workflows/release.yml`.

**The workflow (shape):**
```yaml
name: release
on: { push: { tags: ['v*'] } }
permissions: { contents: read }
jobs:
  build:   # the ci.yml matrix, repeated: fail-fast: false, one RID per OS, dotnet publish AOT,
           # plus: the version gate — `$BIN --version` must equal "fb-dump ${GITHUB_REF_NAME#v}",
           #       else the job fails before uploading;
           # each OS zips its binary: fb-dump-vX.Y.Z-<rid>.zip (the binary only; the .pdb/.dbg/.dSYM
           # are not published — noted in the workflow), upload-artifact@v4.
  release:
    needs: build
    runs-on: ubuntu-latest
    permissions: { contents: write }
    steps:
      # download-artifact@v5 (all) → one SHA256SUMS.txt over the zips (sha256sum, invariant order)
      # NOTES=docs/release/${GITHUB_REF_NAME}.md — must exist (checked out with the tag), else fail:
      #   "write the release notes before tagging" (the discipline is enforced, not hoped for)
      # gh release create "$GITHUB_REF_NAME" --title "fb-dump $VER" --notes-file "$NOTES" *.zip SHA256SUMS.txt
```

**Steps:**
- [ ] **Step 1:** the per-RID verification ladder, run locally BEFORE the workflow is trusted (the brief's requirement — each RID's publish verified where this machine can, honestly CI-only where it cannot): (a) osx-arm64 — proven already (Phase 4's gate); re-run publish + `--version` + `--print-layout | cmp` against the goldens, record. (b) linux-x64 — Docker (cross-OS AOT is not supported on macOS; the official docs' Dockerfile pattern is the citation): `docker run --rm -v "$PWD":/repo -w /repo mcr.microsoft.com/dotnet/sdk:10.0 bash -c "apt-get update -qq && apt-get install -y -qq clang && dotnet publish src/FbDump -c Release -r linux-x64 -p:PublishAot=true && /repo/src/FbDump/bin/Release/net10.0/linux-x64/publish/fb-dump --version"` → publish exit 0, the binary answers inside the container. No Docker on the machine → CI-only with the risk stated (mitigated: ci.yml proves linux-x64 publish on every push). (c) win-x64 — CI-only by necessity (no local Windows); mitigated the same way; the risk note goes in the workflow's header comment and the parity/live READMEs. **Step 2:** write `release.yml`; YAML-validate as in Task 38. **Step 3:** a dry-run of the release job's merge steps is impossible without a repo — the runbook (Task 42) carries the post-push verification; record that in the workflow comment. **Step 4:** Commit `ci: the tag builds the release artifacts and publishes them`.

**Reviewer:** the version gate runs in the matrix job (a mistagged push fails fast, before artifacts); the release job cannot run when any matrix job failed (`needs: build`, no `if: always()`); no third-party release action; `permissions` scoped per job; the notes-file absence fails with a message that says what to do.

### Task 41: README, LICENSE, repo hygiene

**Files:**
- Create: `README.md`, `LICENSE` (MIT, copied from the deprecated repo — same author/copyright line).
- Modify: `.gitignore` only if the riders demand it (they should not — verify `git status` is clean of strays after this task).

**`README.md` (English only — the RU port is future work, noted):**
- What fb-dump is: a native C# CLI (.NET 10, NativeAOT single file per OS) that reads a live Firebird 3/4/5 catalog and writes the schema as one `.sql` file per object (the tree, `--out`) or one ordered apply script (stdout); it **replaces** the Python 1.x tool outright — same command surface; output is canonical (deterministic, self-consistent), not byte-identical to 1.x (ADR-0002); 2.0 **reads** 1.x trees (`.fb-dump.toml` manifests), and the first 2.0 dump of an existing 1.x tree is a one-time full diff.
- Install: the prebuilt binaries from GitHub Releases per RID (`fb-dump-vX.Y.Z-<rid>.zip`), verify against `SHA256SUMS.txt`; macOS unsigned-binary Gatekeeper note; no Firebird client library needed (managed wire protocol).
- Usage: the full dump (script, `--out` tree), targeted export/refresh, `--list`, layouts (`--print-layout`, presets), connection options (`--charset`, `--fallback-charset`, `--isolation`), the exit-code table (0/1/2/3) — terse, linking `docs/applying-the-script.md` for the apply order, the two-artifact story, and the Known limits (the five shapes + `isql -nodbtriggers`).
- Development: build/test/publish commands (from AGENTS.md), `tools/live-check` (the private-server recipe and the live gate), `tools/parity` (the differential harness — fixture-only), CI: what the 3-OS matrix does and why no Firebird runs in CI (R2, one paragraph).
- Licenses: MIT for fb-dump; `FirebirdSql.Data.FirebirdClient` is IDPL (Mozilla family) — the ADR-0001 note, restated for users.

**Steps:**
- [ ] **Step 1:** write `README.md`; copy `LICENSE`. **Step 2:** verify every README claim against the repo: each command runs as shown (`--help` output quoted, not invented); links resolve (`docs/applying-the-script.md`, `docs/adr/*`); the exit-code table matches AGENTS.md's matrix verbatim. **Step 3:** `git status` clean of strays; Commit `docs: the readme and the license make the repo public-ready`.

**Reviewer:** no claim without a source in the repo (the README is the repo's shop window — the deprecated one's structure is the shape, the facts are this repo's); no RU section started (half a translation is worse than none); the limits section links, never re-states (one source of truth).

### Task 42: Version 2.0.0, the history move, and the cutover runbook

**Files:**
- Modify: `src/FbDump/Meta.cs` (`Version = "2.0.0"`), `docs/adr/0002-no-parity-canonical-csharp.md` (the dated amendment note, R1), `AGENTS.md` (the version note where the record states it).
- Create: `docs/release/v2.0.0.md` (the release notes the workflow requires), `docs/release/cutover.md` (the runbook), `docs/history/README.md` + `docs/history/plans/` (the five plans copied from the deprecated repo: the master plan and phases 2–5; the C# ADRs are already here — nothing else moves).

**`docs/release/v2.0.0.md` (the notes' skeleton):** what 2.0 is (the replacement framing, ADR-0002's amendment); the artifacts per RID + checksums; the one-time-diff migration note (existing 1.x trees — ADR-0002's consequence, already user-facing in the README); what changed against 1.x at the canonical level (the deltas the parity harness documents — link `tools/parity/deltas.toml` and `docs/applying-the-script.md`); the known limits (link); the requirements (no client library; Firebird 3/4/5 server).

**`docs/release/cutover.md` — the runbook (numbered, exact, this ordering is binding):**
> **HARD CONSTRAINT — read first.** The differential harness runs Python 1.x from the local clone
> `~/Projects/firebird-dump-schema-deprecated`. Steps 2–6 happen **after** the Phase 5 gate (Task 43:
> zero unexpected diffs, everything green) and after `v2.0.0` is tagged locally — never before. Until
> then the clone stays untouched.

1. **Gate + tag (local, the agent's part):** Task 43's gate green; `git tag -a v2.0.0 -m "fb-dump 2.0.0"`; `git tag` shows it; the working tree clean.
2. **On GitHub (manual — `gh` is NOT installed on this machine; web UI, or install `gh` and script it):**
   a. **Rename (optional but recommended, user decision 2026-12-03 — the force-push variant):** `https://github.com/deliciousNesquik/fb-dump` → **Settings** → **General** → **Repository name**: rename to **`firebird-dump-schema`** → confirm. (Typo guard: the account is `deliciousNesquik`.) Stars, watchers, issues and releases are properties of the REPOSITORY — they survive both the rename and the force-push below. GitHub redirects the old URL automatically (and keeps redirecting: no new repo is created under the old name). If the rename is skipped, the kit's 15 slug references (`deliciousNesquik/firebird-dump-schema`) must be swapped to `deliciousNesquik/fb-dump` before step 4.
   b. **NO archive, NO new repository** — this variant replaces the content IN the existing repo (the user explicitly prefers keeping the stars over a fresh repository; commit dates on main will be the cutover's).
3. **Preserve the Python history, then replace main (local, in order):**
   ```bash
   # from the deprecated clone — a branch that keeps the final Python state browsable:
   cd ~/Projects/firebird-dump-schema-deprecated
   git push https://github.com/deliciousNesquik/firebird-dump-schema.git 896c635:refs/heads/python-1x-legacy
   # the remote's v1.0.0–v1.2.2 tags already pin the tagged snapshots (v1.2.2 == 896c635,
   # whose ancestry is the entire Python history) and the old 1.x releases keep their downloads —
   # leave them in place.
   # then the hard replace, from the C# repo:
   cd ~/Projects/firebird-dump-schema
   git remote add origin https://github.com/deliciousNesquik/firebird-dump-schema.git
   git push -f origin main                       # the content replaces; stars stay
   git push origin v2.0.0                        # fires release.yml (first real proof)
   ```
   The push fires ci.yml (first real proof of the matrix) and the tag fires release.yml. Watch both runs; the post-push checklist is Task 43's step 5.
4. **Create the GitHub Release** — release.yml creates it from the tag with the 3 artifacts + `SHA256SUMS.txt`; verify at `https://github.com/deliciousNesquik/firebird-dump-schema/releases/tag/v2.0.0`: the notes match `docs/release/v2.0.0.md`, the zips download, the checksums verify. The old 1.x releases (v1.0.0–v1.2.2) remain on the releases page beside it.
5. **Local cleanup (ONLY after steps 2–4 verified):** copy anything worth keeping out of the deprecated clone first — `docs/superpowers/plans/*.md` are already copied by this task into `docs/history/plans/`; the `.superpowers/sdd/*/` task reports are working notes (the user decides: archive a zip somewhere or drop them); the untracked strays (`RELEASE-v*.md`, `ARTICLE-part*.html`, `repomix-output.xml`, the modified `.gitignore`) are the user's call, item by item. Then delete the clone: `rm -rf ~/Projects/firebird-dump-schema-deprecated`. Future parity runs re-clone the oracle from the preserved branch: `git clone -b python-1x-legacy https://github.com/deliciousNesquik/firebird-dump-schema.git` (amends R5's pointer — tools/parity/README.md says so).

**Steps:**
- [ ] **Step 1:** `Meta.Version` flip + the ADR-0002 amendment note + the AGENTS.md version mention; `dotnet test` green (no test pins the old string — verified at planning; if the suite surprises, the pinning test is updated in this commit, honestly); `dotnet publish -r osx-arm64` clean; `$BIN --version` → `fb-dump 2.0.0`. Commit `chore: version 2.0.0`. **Step 2:** the release notes, the runbook (verbatim shape above), the history move (`docs/history/plans/` + a README paragraph: what these are, that the C# ADRs supersede where ADR-0002 says so), AGENTS.md's knowledge-base pointer updated to the in-repo paths. Commit `docs: the release notes, the cutover runbook and the project history`. **Step 3:** end-to-end re-read of the runbook against the actual repo state (the tag command, the remote URL, the workflow files' names the post-push checklist references) — the runbook must need nothing the repo does not carry.

**Reviewer:** R1 is the review's headline (the ADR amendment's wording — "controller amendment, dated, supersedes the positioning consequence" — and nothing else in the ADR edits); the runbook's HARD CONSTRAINT is prominent and the parity README cross-references it; `docs/history/` carries no duplicate ADRs (they exist once, under `docs/adr/`); the runbook has no `gh`-dependent step without its web-UI alternative.

### Task 43: The Phase 5 exit gate — push-ready

**Files:**
- Create: `tools/parity/phase5-gate-2026-12-xx.txt` (the evidence: every command's output).
- Modify: `AGENTS.md` (the phase close: the parity/CI/release commands join the Commands section — `uv run --with pytest pytest tools/parity`, the gate recipe pointer; the carried-ledger bullets strike their closed items: the symlinked ancestor (Task 39), the Windows/FB3-4 placements (Task 38); the strict-decode seed gap restated as soak/future work with its unclosable-by-SQL reason).

**The recipe (outputs → the evidence file):**
```bash
# 1. the offline world is green, byte-exact, clean:
dotnet build                                                    # 0 warnings
dotnet test                                                     # the whole suite (1675 + this phase's)
dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true       # exit 0, zero fb-dump diagnostics
# 2. the differential harness, live (Task 37's recipe, re-run at the final commit):
python3 tools/parity/parity_check.py \
  --bin src/FbDump/bin/Release/net10.0/osx-arm64/publish/fb-dump \
  --report tools/parity/phase5-gate-2026-12-xx.txt; echo "exit $?"   # 0, "unexpected: 0"
# 3. the workflows parse, and every pin carries its dated comment:
python3 -c "import yaml; [yaml.safe_load(open(f'.github/workflows/{n}.yml')) for n in ('ci','release')]; print('yaml ok')"
# 4. the version agrees everywhere:
src/FbDump/bin/Release/net10.0/osx-arm64/publish/fb-dump --version   # fb-dump 2.0.0
test -f docs/release/v2.0.0.md && echo "notes present"
# 5. the post-push checklist (goes into the evidence file as text — these run AFTER the user's push,
#    in order, and are the definition of "the cutover worked"):
#    a. ci.yml's first run: green on all 3 OS (fail-fast: false means one red OS is visible, not hidden).
#    b. release.yml's run on v2.0.0: the release exists with fb-dump-2.0.0-{linux-x64,osx-arm64,win-x64}.zip
#       + SHA256SUMS.txt; the checksums verify locally after downloading.
#    c. win-x64: download, run `fb-dump.exe --version` on a Windows machine if one is at hand — the one
#       RID whose *execution* (not just publish) has no local proof; note the result in the evidence file.
#    d. the renamed repo redirects; the archived repo is read-only; the fresh repo's default branch is main.
#    e. a fresh clone of fb-dump-python answers `uv run fb-dump --version` → 1.2.2 (the oracle's afterlife, R5).
# 6. the sweep: grep -rn --exclude-dir=bin --exclude-dir=obj "not implemented" src tests tools  # → nothing
```

**Steps:**
- [ ] **Step 1:** run the recipe; any red stops the phase. **Step 2:** the evidence file (header: commit, date); AGENTS.md's phase close; the whole suite once more. **Step 3:** Commit `chore: the phase 5 gate — the repo is push-ready`. **Step 4:** report to the controller: the task list, the evidence pointer, and the single message the user needs — "run `docs/release/cutover.md` from step 1."

**Reviewer:** the evidence is the product's and the harness's own output; the post-push checklist is in the file (the gate can only *prepare* it — R2's honesty); AGENTS.md carries no struck ledger item whose task did not close it; `git status` clean after the final commit — the tree the user pushes is exactly this tree.

## Phase 5 exit criteria

- `dotnet build` 0 warnings; `dotnet test` green (the whole serial suite); `dotnet publish -r osx-arm64 -p:PublishAot=true` clean, zero fb-dump diagnostics.
- **The differential harness:** `python3 tools/parity/parity_check.py …` exits 0 on `livecheck` (and `livecheck_d1`) with the committed report showing `unexpected: 0`; the report's header names both tools' versions and commits; **at least one EXPECTED diff is classified** (the trigger-event-order row engages — the fixture's six real trigger pairs come out EXPECTED; the harness demonstrably compares, not rubber-stamps); **the bite proof is in the evidence**: with a deltas row disabled the same run exits 1 naming those diffs UNEXPECTED. An EXPECTED diff looks like `EXPECTED(trigger-event-order) [trigger LC_TRG_BI create-trigger] python: CREATE OR ALTER TRIGGER … FOR LC_PARENT ACTIVE … || csharp: CREATE OR ALTER TRIGGER LC_TRG_BI ACTIVE … ON LC_PARENT … — … (reason: …)`; anything else is `UNEXPECTED` and fails the run.
- **CI:** `.github/workflows/ci.yml` exists, YAML-valid, `fail-fast: false`, one job per OS (build → suite → AOT publish for that OS's RID → `--version` smoke), no Firebird, no `continue-on-error`, action pins dated. Every matrix command is proven locally (macOS) or in Docker (linux-x64); win-x64's proof is the first push (stated, not pretended).
- **Release:** `.github/workflows/release.yml` exists with the version gate, the notes-file requirement, per-RID zips + `SHA256SUMS.txt`, and `gh release create` under scoped `contents: write`; `docs/release/v2.0.0.md` present.
- **The public surface:** `README.md` (every claim source-checked), `LICENSE` (MIT), `Meta.Version = "2.0.0"` with the ADR-0002 amendment, `docs/history/` carrying the master + phase plans, `docs/release/cutover.md` carrying the binding runbook (HARD CONSTRAINT prominent).
- **Push-ready:** the final commit leaves `git status` clean; the user's next action is one step (`git remote add … && git push -u origin main --follow-tags` per the runbook); the post-push checklist exists in the gate evidence and the runbook.
- **Explicitly NOT in this phase:** the push, the rename/archive/recreate, the Release creation (the user's runbook steps); real-schema soak with meta-mcp cross-check (future work, noted in the README and the parity README); a Russian README (noted as future work).

## Live facts and the ledger, carried and placed

- **Symlinked-ancestor canonicalization** (Task 28 fix round) → **placed: Task 39** (the fix + the `/tmp`-alias test; AGENTS.md's bullet struck at Task 43). The parity harness does not pin it — the unit test does; the Phase 4 gate's in-place step stays the live proof.
- **Strict-decode seed gap** (phase2-live-facts, finding 6 — unclosable by SQL on 5.0.3) → **placed: soak/future work** (README limits pointer, parity README's "what the fixture cannot cover", AGENTS.md's restated line). No test pretends to cover it.
- **GoldensTests parser dedupe** → **placed: Task 37, rider** (one `GoldenTree.Parse`; byte behavior pinned unchanged).
- **`Events()` re-decode refactor** + **the provider AOT-annotation revisit** (FbDump.csproj's own "Revisit (Phase 5)" note) → **placed: Task 38, riders**.
- **Windows cwd-in-subdirectory live case; FB3/4 forms** → **placed: Task 38** (the matrix runs the filesystem-only writer tests on real Windows; the fakes carry FB3's no-FB4/5-columns shape — verified, extended if FB4's shape is missing). The Windows-live variant and the mount-point case stay documented local items — no test claims them.
- **Evidence-fidelity minors; ExitCode/AGENTS qualifiers** → closed in Phase 4, nothing owed; restated so this page retires the ledger clean.
- **The oracle, verified at planning (2026-12-02):** `uv run fb-dump --version` → `fb-dump 1.2.2` from the deprecated clone (uv project intact, `.venv` present); `categories.py`'s emission shapes read — the delta seeds in `deltas.toml` come from that reading (ADD CONSTRAINT always named, line 3914/3953; `POSITION {n or 0}`, line 352; event order from `_ddl_trigger_event`); the fixture DB (`livecheck`, port 30550) is the same one the C# goldens were pinned from; the private server was down at planning time — Task 37 starts it per `tools/live-check/README.md`, whose every command is the proven recipe.
