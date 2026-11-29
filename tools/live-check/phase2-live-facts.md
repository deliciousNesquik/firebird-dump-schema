# Task 17 report — live validation of the catalog reader

**Status: DONE_WITH_CONCERNS** — every collection reads against the live Firebird 5.0.3 server, the
counts agree with an independent path on all 17 lines, 27 sources are byte-for-byte equal to a third
path; reality revealed **one product bug** (legacy UDF arguments), fixed with two tests. The concerns
are about what only an older engine can show (Firebird 3/4 forms; mislabelled legacy bytes).

| Commit | Subject |
| --- | --- |
| `92db8ea` | fix: a legacy UDF's argument is typed by its own columns |
| `74f8239` | test: seed databases for the live catalog checks |
| `5dd8f97` | test: live-check runs the catalog reader against a server |
| `9b1a846` | chore: resilient catalog doc fixes |

Base `78e06bd`. Tree clean. **Build 0 warnings; suite 1057/1057** (1055 + 2); AOT publish exit 0
with zero diagnostics — the house-rule one and one with the catalog code temporarily rooted from
`Program.Main` (root reverted, not committed).

## 1. Server lifecycle

| Step | Evidence |
| --- | --- |
| Start | `FIREBIRD=$ROOT $FB/bin/firebird -p 30550 &` → `lsof … firebird … TCP *:30550 (LISTEN)`, pid 67239 |
| Version | isql `show version`: `Firebird/Darwin/ARM64 (remote server), version "UA-V5.0.3.1683 Firebird 5.0/tcp"`, `on disk structure version 13.1` |
| Restart ×3 | after adding the `livecheck` and `livecheck_d1` aliases (`databases.conf` is read at start) and correcting the stale `spike_charset` one (pids 67326, 69577, 70848) |
| Final check | all four aliases attach (`employee`, `spike_charset`, `livecheck`, `livecheck_d1`); `live-check` reads `spike_charset` by its alias |
| Stop | `kill $(cat root/server.pid)` → `pgrep` empty, nothing listening on 30550; pid file removed |

The root survived macOS (no re-run of the setup script needed). Two aliases were **added** to the
private root's `databases.conf` and one **corrected**: `spike_charset` pointed at
`spike-fb/spike-charset.fdb`, one directory too deep — the README's DSN had never worked (the Phase 0
spike must have used a full path). The root is in place with `db/livecheck.fdb` (10.4 MB — the long
source) and `db/livecheck-dialect1.fdb` (1.9 MB) for Phase 3.

One trap recorded in the README: a DSN **without a host** (`livecheck`) is resolved by the *embedded*
engine inside the framework's `isql` — it created a literal file `root/livecheck` and the server
never saw it (removed; inside our root). Always `localhost/30550:…`.

## 2. Seeds — `tools/live-check/seed.sql`, `seed-dialect1.sql`, `counts.sql`

`seed.sql` creates `livecheck` (UTF8) and runs with **zero `SQLSTATE` lines** from scratch. Users
`LC_USER1..3` (security DB; `CREATE OR ALTER USER`, so it is re-runnable), then:

| Kind | What is in it |
| --- | --- |
| roles | 3 user roles, one owned by `LC_USER2`; `RDB$ADMIN` is the engine's |
| collation | `LC_COLL FOR UTF8 FROM UNICODE_CI CASE INSENSITIVE ACCENT INSENSITIVE` |
| sequences | `START WITH 10 INCREMENT BY 5`; default; legacy `CREATE GENERATOR`; one owned by `LC_USER2` |
| exceptions | 2 (one with `@1`/`@2` slots) |
| domains | INTEGER DEFAULT NOT NULL CHECK; DECIMAL(12,2); VARCHAR COLLATE; NOT NULL; CHECK; `CHARACTER SET WIN1251 COLLATE PXW_CYRL` |
| tables | `LC_PARENT` (identity BY DEFAULT `START WITH 100 INCREMENT BY 2`, PK, 3 UNIQUE, CHECK, `COMPUTED BY`, `GENERATED ALWAYS AS`, text and binary BLOB, BOOLEAN, INT128, DECFLOAT, time-zone types, `"MiXeD Case"`, `"Ünïcødé"`, a WIN1251 column), `LC_IDENT_ALWAYS` (identity ALWAYS; a column default over a domain default), `LC_CHILD` (2 FKs: single with `ON DELETE CASCADE`, composite with `ON UPDATE CASCADE`; a column-level CHECK; a NOT NULL domain's column), two GTTs (`PRESERVE`/`DELETE ROWS`), `LC_PLAIN` (`SQL SECURITY DEFINER`), `LC_UDR_TABLE`, `LC_EXT` (`EXTERNAL` file), `LC_USER2_TABLE` |
| indices | 7 non-constraint: plain (made `INACTIVE`), `UNIQUE DESCENDING`, composite, expression (`COMPUTED BY (UPPER(NAME))`), expression + partial, partial (`WHERE AMOUNT > 100`), one on a GTT |
| views | plain; one with a column list and `WITH CHECK OPTION` |
| procedures | selectable with 7 inputs (`DEFAULT`, `= 3`, `TYPE OF domain`, `TYPE OF COLUMN`, `NOT NULL`) and 3 outputs, `SQL SECURITY INVOKER`; executable; `SQL SECURITY DEFINER`; a UDR one (`udrcpp_example!gen_rows`, no body); `LC_PROC_LONG` — **323,389 bytes** of source, built by an `EXECUTE BLOCK` so the filler is not in the file; `LC_USER2_PROC` |
| functions | `DETERMINISTIC` with a default; `SQL SECURITY INVOKER` with `TYPE OF` and NOT NULL argument and return; one on a domain; a UDR one (`udf_compat!UC_frac`); 3 **legacy UDFs** (`ib_udf`: INTEGER BY VALUE, `CSTRING(255) … FREE_IT`) |
| packages | one with header + body; one header-only (`RDB$VALID_BODY_FLAG` NULL) |
| triggers | BEFORE INSERT (position 0), AFTER UPDATE (position 1), BEFORE UPDATE OR INSERT, AFTER INSERT OR UPDATE OR DELETE (`SQL SECURITY INVOKER`), INACTIVE BEFORE DELETE, a UDR one, `ON CONNECT`/`ON DISCONNECT`/`ON TRANSACTION START`, `AFTER CREATE TABLE OR ALTER TABLE`, `BEFORE ANY DDL STATEMENT` |
| privileges | 118 rows on `LC_` objects: column-level `UPDATE (NAME, NOTE)`, `REFERENCES (ID)`, `ALL … WITH GRANT OPTION`, PUBLIC, grantees that are a VIEW, a TRIGGER, a PROCEDURE, a FUNCTION, a PACKAGE; role memberships, one `WITH ADMIN OPTION`, role in role, `GRANT DEFAULT`; DDL privileges (`CREATE TABLE`, `CREATE VIEW`, `CREATE, ALTER ANY TABLE`, `DROP ANY SEQUENCE`); `GRANT ALTER, DROP DATABASE`; an owner `≠ SYSDBA` granting; `GRANTED BY LC_USER2` written by SYSDBA |
| comments | on everything `COMMENT ON` accepts in 5.0, incl. `CHARACTER SET`, parameters, a view's column, the database (Cyrillic + emoji) |

`seed-dialect1.sql` makes `livecheck_d1` in **dialect 1** (charset NONE): a default of every kind,
`DATE` and `NUMERIC(10,2)` columns, a procedure parameter with `= 3`. Zero `SQLSTATE` lines.

`counts.sql` is the cross-check: the same 17 `name count` lines from isql, written from the data
dictionary with **other** predicates (`x IS NULL OR x = 0`, `NOT EXISTS`, `TRIM`) and other joins.

### What Firebird 5.0.3 refused (left out, noted at the statement)

No expression index inside a column list (`(expr)`, `(COMPUTED BY …)`, `(LOWER(x))`, `A + B` — all
"Token unknown"); no `SQL SECURITY` on a view (the 5.0 LangRef's `CREATE VIEW` has none — a table,
procedure, function, trigger and package do); no `=` default on a column or a domain **even in
dialect 1** ("Token unknown - =") — a parameter's is accepted; no exception number; no computed
domain; no `COMMENT ON FUNCTION … ARGUMENT`; no `COMMENT ON PACKAGE BODY`; `USAGE` on sequences and
exceptions only (a domain takes `GRANT CREATE DOMAIN`); DDL privileges as a verb list and one object
type; `NOT NULL` before `COLLATE`; no per-column sort order or collation in an index; a `WITH CHECK
OPTION` view needs a `WHERE`; parameter defaults last; a UDR routine needs its module **at
declaration** (`dlopen` in `CREATE … EXTERNAL NAME`); a user creates nothing until granted the DDL
privilege. The LangRef 5.0 (`firebirdsql.org`) settled each; web search was unavailable (402).

### isql, learned the hard way (in the README)

- `SET AUTODDL` does **not** commit DDL made inside an `EXECUTE BLOCK`; a following `CONNECT` rolls
  it back (`Rolling back work.`) while the `COMMENT ON`s around it persist. `COMMIT;` before every
  `CONNECT` switch. Found because `LC_PROC_LONG` vanished without one error line.
- Appending to a BLOB in a loop rewrites it every time: 1500 line appends made the file **228 MB**.
  A `VARCHAR(8191)` chunk built once and appended 40 times: 10 MB.
- `VARCHAR(32000)` in a UTF8 database is "Implementation limit exceeded" (32765 *bytes*).
- No `ROWNUM`, no `RTRIM`, no `SET FEEDBACK`; isql goes on past errors.

## 3. Live counts and the cross-check

`ISC_PASSWORD=masterkey dotnet run --project tools/live-check -- 'localhost/30550:livecheck' --user SYSDBA`
→ exit 0, nothing on stderr, on the database re-seeded from scratch:

```
fallback 0
database 1 dialect 3
roles 4 system 1                 collations 150 system 149    external_functions 3
generators 4                     exceptions 2                 domains 7
tables 9 columns 38              indices 7                    functions 4 arguments 9
views 2 columns 6                procedures 6 parameters 19   packages 2
triggers 11                      privileges 1333              character_sets 52
constraints 21 not_null 9
```

**Counts agree: all 17 lines identical** between the C# reader and `counts.sql` through isql
(`diff` empty). This is the dispatch's sanctioned fallback — **meta-mcp is reachable but cannot see
this database**: `list_objects` shows it browses Reid's production metadata trees
(`/opt/meta-mcp/trees/{gdb,exchange,buh,boutique,uways}`); it has no path to a private local server.
A third path was added for content, not just counts: **27 sources** (procedures, functions,
triggers, package header and body, views) read through the deprecated repo's Python
`firebird-driver` (read-only, record-version, NO WAIT) and through the .NET provider — **27/27
byte-for-byte equal by SHA-256**, including `LC_PROC_LONG` (`3b1f4789…`, 323,389 bytes on both).

The same counts as **three ordinary users**: `LC_USER1` with and without role `LC_ROLE1`, `LC_USER2`,
`LC_USER3` — exit 0, dialect 3, no warning, every line identical to SYSDBA's.

On the dialect-1 database: `database 1 dialect 1`, 3 domains, 1 table (7 columns), 1 procedure.

### Content, checked record by record against the catalog rows

Cyrillic + emoji in the database comment decode strictly; names with blanks and non-ASCII survive
(`MiXeD Case`, `Ünïcødé`); `CHAR(31/255)` padding off (`RDB$1`, `ib_udf_abs`); every default stripped
to its value (`1`, `9.99`, `CURRENT_TIMESTAMP`, `TRUE`, `'12.31.2000'`, `3` from `= 3`, `NULL`);
computed sources `(AMOUNT * 2)`/`(AMOUNT + 1)` with `IsComputed`; identity `(100, 2)` type 1 and
`(1, 1)` type 0; FK partners `LC_PARENT`/`INTEG_1` and `LC_UQ_CODE_NAME` with `[PARENT_CODE,
PARENT_NAME] → [CODE, NAME]`, `MATCH FULL`, `CASCADE`/`RESTRICT`; `CHECK (…)` texts; NOT NULL per
column; the inactive index; `Unique`+`Descending`; expression and partial sources; UDR
engine/entrypoint with null source; the header-only package (`HasValidBody` null); trigger sources
and types: 114 → `AFTER INSERT OR UPDATE OR DELETE`, 11 → `BEFORE UPDATE OR INSERT` as declared
(written in canonical order), 8192/8193/8194 → `ON CONNECT/DISCONNECT/TRANSACTION START`,
16391 → `AFTER CREATE TABLE OR ALTER TABLE`, `9223372036854767614` → `BEFORE ANY DDL STATEMENT`;
every grantee kind (`UserType` 1, 2, 5, 8, 13, 15, 18, PUBLIC), column-level `FieldName` `NAME`/`NOTE`,
the default role's `D`, grant option 1 vs admin option 2, `GRANTED BY LC_USER2`.

### The charset fallback, live

With a **WIN1251 primary** on the Phase 0 `spike_charset` database (WIN1251, a `★` in a comment):

```
[WARNING] collection "tables" could not be read on the primary connection (WIN1251): Cannot transliterate
character between character sets; it is re-read through the fallback connection (UTF8)
[WARNING] collection "triggers" could not be read … ; it is re-read through the fallback connection (UTF8)
fallback 2 … description read as: Таблица T ★
```

Without `--fallback-charset` the primary's `FbException` is let out. This is the server-side
transliteration shape (the plan's "live dual-charset proof lands in Phase 3"): done here for that
shape. The strict-decode shape cannot be produced on a 5.0.3 server — see finding 3 below.

## 4. What reality revealed

### Bug 1 — a legacy UDF's argument has no domain (fixed, `92db8ea`)

**Live evidence.** The first `ReadAll` died on the 4th collection:

```
InvalidOperationException: column RDB$FIELD_SOURCE of the catalog is NULL
   at FbDump.CatalogMapping.Argument … ReadFunctions …
```

`RDB$FUNCTION_ARGUMENTS` of the three `DECLARE EXTERNAL FUNCTION` functions (isql):

```
LC_UDF_ABS   0 <null> <null>  0 <null> <null> <null> <null> …
LC_UDF_LOWER 0 <null> <null> -1 <null> <null>    0 <null> …
LC_UDF_LOWER 1 <null> <null>  1 <null> <null>    0 <null> …
             (columns: position, argument name, field source, mechanism, argument mechanism,
              null flag, collation id, package, type-of column, type-of relation)
```

and their own type columns — which the query never selected — hold the type:
`LC_UDF_ABS/ADD`: `8 0 4 0 <null> 0 <null>` (INTEGER, precision 0); `LC_UDF_LOWER`:
`40 0 1020 0 4 <null> 255` (CSTRING, 1020 bytes, charset 4, 255 chars). A PSQL/UDR function's
argument is the mirror image: own columns all NULL, type in the domain's. firebird-lib's rule is the
same fact ("`field_type` None → PSQL, via the domain; else classic UDF").

**Why the offline tests missed it.** The synthetic legacy-UDF rows used the helper's default
`domain: "RDB$1"` and fed the type through the same `RDB$FIELD_TYPE` cells the query takes from the
domain: the row matched the query, and both were wrong about the engine the same way.

**Fix.** `Queries.FunctionArguments` also selects the argument's own seven type columns under
`argument_*` names (the validator forbids an RDB$-spelled alias); `CatalogMapping.ArgumentType`
reads them when `RDB$FIELD_SOURCE` is NULL; `FunctionArgumentRecord.DomainName` is `string?`.

**Tests (red → green).**
`RoutineMappingTests.A_legacy_udf_s_argument_has_no_domain_and_is_typed_by_its_own_columns` — the
live row, cell for cell; red with exactly the server's exception, green after.
`QueriesTests.The_function_arguments_query_carries_the_argument_s_own_type_columns` — both sets
selected, one alias per type column; red (`Assert.Contains` not found), green after. The existing
legacy-UDF test's rows now carry `domain: null` as the engine does.

### Doc inaccuracies reality corrected (same commit)

- `DataTypeInfo.CollationId`: "null for its character set's default collation" — live it is **0**
  on every implicit domain (`RDB$2` → 0); NULL only for non-character types. Column-level
  `RDB$COLLATION_ID` is NULL unless `COLLATE` is declared; a legacy UDF's `CSTRING` argument carries 0.
- `FunctionArgumentRecord.CollationId`/`DomainName` as above.

### Carried cleanups (`9b1a846`)

`ResilientCatalogTests.cs:51-52`: the comment said the warnings land in the `LogScope` field — it
restores the Log; the `stderr` writer captures. `ResilientCatalog.FallbackCollections`: the list is
written **before** the fallback attempt, so it names the collections that failed on the primary
whether or not the re-read succeeded; the doc promised only the ones read on the fallback.

## 5. The 15 "verify live" items

| # | Item | Disposition |
| --- | --- | --- |
| 1 | `MON$DATABASE` for a role-bearing, non-owner user | **Live ✓** — `LC_USER1` with role `LC_ROLE1`, without, `LC_USER2`, `LC_USER3`: dialect 3 read, no warning, all counts as SYSDBA's. The degradation path stays unit-tested. |
| 2 | `case when exists (…) as enforcer` in the select list | **Live ✓** — `ENFORCER = Int32:INTEGER`; 7 non-constraint indices, isql agrees. |
| 3 | `RDB$GENERATOR_NAME` on non-identity columns | **Live ✓** — NULL; identity columns carry `RDB$1`/`RDB$2` padded to 31. |
| 4 | CHECK text = two trigger rows, one `CHECK (…)` | **Live ✓** — `CHECK_1`/`CHECK_2` both `CHECK (AMOUNT >= 0)`, `CHECK_3`/`CHECK_4` `CHECK (QTY > 0)`; `RDB$SYSTEM_FLAG` 3. |
| 5 | Legacy UDF rows: module non-empty; `RDB$ENGINE_NAME` | **Live ✓** — `ib_udf` / `ib_udf_abs` / `<null>` (the LangRef is right, "UDR" was wrong). And: **no domain, own type columns** → bug 1. |
| 6 | Value types from the provider | **Live ✓** — `RDB$SQL_SECURITY` `Boolean:BOOLEAN`, `RDB$TRIGGER_TYPE` `Int64:BIGINT`, `RDB$INITIAL_VALUE` `Int64`, `RDB$GENERATOR_INCREMENT`/`IDENTITY_INCREMENT` `Int32`, `ENFORCER` `Int32`, CHAR padded, text BLOBs `String` typed `BLOB SUB_TYPE 1` (what `Fetch` keys on). All 32 queries ran (`--types`). |
| 7 | `coalesce(system_flag, 0) = 0` leaves the engine's out | **Live ✓** — 17/17 counts agree with other predicates. |
| 8 | A long PSQL source read whole | **Live ✓** — 323,389 bytes, SHA-256 equal through the .NET provider (multi-segment BLOB) and the Python driver (which streams it past its 64 KB `stream_blob_threshold` — the very threshold the Python tool raises to 256 MB). |
| 9 | Pre-4/5 forms; a dialect-1 database | **Dialect 1 live ✓** (`dialect 1`). **Forms: Phase 5 CI** — the Firebird 3/4 forms *run* on 5.0 (column subsets, `--types` shows them), so this server cannot exercise the form selection; only an older engine refusing the current forms can. |
| 10 | `RDB$DEFAULT_SOURCE` storage | **Live ✓** — `DEFAULT …` on columns and domains in both dialects; `= 3` on a parameter (both dialects) and `DEFAULT NULL`; all stripped. A column's/domain's `=` is **not accepted on 5.0.3, even in dialect 1** — production `=1` is older-engine data. |
| 11 | `order by` on CHAR(31) | **Ran ✓** — the server's order equalled the ordinal re-sort here (UTF8 binary, BMP names). The re-sort is what makes the output deterministic; a linguistic default collation or supplementary-plane names would differ (UTF-8 binary vs UTF-16 ordinal) — pinned by tests, not demonstrable on this seed. |
| 12 | `not starting with 'RDB$'` / `starting with 'RDB$'` | **Live ✓** — 7 domains; the column probe ran. |
| 13 | View columns' `RDB$DESCRIPTION`; system trigger rows' flag | **Live ✓** — `LC_V_PARENT.NAME`'s comment read; CHECK triggers flag 3, FK/PK helper triggers flag 4 — the engine's, excluded. |
| 14 | Packaged predicate blank-tolerance | **Live ✓ on 5.0.3** — 6 top-level + 2 packaged procedures, 4 + 1 packaged function; no leak, none lost; agrees with isql's `TRIM(pkg) = ''`. **Firebird 3: Phase 5 CI.** |
| 15 | `RDB$COLLATIONS` unfiltered; `RDB$TRIGGERS` without `rdb$owner_name` | **Live ✓** — 150 (149 system + `LC_COLL`), isql agrees; the query runs. |

## 6. Facts for Phase 3/4 (live, not defects)

1. `RDB$TRIGGER_SOURCE` begins with its own `AS` (`AS\nBEGIN … END`), no trailing newline; procedures,
   functions, packages and views carry no `AS`.
2. `RDB$CONDITION_SOURCE` of a partial index is the whole `WHERE …` clause.
3. Collation ids: a domain's `RDB$COLLATION_ID` is 0 for the character set's default (resolve 0 →
   `CharacterSets.DefaultCollationName`), an id when declared; a column's is NULL unless declared.
4. A column on a NOT NULL domain has `RDB$NULL_FLAG` NULL — the NOT NULL is the domain's; no NOT NULL
   constraint is made for it (right: the column is written with its domain).
5. Expression indices have **no** `RDB$INDEX_SEGMENTS` rows; `RDB$EXPRESSION_SOURCE` is `(expr)` with
   its parentheses. `RDB$INDEX_SEGMENTS` on 5.0.3 is `(INDEX_NAME, FIELD_NAME, FIELD_POSITION,
   STATISTICS)` — no per-segment collation to carry.
6. **Metadata text is character set 4 (UTF8) in every database**, whatever the database's own: the
   server converts on write and read; a `NONE` client's non-ASCII becomes `?`. So the strict-decode
   fallback needs bytes written by an engine that did not convert — Phase 3's fixture must come from
   an older engine or a binary write, not from DDL on 5.0. The FbException shape is reproducible
   today with `spike_charset` + `--charset WIN1251 --fallback-charset UTF8` (README).
7. `RDB$USER_PRIVILEGES` object types on FB 5: 9 = domain, 11 = character set, 17 = collation carry
   owner/PUBLIC `G` rows (410 on the seed) → `GrantIndex.Unmapped`. The Python CLI reports unmapped
   rows at debug level only ("privilege(s) of unknown subject types were ignored") — Phase 4's debug
   line should do the same. DDL subjects are `SQL$TABLES`, `SQL$VIEWS`, `SQL$GENERATORS`,
   `SQL$ROLES`, `SQL$DATABASE` (types 21–33 as the ported tables say); grant option 1, admin option 2.
8. Views have no `SQL SECURITY` on 5.0 → `ViewRecord.SqlSecurity` is always null there; tables have it.
9. Dialect-1 shapes: `DATE` → type 35, `NUMERIC(10,2)` → type 27 (double) with scale −2 — render by
   `DatabaseInfo.Dialect`.
10. `RDB$INITIAL_VALUE` of a sequence made without `START WITH` is 1 (the engine's default start), not 0.
11. System procedures carry `RDB$ENGINE_NAME = 'SYSTEM'` (flag 1 → excluded); `IsExternal` is about
    user rows only.
12. `CREATE COLLATION … FROM UNICODE_CI CASE INSENSITIVE ACCENT INSENSITIVE` stores
    `RDB$BASE_COLLATION_NAME = UNICODE` with `RDB$COLLATION_ATTRIBUTES = 7`.
13. A computed column's type is the engine's inference: `DECIMAL(12,2) * 2` → INT128(38,2) (type 26),
    `+ 1` → NUMERIC(18,2) — literals are INT128 on 5.0.

## 7. Commands and outputs

```
dotnet build                                                   0 Warning(s)  0 Error(s)
dotnet test                                                    total: 1057  failed: 0  succeeded: 1057  skipped: 0
dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true      exit 0, 0 diagnostic lines, fb-dump 7,040,200 bytes, --help runs
  … catalog code temporarily rooted from Program.Main           exit 0, 0 diagnostic lines (root reverted, not committed)
git worktree at 92db8ea (the fix alone)                        0 Warning(s), 1057/1057
isql -i tools/live-check/seed.sql                              exit 0, 0 SQLSTATE lines
isql -i tools/live-check/seed-dialect1.sql                     exit 0, 0 SQLSTATE lines
diff counts.sql counts.reader                                  identical, 17 lines
diff SHA256SUMS (Python driver / C# reader)                    identical, 27 sources
```

Evidence kept under `<tmp>/opencode/spike-fb/`: `seed-final.log`, `seed-d1-final.log`,
`counts-isql.txt`, `counts-cs.txt`, `types-raw.txt`, `dump.txt`, `w-fb.err` (the fallback run),
`publish.log`, `sources-py/`, `sources-cs/`, `read_sources.py` (the third path).

## 8. Self-review

- The harness's first two failures were mine, not the product's: a case-insensitive env dictionary
  refusing macOS's `no_proxy`/`NO_PROXY`; and a `--no-build` run after an edit.
- My first cross-check script disagreed on `functions … arguments` (15 vs 9) — the script's: it
  counted legacy UDF arguments into the PSQL functions' line. Corrected to count what the line means.
- My bisect harnesses for the `EXECUTE BLOCK` loss were twice invalid (a `printf`-mangled block; a
  script that never connected). The decisive experiment is the one in §2's isql notes.
- The `--dump` output prints `Segments` through a `with` expression that leaves a stray `, ,` — a
  harness cosmetic.
- `live-check` is in `FbDump.sln` under `tools`: `dotnet build` keeps it to zero warnings, MTP does
  not run it (verified: `dotnet test` 1057/1057 with it in).
- Nothing of Phase 3's work was done: no DDL rendering, no fixture; the seeds are input for S0.

## 9. Concerns

1. **Firebird 3 and 4 paths remain unexercised live** — the only server is 5.0.3, and its engine
   accepts the older query forms as subsets, so neither the form selection nor an older engine's
   catalog shapes were seen. Phase 5 CI.
2. **The strict-decode fallback cannot be reproduced on 5.0.3 through SQL** (finding 6): Phase 3's
   fixture needs an older engine or a binary write. The FbException shape is proven live.
3. The seed's three UDR lines need `libudrcpp_example` and `libudf_compat` in `plugins/udr/` — shipped
   with the macOS framework; whether the Linux packages carry them is for Phase 5 to confirm (the
   README says what isql prints when they are absent, and the rest of the seed goes on).
4. `=` defaults on columns/domains exist only in older-engine databases now; the strip is live-proven
   on a parameter and on `DEFAULT` everywhere, and stays covered by the ported unit tests for the
   column case.
5. The private root now holds a 10 MB seed database (the long source). Harmless; noted.

---

# Phase 2 closing fix wave

**Status: DONE** — both Important gaps closed with red-first tests and live evidence, the three minors
with them. Two commits; tree clean at `45c102f`.

| Commit | Subject | Tree verified |
| --- | --- | --- |
| `779c08d` | feat: array bounds and package sql security reach the snapshot | build 0 warnings; **1060/1060**; AOT publish exit 0, 0 diagnostics (rooted) |
| `45c102f` | chore: one-line fold shared and fetch made internal | build 0 warnings; **1061/1061**; AOT publish exit 0, 0 diagnostics (rooted and house-rule) |

The first commit's tree is the second's minus the chore hunks — built and tested in that state before
it was committed, not inferred afterwards. The rooted publish's root sums `Bounds` over the domains
and counts the packages with a declared `SqlSecurity`, so the NativeAOT compiler saw the new members
(`(int Lower, int Upper)` tuples in a record) and the packages' `Form` pair.

## Live facts first (Firebird 5.0.3, before a test was written)

Probed with throwaway names on the private server, started per `tools/live-check/README.md`
(pid 72006, `UA-V5.0.3.1683 … (remote server)`), then the seed database dropped and re-made:

- `RDB$FIELD_DIMENSIONS` is keyed by **`RDB$FIELD_NAME`** (the finding wrote `RDB$FIELD_SOURCE`; the
  fixture and the server say `RDB$FIELD_NAME`), with `RDB$DIMENSION` SMALLINT counting **from 0**,
  `RDB$LOWER_BOUND`/`RDB$UPPER_BOUND` INTEGER. `INTEGER [1:3, 0:4]` → `(0, 1, 3)`, `(1, 0, 4)`;
  `VARCHAR(10) [10]` → `(0, 1, 10)`. The table held 4 rows in all, 1 of them the engine's.
- A column declared `INTEGER[1:2]` with no domain is accepted and gets **the engine's record** in
  `RDB$FIELDS` (`RDB$65` that day, `RDB$29` in the seed) with a bounds row of its own — which is why
  the bounds are looked up by the column's `RDB$FIELD_SOURCE` and not among the user domains.
- **An array procedure parameter does not exist**: `CREATE PROCEDURE P (A DOM_ARR)`, `(A TYPE OF
  DOM_ARR)` and a function argument alike fail with `0A000 feature is not supported — Usage of domain
  or TYPE OF COLUMN of array type in PSQL`. The dispatch's "array procedure parameter" is left out
  of the seed with that error noted, as Task 17 left out what the server refused; `Bounds` is null on
  parameters and arguments and documented so. A view may select an array column (it does).
- A package **header** takes `SQL SECURITY DEFINER` and `RDB$PACKAGES.RDB$SQL_SECURITY` reads TRUE;
  `CREATE PACKAGE BODY … SQL SECURITY DEFINER` is refused ("Token unknown — SQL"): the stored value
  is the header's. A header that declared nothing reads NULL.

## I-1 — array dimension bounds (Important) → `779c08d`

**Fix.** `Queries.FieldDimensions` (one `select … from rdb$field_dimensions order by rdb$field_name,
rdb$dimension`; ODS 8.0, validated against the dictionary on all three engines). `DataTypeInfo` gains
`IReadOnlyList<(int Lower, int Upper)>? Bounds` as an eleventh positional member — no default, so
every construction says whether there are bounds. `CatalogMapping` builds the lookup by field name
and orders by `RDB$DIMENSION` again whatever order the rows came in; `Domains(rows, dimensionRows)` and
`Tables(tables, columns, dimensionRows)` take the dimension rows as a **required** argument, so no
caller can drop them silently. `CatalogReader` fetches the dimensions in the `domains` read and in the
`tables` read — each collection self-contained, so a re-read of either on the fallback connection
brings its own (the walk lists the query twice, and says why). A field whose `RDB$FIELDS` row counts
dimensions the table has no row for keeps its count and gets no bounds made up.

**TDD.** Red by compilation, then by mutation:

```
error CS0117: 'Queries' does not contain a definition for 'FieldDimensions'
error CS1061: 'DataTypeInfo' does not contain a definition for 'Bounds'
error CS1501: No overload for method 'Domains' takes 2 arguments / 'Tables' takes 3
error CS1729: 'DataTypeInfo' does not contain a constructor that takes 11 arguments
--- mutant: WithBounds returns the type unchanged ---
failed CatalogMappingTests.An_array_domain_carries_the_bounds_of_its_dimensions_in_dimension_order
  Expected: [Tuple (1, 3), Tuple (0, 4)]   Actual: null
failed TableMappingTests.An_array_column_carries_the_bounds_of_its_domain_s_dimensions_whatever_the_domain
  Expected: [Tuple (1, 3), Tuple (0, 4)]   Actual: null
```

The rows are the live ones: two dimensions arriving 1 then 0; a scalar; a field with no rows; a column
through a user domain, a column on the engine's record (`RDB$65`, `IsDomainUserDefined` false), a
scalar column. `CatalogReaderTests` pins the canonical order (`Domains, FieldDimensions … Tables,
TableColumns, FieldDimensions`); `ResilientCatalogTests.Walk` lists the query once per collection that
fetches it, and its fallback lists end with it.

## I-2 — `RDB$PACKAGES.RDB$SQL_SECURITY` (Important) → `779c08d`

**Fix.** `Queries.Packages` selects `p.rdb$sql_security`; `Queries.PackagesFirebird3` does not;
`CatalogReader.ReadPackages` takes the `Form` on `("RDB$PACKAGES", "RDB$SQL_SECURITY")`.
`PackageRecord` gains `bool? SqlSecurity` after `BodySource` — TRUE DEFINER, FALSE INVOKER, NULL
undeclared, NULL on a Firebird 3 server. In `QueriesTests` the packages move out of the every-engine
list into their two forms: with the Firebird 4 column the current form is not an every-engine query
any more (the balance test said so — 35 against 34 — before I did).

**TDD.** Red by compilation (`PackagesFirebird3` missing, `SqlSecurity` missing, the helper's named
parameters), then by mutation:

```
--- mutant: Package passes null for SqlSecurityOf(row) ---
failed RoutineMappingTests.A_package_s_sql_security_is_carried_definer_or_invoker_and_nothing_on_a_firebird_3_server
  Expected: [null, null, True, False]   Actual: [null, null, null, null]
```

The reader tests gain the column in the Firebird 4/5 server stubs, the Firebird 3 form among the
executed queries, the current form on a Firebird 5 server.

## I-4 — one fold for both warnings (minor) → `45c102f`

`CatalogText.OneLine` is the one fold; `ResilientCatalog` uses it (its private copy is gone) and
`CatalogReader`'s dialect warning uses it too. The warning reads "could not be read **from the
monitoring tables** (…); 3 is assumed". `CatalogReaderTests`: the pinned wording updated, and
`A_multi_line_server_message_on_the_dialect_query_is_folded_onto_the_warning_s_line` gives the dialect
query a `\r\n` in its message. Its red, by mutation after the fact (the test's own tree was green on
its first run, its red having been the feat work's compilation):

```
--- mutant: the dialect warning logs ex.Message unfolded ---
  Expected: ···"ess to TABLE MON$DATABASE and nothing else); 3 is "···
  Actual:   ···"ess to TABLE MON$DATABASE\r\n\n  and nothing else); 3"···
```

## I-6 — `ViewRecord.SystemFlag`/`IsSystem` (minor) → `45c102f`

From the column the query already selects, mapped as a table's is; the views test asserts `(0, false)`
and the flag test `[false, false]` for a NULL and a 0 flag. Red by compilation (`IsSystem`,
`SystemFlag` missing), then by mutation: flag passed as null → `Expected: (0, False)  Actual:
(null, False)`.

## I-8 — `Fetch` internal (minor) → `45c102f`

`CatalogReader.Fetch` and `CatalogConnection.Fetch` are internal. Verified: only the tests called
them from outside the folder (through `InternalsVisibleTo`, and they still compile and pass);
`tools/live-check` never did — it goes through `ResilientCatalog`, and builds unchanged.

## Live re-validation

```
isql -i tools/live-check/seed.sql              exit 0, 0 SQLSTATE lines (database dropped and re-made)
live-check 'localhost/30550:livecheck'         exit 0, 0 bytes on stderr
```

```
fallback 0            database 1 dialect 3     roles 4 system 1        collations 150 system 149
external_functions 3  generators 4             exceptions 2            domains 9
array_bounds 7        tables 10 columns 42     indices 7               functions 4 arguments 9
views 3 columns 8     procedures 6 parameters 19   packages 4         triggers 11
privileges 1352       character_sets 52        constraints 23 not_null 10
```

**Counts agree: 18/18 lines identical** between the reader and `counts.sql` through isql — the 17 of
Task 17 and the new `array_bounds` (one per dimension of every array the dump writes, counted by the
user domains and by the user tables' columns' field sources). As `LC_USER1` with role `LC_ROLE1`:
exit 0, every count line identical.

**Bounds and security, from the real snapshot** (`--dump`, which now prints a domain's and a column's
bounds as they are written):

```
domain:  LC_DOM_ARR   Type { FieldType = 8, … Dimensions = 2, Bounds = ValueTuple`2[] }  bounds [1:3, 0:4]
domain:  LC_DOM_ARR1  Type { FieldType = 37, … Dimensions = 1, Bounds = ValueTuple`2[] } bounds [1:10]
domain:  LC_DOM_INT   Type { … Dimensions = , Bounds = }                                   bounds []
column:  LC_ARR.A   DomainName = LC_DOM_ARR,  IsDomainUserDefined = True,  Dimensions = 2  bounds [1:3, 0:4]
column:  LC_ARR.B   DomainName = LC_DOM_ARR1, IsDomainUserDefined = True,  Dimensions = 1  bounds [1:10]
column:  LC_ARR.C   DomainName = RDB$29,      IsDomainUserDefined = False, Dimensions = 1  bounds [1:2]
column:  LC_ARR.ID  Dimensions = , Bounds =                                                   bounds []
package: LC_PKG              SqlSecurity = (null)   HasValidBody = True
package: LC_PKG_DEF          SqlSecurity = True       HasValidBody = True
package: LC_PKG_HEADER_ONLY  SqlSecurity = (null)   HasValidBody = (null)
package: LC_PKG_INV          SqlSecurity = False      HasValidBody = True
```

`--types` on the new query: `RDB$FIELD_NAME=String:CHAR RDB$DIMENSION=Int16:SMALLINT
RDB$LOWER_BOUND=Int32:INTEGER RDB$UPPER_BOUND=Int32:INTEGER`; on the packages form
`RDB$SQL_SECURITY=Boolean:BOOLEAN`; both package forms run on 5.0 (the Firebird 3 one as a subset —
the form selection itself is still Phase 5's to exercise).

Server stopped after (`pgrep` empty, 0 listeners on 30550); the root stays with the re-seeded
`livecheck.fdb` (arrays, DEFINER/INVOKER packages) and `livecheck-dialect1.fdb` for Phase 3.

## Self-review

- The finding's key column was `RDB$FIELD_SOURCE`; the table's is `RDB$FIELD_NAME` — the fixture
  (lines 240–243) and the server agree. Nothing in the fix depends on the finding's spelling.
- A three-dimensional domain `INTEGER [2:5, 1:2, 3:3]` was refused ("Illegal array dimension range") —
  not investigated, not needed; the seed keeps two dimensions.
- The chore tree was built from the feat-only tree by re-applying the saved hunks; the feat-only tree
  was verified (build, suite, rooted AOT) before commit 1, and the chore tree the same before commit 2.
- Nothing beyond the four findings was touched; the other ledgered minors stay where they are.
