# tools/parity — the differential parity harness

Runs the Python 1.x oracle and the C# 2.0 product against the same fixture
databases (`livecheck`, `livecheck_d1`), splits both dumps with one statement
splitter, classifies the statements into kinds, and accounts for every raw
pair the trees hold: a difference is either EXPECTED by a cited `deltas.toml`
row, FOLDED by a cited `normalize()` rule, or UNEXPECTED with a non-zero
exit.

The core is landed and the fixture has passed it: the live differential run of
2026-12-02 is committed as `parity-2026-12-02.txt` — 75 objects per side on
`livecheck` (9 on `livecheck_d1`), the file sets equal, 31 EXPECTED diffs, zero
UNEXPECTED, exit 0 — with the bite proofs that show the machinery failing when a
load-bearing row is removed.

Run the harness tests from the repo root (stdlib + pytest only; the oracle is
never imported — `fb_dump` runs as a subprocess):

```bash
uv run --with pytest pytest tools/parity
```

## The fixture databases and the private server

Everything runs against the private, user-level Firebird 5.0.3 server of
`tools/live-check` (see that README for the full story): port **30550**, root
`<tmp>/opencode/spike-fb/root`, DSNs `localhost/30550:livecheck` and
`localhost/30550:livecheck_d1`, SYSDBA/masterkey. Nothing in `/Library` is
written; port 3050 stays untouched.

```bash
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
ROOT=<tmp>/opencode/spike-fb/root
FIREBIRD=$ROOT $FB/bin/firebird -p 30550 &      # start; reads databases.conf at start
kill <pid>                                       # stop
```

The seeds exist (`root/db/livecheck.fdb`, `root/db/livecheck-dialect1.fdb`, made
by `tools/live-check/seed.sql` and `seed-dialect1.sql`) and are **not** re-seeded
for a parity run — the C# precheck below is the proof the bytes still match. If
the temp root was cleared by macOS, rebuild it per the live-check README and
re-seed; the precheck then proves the re-seed reproduces the goldens. Always
name host and port in a DSN (`localhost/30550:livecheck`, never bare `livecheck`).

## The run

Sequencing matters: the AOT binary is published first and the precheck runs
before anything else — the evidence must be the published binary's, not
`dotnet run`'s. This is the harness slice of the Phase 5 exit gate; the gate's
other steps — build → suite → yaml → version → notes → sweep — are recorded as
run in the evidence file's run record, `tools/parity/phase5-gate-2026-12-03.txt`.

```bash
export ISC_PASSWORD=masterkey
T=<tmp>/opencode/spike-fb/t<nn>

dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true   # exit 0, no diagnostic line
BIN=$PWD/src/FirebirdDumpSchema/bin/Release/net10.0/osx-arm64/publish/fb-dump

# 1. the C# side is the committed golden first (the gate's own proof, reused as the precheck):
$BIN -d localhost/30550:livecheck -u SYSDBA -q | cmp - tests/Fixtures/goldens/livecheck.script.sql

# 2. the differential run, both cases:
python3 tools/parity/parity_check.py --bin $BIN \
  --report tools/parity/parity-<date>.txt; echo "exit $?"      # 0
#    (the harness runs, per case: `uv run fb-dump -d <dsn> -u SYSDBA --layout numbered
#     -o <tmp>/parity-<rand>/<case>/py` from --oracle, and `$BIN … -o <tmp>/parity-<rand>/<case>/cs`
#     here; both trees parsed, compared. Password: ISC_PASSWORD env only — both tools
#     read it themselves.)

