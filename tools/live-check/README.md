# Live-check: private Firebird server and the live catalog checks

The catalog reader is tested offline; this is where it meets a server. A private, user-level
Firebird 5.0.3 instance — nothing in `/Library` is written, port 3050 stays untouched, port
**30550** is used — two seed databases, and `live-check`, a console project that reads a database
with firebird-dump-schema's own `ResilientCatalog` and prints a count per collection.

## Root layout (from the Phase 0 setup script)

- Root: `<tmp>/opencode/spike-fb/root` — own `firebird.conf` (`RemotePort = 30550`, own
  `SecurityDatabase`, lock/temp dirs), own `databases.conf`, `security5.fdb`, `db/employee.fdb`
  (copied from the framework examples). `<tmp>` is the opencode temp directory
  (`/private/var/folders/…/T/opencode`), which macOS may clear.
- Binaries come from the system framework:
  `/Library/Frameworks/firebird.framework/Versions/A/Resources` (`bin/isql`, `bin/firebird`, …).
- Aliases in `databases.conf`:

  | Alias | File | Made by |
  | --- | --- | --- |
  | `employee` | `root/db/employee.fdb` | the setup script |
  | `spike_charset` | `<tmp>/opencode/spike-charset.fdb` | the Phase 0 charset spike (a WIN1251 database with a `★` in a comment) |
  | `livecheck` | `root/db/livecheck.fdb` | `seed.sql` |
  | `livecheck_d1` | `root/db/livecheck-dialect1.fdb` | `seed-dialect1.sql` |
  | `livecheck_xcheck` | `root/db/t24-crosscheck.fdb` | the cross-check (the script of the AOT binary, applied) |

## Recreate the root

The root lives in a temp directory that macOS clears out; the whole recipe reruns in about a
minute:

```bash
bash tools/live-check/setup-private-server.sh <tmp>/opencode/spike-fb/root
```

The script copies the engine's runtime pieces from the framework, appends the private-server
overrides and the aliases, initializes the security database (the two steps the copy-and-run
recipe misses — see firebird-restore-schema's `docs/adr/0000-phase-r0-spikes.md` for the
hard-won sequence), starts the server on 30550 and waits for the port. It does not seed the
databases — that is step 1 below. (It used to live in the temp directory itself; the second
wipe of 2026-12-15 moved it here.)

Files macOS may clean out of the root while it stands (they were all missing at the Task 24
session, and each absence had its own symptom): `firebird.conf` (the server exits silently without
it), `intl/fbintl.conf` ("CHARACTER SET WIN1251 is not installed" — the conf is what maps the
names onto libfbintl.dylib), `plugins.conf` ("External engine UDR not found" — the `Plugin = UDR`
registration lives in this one file, at the root, next to firebird.conf), `plugins/udr/`
(the UDR modules), `plugins/udr_engine.conf`. All of them come back with a straight copy from the
framework (`cp -R $FB/plugins/* root/plugins/`, `cp $FB/{plugins.conf,firebird.msg,fbtrace.conf}
root/`, `cp $FB/intl/fbintl.conf root/intl/`); firebird.conf is the framework's own plus these
overrides: `RemotePort = 30550`, `SecurityDatabase = $(this)/security5.fdb`, `DatabaseAccess =
Full`, `ExternalFileAccess = Full`, `ExternalFunctionAccess = Full`, `UdfAccess = Full`,
`TempDirectories = $(this)/tmp`. The server reads `databases.conf` and the plugins only at start:
restart it after touching any of them.

## Start / stop the server

```bash
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
ROOT=<tmp>/opencode/spike-fb/root

FIREBIRD=$ROOT $FB/bin/firebird -p 30550 &      # start; runs in the foreground
kill %1                                          # or: kill the pid recorded at start
```

`databases.conf` is read when the server starts: restart it after adding an alias.