# 3. the oracle answers for itself (its version line, its tree's file count vs the C# count):
(cd ../firebird-dump-schema-deprecated && uv run fb-dump --version)
```

Flags of `parity_check.py` (all defaulted — the runbook command stays short):
`--bin PATH` (the 2.0 binary), `--oracle DIR` (the 1.x uv project; default
`../firebird-dump-schema-deprecated`), `--deltas FILE` (default this directory's
`deltas.toml`), `--dsn-livecheck`, `--dsn-d1`, `--skip-d1` (one case only),
`--user`, `--report FILE` (default stdout).

## Reading a report

The header names the facts of the run: the date, the C# commit under test, the
binary and its `--version`, the oracle clone and its HEAD and `fb-dump
--version`, and whether the C# worktree was dirty when the facts were gathered
(a run whose own growth — rows, folds, the report file — is uncommitted says
`dirty`; the bites below always do).

Per case: the object counts on both sides, the file-set diff (`files only in
…`), then one line per difference:

- `EXPECTED(row-id) [category NAME kind] python: … || csharp: … — reason` — the
  pair's spellings differ and the named `deltas.toml` row excuses the pair. The
  reason is that row's citation: the document that decides the difference. A row
  excuses a PAIR — both sides' statements exist, spelled differently — never an
  absence.
- `FOLDED(<fold-ids>) [category NAME kind] python: … || csharp: …` — a pair whose
  spellings are equal only because `normalize()`'s live-run folds carried them to
  one parity spelling. The line shows the fold-free spellings (they differ — the
  full spellings are equal) and names the folds that fired, each cited at its
  regex in `parity_check.py`'s fold table. A FOLDED pair never fails a run; it
  stands in the report so a fold makes no pair equal without a trace.
- `UNEXPECTED [category NAME kind] …` — a difference no row excuses: a kind on
  one side only, a count mismatch, or a spelling pair no row pins. **Every
  UNEXPECTED stops the run** (exit 1, the case and diffs on stderr) and stops
  the task: it is either a documented canonical delta — add its cited
  `deltas.toml` row, a reviewed change (R4) — or a real gap, fixed in the
  product or in the harness's understanding. It is never excused silently.

The last line is `unexpected: N`; the exit code is 0 only when every case ran
both tools (exit 0 each), both file sets are equal and N is 0. A tool exiting 3
(a partial dump) makes the case not comparable — a partial tree is never diffed.

The spelling-level differences that sit **inside** one statement (an array
dimension's bounds, a BLOB's defaulted clauses, a routine signature's padding)
cannot ride rows — the differ pairs whole statements — so they are
`normalize()`'s folds instead: symmetric, string-literal-guarded rewrites that
carry both tools' spellings to one parity spelling. Every fold cites its sources
at the regex in `parity_check.py`, is pinned by tests in
`tests/test_split_classify.py`, and was grown from an observed live pair — and
every pair a fold makes equal is reported as a `FOLDED` line (the ids above),
so the report accounts for fold-equal pairs the way it accounts for rows'. The
rows' own rules: anchored `^…$` patterns on the normalized spellings, a literal
frozen kind, every capture group agreeing on both sides, and a `reason` naming
an existing document — the loader refuses anything else (R4).

## The bite proof

A harness that cannot fail proves nothing. The committed evidence carries both
flips, run live against the fixture: remove one row from `deltas.toml` (the
grown table is saved aside first and restored from the copy — byte-identical,
`cmp`), rerun to a scratch report, expect exit 1 with exactly that row's pairs
named UNEXPECTED and the other rows' pairs still EXPECTED, restore, rerun,
expect 0.

- Without `trigger-event-order`: the five create-trigger pairs (LC_TRG_AU, BI,
  INACTIVE, UIOU, VIEW) go UNEXPECTED, exit 1. The sixth differing DML-trigger
  pair, LC_TRG_UDR, stays EXPECTED — its pair sits in the stub-external bucket
  and rides `trigger-external-stub`, a row of its own kind.
- Without `trigger-sql-security`: exactly LC_TRG_AIOUD goes UNEXPECTED, exit 1.

## The oracle's location, and its afterlife

The harness takes `--oracle DIR` (default `../firebird-dump-schema-deprecated`,
the uv project that provides `fb-dump` 1.x). **After the cutover (the release
runbook, `docs/release/cutover.md`) that clone is deleted** — parity runs then
re-clone the oracle first, from the branch that preserves the Python history:

```bash
git clone -b python-1x-legacy https://github.com/deliciousNesquik/firebird-dump-schema.git
python3 tools/parity/parity_check.py --oracle <path-to-the-clone> …
```

Nothing else changes: the oracle is invoked as `uv run fb-dump …` from its
clone, and its version line answers for itself in every report header.

## What the fixture cannot cover

The two seed databases pin what SQL on Firebird 5.0.3 can express; three known
shapes are outside it and stay soak/future work:

- **The strict-decode fallback's live repro** — metadata bytes that are not text
  in the connection's character set. No modern engine writes them; the one seed
  gap no SQL on 5.0.3 can produce (tools/live-check/phase2-live-facts.md,
  finding 6). Its live proof requires an older-engine or binary-written
  database — soak/future work, not this server or any seed of it.
- **Package-body staleness** — a package whose header was altered after its body
  was written (`RDB$VALID_BODY_FLAG` false): 2.0 dumps it as stored with a
  warning. The fixture carries no stale-body package, so the harness never sees
  the pair; a seed that alters a header after its body would close it.
- **Unknown-grantee privilege rows** — grants whose grantee or grantor is a
  system object neither tool dumps (the binary logs them: "Privileges on N
  object(s) not in the dump (system objects) were not written"). Both tools skip
  them alike, so a difference there cannot surface; a fixture with dumpable
  system-adjacent grantees would.

And by construction: the fixture is one database pair at one dialect pair.
Shapes it cannot carry surface UNEXPECTED on first sight, per the design: the
harness refuses what it cannot vouch for, and the reviewed row (or fold) is
written from what the next run actually showed. Probed live against the
private server: a WIN1251-default database with a collated WIN1251 column is
loud — 1.x spells `CHARACTER SET WIN1251` with the collation, 2.0 omits the
database default's clause, and the fold only folds the UTF8 default — and an
identity with a compound `(START WITH … INCREMENT BY …)` would be too. A NO
PAD collation, by contrast, passes silently — both tools spell `NO PAD` when
the catalog's bit 0 is clear: the correct-behavior case, not a delta.