**Always name the host and the port in a DSN** — `localhost/30550:livecheck`. A DSN without a host
(`livecheck`) is resolved by the embedded engine inside the framework's `isql`, which reads neither
the private `firebird.conf` nor its aliases: `CREATE DATABASE 'livecheck'` then creates a *file*
named `livecheck` in the current directory, server unseen.

DSNs from the client: `localhost/30550:employee`, `localhost/30550:livecheck`, or a direct path
`localhost/30550:/full/path/to/db.fdb`. SYSDBA/masterkey (the security DB was initialized by the
spike scripts; the system default).

## What runs where

```bash
cd <repo>
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources

# 1. the seed databases (each creates its database; run them again after a DROP DATABASE)
$FB/bin/isql -user SYSDBA -password masterkey -i tools/live-check/seed.sql
$FB/bin/isql -user SYSDBA -password masterkey -i tools/live-check/seed-dialect1.sql

# 2. the catalog reader against the seed, one "name count" line per collection
ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:livecheck' --user SYSDBA

# 3. the same counts by a second way — isql, queries written from the data dictionary — and the diff
#    (18 lines: one per collection, the array bounds, the database)
$FB/bin/isql -user SYSDBA -password masterkey -q 'localhost/30550:livecheck' -i tools/live-check/counts.sql | sed 's/ *$//' > counts.isql
ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:livecheck' --user SYSDBA \
  | grep -v '^fallback' | sed 's/ dialect [0-9]*//' > counts.reader
diff counts.isql counts.reader      # no output: the counts agree

# 4. every source the reader got, as files, to hash against another reader's
ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:livecheck' --user SYSDBA --sources <dir>
```

## The DDL engine's own outputs (Task 24)

Three flags write the DDL the engine makes of the snapshot, UTF-8 without a BOM, LF endings —
they are what the self-goldens (`tests/Fixtures/goldens/`) were pinned from, and what the isql
round-trip drives:

- `--script <file>` — the whole dump as one script whose statement order applies against an empty
  database (artifacts sorted by phase, the routine stubs on).
- `--artifacts <file>` — the same dump's artifacts one line each (`path`, `-`/`psql`, phase number,
  statement with line breaks escaped), to be diffed against the re-dump of what the script built.
- `--tree <file>` — the tree's files one after another, each with a `-- ===== path =====` line before
  it (the routine stubs off — a tree keeps one definition per routine).

### The isql round-trip (the Phase 3 exit gate)

```bash
T=<tmp>/opencode/spike-fb/t24; ROOT=<tmp>/opencode/spike-fb/root
ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:livecheck' --user SYSDBA \
  --script $T/dump1.sql --artifacts $T/dump1.artifacts --tree $T/dump1.tree

# The byte guard: what the engine writes today is what the committed goldens keep. Diff them BEFORE
# regenerating tests/Fixtures/goldens/ — a difference is a reviewed change, and its summary goes
# into the report of whatever changed the dump:
diff tests/Fixtures/goldens/livecheck.script.sql $T/dump1.sql    # no output: byte-identical
diff tests/Fixtures/goldens/livecheck.tree.txt  $T/dump1.tree    # no output: byte-identical

# When a diff is a reviewed change and the review sanctioned the bytes, the goldens are regenerated
# from the very dump that was diffed — never from another run:
#   cp $T/dump1.sql  tests/Fixtures/goldens/livecheck.script.sql
#   cp $T/dump1.tree tests/Fixtures/goldens/livecheck.tree.txt

# a fresh empty database, the script applied. The target is removed first — CREATE DATABASE refuses
# an existing file — and -ch UTF8 or the Cyrillic comments go in as '?'
rm -f "$ROOT/db/t24-roundtrip.fdb"
printf "CREATE DATABASE 'localhost/30550:%s' USER SYSDBA PASSWORD 'masterkey' DEFAULT CHARACTER SET UTF8;\nquit;\n" \
  "$ROOT/db/t24-roundtrip.fdb" > $T/create-fresh.sql
$FB/bin/isql -b -user SYSDBA -password masterkey -q -i $T/create-fresh.sql
$FB/bin/isql -b -user SYSDBA -password masterkey -ch UTF8 "localhost/30550:$ROOT/db/t24-roundtrip.fdb" \
  -i $T/dump1.sql > $T/apply.log 2>&1; echo "apply exit: $?"     # -b: exit 0 says every statement applied
grep -c SQLSTATE $T/apply.log                                    # the fallback check on the log: 0

ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- "localhost/30550:$ROOT/db/t24-roundtrip.fdb" --user SYSDBA \
  --artifacts $T/dump2.artifacts --script $T/dump2.sql
diff $T/dump1.artifacts $T/dump2.artifacts      # no output: the artifact lists are equal
diff $T/dump1.sql $T/dump2.sql                  # no output: so are the scripts
# (No --tree for the re-dump: the tree is a pure function of the same records the artifacts are,
# so the artifact lists' equality carries the tree's with it.)
```

At the last run (Task 24 fix round): apply exit 0, **0 SQLSTATE lines** (`-b` on, so the exit code
carries it; the log grep stays as the fallback); artifact lists byte-for-byte equal; scripts equal;
`dump1.sql` and `dump1.tree` byte-identical to the committed goldens, whose previous regeneration's
diff was the altered-default gate case — `ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION
PXW_CYRL` gained, the seed's `LC_WIN_TABLE` (a WIN1251 column with no COLLATE) and its comment
gained, and `LC_DOM_WIN`'s `COLLATE PXW_CYRL` dropped, the declared collation being the altered
default's own name. The one defect the gate had caught lives in the canonical format now: a
constraint the declaration left unnamed carries the engine's `INTEG_<n>`, which a fresh database's
own generated rows (a NOT NULL column's among them) take first — so those constraints are written
without a name (`ALTER TABLE T ADD PRIMARY KEY (ID)`), and only a declared name is written after
`ADD CONSTRAINT`.

Of the seed's six S0 gaps five are pinned in the goldens (`GoldensTests`); the sixth — the
strict-decode fallback's live repro — is intentionally not closable by SQL on 5.0.3 and is carried
(see phase2-live-facts.md, finding 6).

### The cross-check (the dump's catalog, compared in the engine)

The round-trip's diffs prove the script re-dumps equal; the cross-check proves the *database* it
built keeps the same texts in its catalog rows. The script is produced by the NativeAOT binary
(`dotnet publish tools/live-check -r osx-arm64 -p:PublishAot=true` — the same output as `dotnet
run`'s, byte for byte, `cmp` says so), applied to a fresh database (the recipe above with the
`livecheck_xcheck` alias in the target's place), and then `cross-check.sql` — run from isql attached
to the seed — compares every PSQL source the dump re-stores through `EXECUTE STATEMENT` on an
external data source, 8000 characters at a time, the same engine reading both sides:

```bash
# the script: the AOT binary's dump of the seed (byte-equal to the dotnet-run one)
ISC_PASSWORD=masterkey tools/live-check/bin/Release/net10.0/osx-arm64/publish/live-check \
  'localhost/30550:livecheck' --user SYSDBA --script $T/crosscheck.sql --artifacts $T/crosscheck.artifacts
cmp $T/crosscheck.sql $T/dump1.sql                   # no output: byte-identical

# applied to a fresh database (rm -f first, -b on; the alias lives in the root's databases.conf)
rm -f "$ROOT/db/t24-crosscheck.fdb"
printf "CREATE DATABASE 'localhost/30550:%s' USER SYSDBA PASSWORD 'masterkey' DEFAULT CHARACTER SET UTF8;\nquit;\n" \
  "$ROOT/db/t24-crosscheck.fdb" > $T/create-xcheck.sql
$FB/bin/isql -b -user SYSDBA -password masterkey -q -i $T/create-xcheck.sql
$FB/bin/isql -b -user SYSDBA -password masterkey -ch UTF8 'localhost/30550:livecheck_xcheck' \
  -i $T/crosscheck.sql > $T/xapply.log 2>&1; echo "apply exit: $?"     # and grep -c SQLSTATE $T/xapply.log

# the comparison, from isql attached to the seed; the output is the committed evidence file
$FB/bin/isql -b -user SYSDBA -password masterkey -ch UTF8 'localhost/30550:livecheck' \
  -i tools/live-check/cross-check.sql | sed 's/[[:space:]]*$//' > tools/live-check/cross-check-2026-12-01.txt
```

At the last run (2026-12-01, HEAD 1aacc0b's engine): **36 rows compared — 27 byte-identical, 6
`both null`, 3 DIFF**. The `both null` rows are the sources nobody stores: the three external-engine
routines (LC_FN_UDR, LC_PROC_UDR, LC_TRG_UDR) and the three legacy UDFs. The DIFFs are exactly the
predicted three — the one-line database triggers, whose `AS BEGIN END` re-stores as `AS\nBEGIN END`,
the AS and the body on their own lines (same length, 12 characters: the space became the line feed;
the chunk comparison is what sees it). The prior run's framing counts the PSQL sources and the
database description without the legacy UDFs and the package texts — 26 rows, 23 of them equal (20
byte-identical + 3 `both null`) and the same 3 layout-only diffs. Everything else — the 323 389-byte
LC_PROC_LONG among it, the Cyrillic-and-emoji database comment — re-stores byte-for-byte.

### The product (Phase 4)

The NativeAOT binary against the live fixture — the Phase 4 exit gate. The committed evidence of
the last run: `phase4-gate-2026-12-02.txt` (the file's own header names the commit under test).
The private server runs per this README; no re-seed — the gate re-proves the seed database's
bytes at step 1, so a missing `livecheck.fdb` is re-seeded only from `seed.sql` and step 1
becomes the proof the re-seed reproduces the goldens.

```bash
T=<tmp>/opencode/spike-fb/t34; ROOT=<tmp>/opencode/spike-fb/root
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
export ISC_PASSWORD=masterkey; DSN='localhost/30550:livecheck'
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true          # exit 0, no diagnostic line
BIN=$PWD/src/FirebirdDumpSchema/bin/Release/net10.0/osx-arm64/publish/fb-dump
# 1. the script = the committed golden, bytes
$BIN -d $DSN -u SYSDBA -q > $T/script.sql 2> $T/script.err; echo "exit $?"; wc -c $T/script.err   # 0; 0 bytes — under -q that proves no ERROR, not no warning (warnings are Normal-level); the no-skip proof is the exit 0 itself (a skip exits 3)
cmp $T/script.sql tests/Fixtures/goldens/livecheck.script.sql        # no output
# 2. the tree = the committed tree golden's files (+ the manifest)
rm -rf $T/tree $T/golden; mkdir -p $T/golden
# the committed tree golden split into its files (the one blank line the join puts before a
# header is dropped; mkdir only for a path with a directory part — DATABASE.sql sits at the root)
awk -v d="$T/golden" '
  function flush() { if (h) { print held > f; h = 0 } }
  /^-- ===== / { if (h && held != "") print held > f; h = 0; p = substr($0, 10, length($0) - 15); f = d "/" p
                 dir = p; if (sub(/\/[^\/]*$/, "", dir)) system("mkdir -p " d "/" dir); next }
  { flush(); held = $0; h = 1 }
  END { flush() }' tests/Fixtures/goldens/livecheck.tree.txt
$BIN -d $DSN -u SYSDBA -q -o $T/tree; echo "exit $?"                # 0
diff -r $T/tree $T/golden                                            # only "Only in $T/tree: .fb-dump.toml"
cmp $T/tree/.fb-dump.toml <($BIN --print-layout)                     # no output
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
# the AGENTS.md sweep: no "not implemented" in the sources — bin/obj are build output, not sources;
#   the code-only form is the sweep — the literal form's hits are the recipes' own quotations of it
grep -rn --exclude-dir=bin --exclude-dir=obj --include=*.cs --include=*.py "not implemented" src tests tools; echo "grep exit: $?"   # 1
```

At the last run (2026-12-02, HEAD 624442c's product): every step at its expected line — the
script and all 75 tree files byte-identical to the committed goldens (338 513 bytes of script,
0 bytes of stderr), the manifest `--print-layout`'s bytes, the two trees equal, the swap and the
in-place rebuild silent on disk, the exit codes 1/0/1/3 live with the refused targets intact,
both round-trip modes applying with exit 0 and 0 SQLSTATE lines to re-dumps equal to the golden,
and the fallback charset writing its tree with the two `[WARNING]` collection lines (tables,
triggers). The fixture's residual is the DDL-trigger shape, and it is harmless: the plain apply
fires the same 76 ON-TRANSACTION-START events the user doc describes and still dumps equal.

Reading the evidence: step 1's `-q` stderr proves no ERROR, not no warning — warnings and Info are
Normal-level and `-q` hides them, so the no-skip proof is the exit 0 itself (a skipped object exits
3) — and the AGENTS.md sweep's grep carries `--exclude-dir=bin --exclude-dir=obj` to stay
source-only (the recorded run ran without them and found nothing anyway). The recorded outputs
stand as observed.


`live-check` takes what fb-dump takes — `--user`, `--role`, `--charset`, `--fallback-charset`,
`--isolation`; the password from `ISC_PASSWORD` only — and three probes: `--types` (the .NET type and
the provider's type name of every column of every query of `Queries`), `--dump` (every record),
`--sources` (every PSQL source and view text as its own UTF-8 file).

At the last run (the Phase 2 closing fix wave): **18 count lines identical on both ways** — the 17 of
Task 17 and `array_bounds`, one per dimension of every array the dump writes — 27 sources
byte-for-byte equal to the same blobs read through the Python `firebird-driver`, every collection read
as SYSDBA and as three ordinary users (one with a role), `database 1 dialect 1` on the dialect-1
database. The seed has, since that wave, two array domains (`INTEGER [1:3, 0:4]`, `VARCHAR(10) [10]`),
a table with three array columns — two through a domain, one declared in line — a view over one, and
two packages declared `SQL SECURITY DEFINER` and `INVOKER` next to the one that declared nothing.

### The charset fallback, live

The server transliterates metadata text itself: a UTF8 client reads a correctly labelled WIN1251
database (the Phase 0 `spike_charset`) without any fallback. What it cannot do is fit a character
the client's character set lacks — the `★` — and then it fails the whole query:

```bash
ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:spike_charset' --user SYSDBA \
  --charset WIN1251 --fallback-charset UTF8
# [WARNING] collection "tables" could not be read on the primary connection (WIN1251): Cannot transliterate
# character between character sets; it is re-read through the fallback connection (UTF8)
# ... the same for "triggers" ... fallback 2
```

Without `--fallback-charset` the primary's `FbException` is let out. The other trigger — text that
is not text in the connection's character set — needs metadata bytes no modern engine writes (see
"Metadata text" below); its live proof is Phase 3's fixture database.

### isql, learned the hard way

- It goes on past an error: a seed is judged by its output having no `SQLSTATE` line.
- `SET AUTODDL` does not commit DDL made inside an `EXECUTE BLOCK` (an `EXECUTE STATEMENT` with a
  `CREATE PROCEDURE`): what follows in the script commits it — unless a `CONNECT` comes first, and
  then isql rolls it back with `Rolling back work.` Commit explicitly before switching connections.
- Appending to a BLOB in a loop rewrites the whole BLOB every time: 1500 single-line appends made the
  database file 228 MB. Build a chunk as a string once and append that a few times.
- A `VARCHAR(n)` is n characters: the longest one of a UTF8 database is `VARCHAR(8191)` (32765 bytes,
  four each); `VARCHAR(32000)` is "Implementation limit exceeded".
- There is no `ROWNUM` (`ROW_NUMBER() OVER (…)` instead), no `RTRIM` (`TRIM`), no `SET FEEDBACK`.

## What Firebird 5.0.3 refused, and what it stores

From running the seeds; the seed files say so where it matters.

- No expression index without `COMPUTED BY (expr)` after the table name — not inside the column
  list — and an expression index has no rows in `RDB$INDEX_SEGMENTS`.
- `NOT NULL` precedes `COLLATE` in a column definition; no per-column sort order in an index, no
  collation in its column list; it is `CREATE UNIQUE DESCENDING INDEX`, not the other way round.
- A view has no `SQL SECURITY` clause in 5.0 (a table, a procedure, a function, a trigger and a
  package do); a `WITH CHECK OPTION` view needs a `WHERE`.
- A parameter's default may be written `= value`, a column's or a domain's may not — in dialect 1 as
  well; the `= 1` of an old database's `RDB$DEFAULT_SOURCE` was written by an older engine.
- A parameter with a default comes last; no exception numbers; no computed domains; no per-argument
  `COMMENT ON FUNCTION … ARGUMENT`; no `COMMENT ON PACKAGE BODY`.
- `GRANT USAGE` is for sequences and exceptions only (a domain takes `GRANT CREATE DOMAIN`); DDL
  privileges are a verb list and one object type (`GRANT CREATE, ALTER ANY TABLE TO u`); the
  database's are `GRANT ALTER, DROP DATABASE TO u`; a user creates nothing until granted.
- A legacy UDF needs no module at declaration (it is loaded at the first call); an external-engine
  (UDR) routine needs its module *at declaration* — the engine opens it to check the routine. The
  framework ships `udf_compat` and `udrcpp_example` under `plugins/udr/`; the seed uses both.
- A column on a NOT NULL domain has `RDB$NULL_FLAG` NULL: the NOT NULL is the domain's.
- An array can be a domain's and a column's — through a domain, or declared in line as `INTEGER[1:2]`,
  which makes a record of the engine's in `RDB$FIELDS` with bounds of its own — but not a procedure
  parameter's or a function argument's: "Usage of domain or TYPE OF COLUMN of array type in PSQL" is
  refused, for a domain and for `TYPE OF` alike. `RDB$FIELD_DIMENSIONS.RDB$DIMENSION` counts from 0;
  `[10]` means `[1:10]`.
- `SQL SECURITY` on a package is the header's clause: `CREATE PACKAGE name SQL SECURITY DEFINER AS …`;
  the body takes none ("Token unknown"), and `RDB$PACKAGES.RDB$SQL_SECURITY` keeps what the header
  declared — TRUE, FALSE, or NULL for none.
- `RDB$CONDITION_SOURCE` of a partial index is the whole `WHERE …` clause.
- `RDB$TRIGGER_SOURCE` begins with its own `AS`.

**Metadata text** — `RDB$DESCRIPTION`, the sources, the names — is character set 4 (UTF8) in every
database, whatever the database's own character set: the server converts from the client's character
set on write and to it on read. A `NONE` client's non-ASCII character becomes `?`. Single-byte bytes
inside a UTF8-labelled metadata blob can only come from an engine that did not convert — the
`--fallback-charset` case.

## Credentials note

The security DB was initialized by the spike scripts; SYSDBA/masterkey was the Phase 0 credential
(same as the system default). The seeds' users (`LC_USER1`…`LC_USER3`) are throwaway, made in the
private server's security database by the seeds themselves.
