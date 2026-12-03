# fb-dump Phase 2 — Catalog Access & Grants (TDD plan)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The C# tool reads the Firebird catalog itself — typed records for every collection, privileges indexed and rendered as GRANT statements, charset fallback — replacing both `firebird-driver`/`firebird-lib` and the Python `db.py` patch layer.

**Architecture:** `CatalogConnectionFactory` opens a connection with the provider (`FirebirdSql.Data.FirebirdClient`), begins ONE read-only NO-WAIT transaction per run (isolation from Settings — snapshot must cover the whole run), and `CatalogReader` fetches each collection as typed records. `GrantIndex`/`GrantRenderer` port `fb_dump/grants.py` behavior over raw `PrivilegeRow`s (we read raw catalog codes directly — firebird-lib's throwing-enum tolerance is obsolete). `ResilientCatalog` re-reads a failed collection through a lazily opened fallback-charset connection (`--fallback-charset` feature). `CatalogSnapshot` is the seam Phase 3's categories consume.

**Tech Stack:** .NET 10, `FirebirdSql.Data.FirebirdClient` (provider, managed wire protocol), xUnit v3. No new packages.

**Spec:** ADR-0002 (canonical output, no byte-parity; feature parity + manifest compat + determinism) + `docs/adr/0002-no-parity-canonical-csharp.md`; the Python sources at `../firebird-dump-schema-deprecated/fb_dump/{grants,db}.py` and `tests/{test_grants,fakes}.py` are the behavioral references; the Phase 0 spike facts (provider charset API, transaction options, strict-decode necessity) are in `../firebird-dump-schema-deprecated/.superpowers/sdd/2026-11-27-fb-dump-csharp-rewrite/task-0-report.md` and §5/§13 of its `task-12-report.md`.

## Global Constraints

Carried from Phase 1 (AGENTS.md in the C# repo is authoritative where both exist):

- **Transactions: read-only + NO WAIT, always.** Every `FbTransaction` begins with explicitly passed options (read access, read-committed + record-version, NO WAIT) plus the isolation the user chose (`read-committed` default, `read-consistency` FB4+, `snapshot`). The provider defaults to WAIT — never begin a transaction without explicit options.
- **The provider never throws on undecodable bytes** (it substitutes U+FFFD/0x98 silently). Any charset-failure detection must work on RAW BYTES with a strict decoder; never detect failures from provider-decoded strings.
- **`Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` must run before any non-UTF8 charset is used** (the provider's charset table builds in a static constructor). Do it once in the connection factory.
- Names compared/sorted ordinally; numbers invariant; output `\n` only; LogScope on every Log-touching test class; commits carry no AI mentions; `dotnet test` full suite before a commit (a zero-match `--filter` exits 8).
- A live Firebird server exists (private user-level 5.0.3, port **30550**, root under the opencode temp dir — restart commands in the Phase 1 task-0-report). Live validation happens in Task 17 only; Tasks 13–16 are offline.
- The strict version gate: the C# tool must read **1.x manifests** — irrelevant to this phase, but RDB$ columns must be selected under their exact catalog names so `RDB$…` raw access stays available.

## Review Focus

The five ways Phase 2 work most plausibly bites:

1. **A WAIT transaction leaks in** — a query path that opens a transaction without the explicit option set blocks writers on the catalog tables. → Every transaction construction goes through one factory method; Task 13 pins the options object in a test.
2. **Silent U+FFFD** — fallback detection keyed on provider-decoded strings never fires. → Task 16's tests feed invalid bytes and assert the fallback triggers; Task 13's `Text()` strict-decodes from raw bytes.
3. **`RDB$SYSTEM_FLAG` NULL means user** (InterBase-born databases) — a query or model that treats NULL as system silently drops user objects. → Pinned in Task 15's mapping tests.
4. **Culture-sensitive compare on names** — a `string.Compare`/`OrderBy` without ordinal breaks determinism on non-ASCII identifiers. → AGENTS rule; reviewers grep for it.
5. **Large PSQL sources truncated** — Python needed the blob threshold raised; the provider streams BLOBs differently. → Task 17 validates a long source end-to-end (the fixture DB in Phase 3 makes this permanent).

---

### Task 13: Connection plumbing (`CatalogConnectionFactory`, `CatalogConnection`, `CatalogRow`)

**Files:**
- Create: `src/FbDump/Catalog/CatalogConnectionFactory.cs`, `src/FbDump/Catalog/CatalogConnection.cs`, `src/FbDump/Catalog/CatalogRow.cs`
- Test: `tests/FbDump.Tests/Catalog/CatalogConnectionFactoryTests.cs`

**Interfaces:**
- Consumes: `Settings` (Task 10: Database, User, Password, Role, Charset, FallbackCharset, Isolation).
- Produces:
  - `static class CatalogConnectionFactory { static CatalogConnection Open(Settings settings) }` — registers `CodePagesEncodingProvider` once; builds the provider connection string (database, user, password, role, `Charset`); opens; begins THE transaction for the whole run with explicit options: read access, `ReadCommitted | RecVersion | NoWait`, isolation mapped from `Settings.Isolation` (`read-committed`→RC+RecVersion, `read-consistency`→RC+ReadConsistency, `snapshot`→Concurrency); exposes `Encoding Encoding` (the `Settings.Charset` resolved to an `Encoding` via the registered provider).
  - `sealed class CatalogConnection : IDisposable` — rollback+dispose on Dispose (read-only: rollback is correct); `IReadOnlyList<CatalogRow> Fetch(string sql)` — materializes every row fully before returning (the transaction stays open for the run; nothing streams).
  - `sealed class CatalogRow` — captured column values; accessors: `string? Text(string column)` (STRICT-decodes raw bytes with the connection encoding — `DecoderFallbackException` → `CatalogCharsetException`), `int? Int(string)`, `long? Long(string)`, `short? Short(string)`, `byte[]? Bytes(string)`, `bool Has(string column)`. `sealed class CatalogCharsetException : Exception` (carries column name).

- [ ] **Step 1: Failing tests** — connection string contains database/user/role/charset and never a literal default password; the transaction-options mapping (read-committed/snapshot/read-consistency) resolves to the pinned option combinations (assert on the factory's internal mapping, exposed `internal` for tests); `CatalogRow` strict-decode: valid UTF8 bytes → text, `0xFF` byte → `CatalogCharsetException`; NULL columns → null accessors.
- [ ] **Step 2:** `dotnet test` → FAIL (types missing).
- [ ] **Step 3:** Implement. The FbConnection/FbTransaction construction sits behind an internal seam (`Func<string, IDbConnection>` default = provider) so tests never touch a real socket.
- [ ] **Step 4:** `dotnet test` → PASS; full suite; build 0 warnings; AOT publish clean (the provider is already AOT-proven).
- [ ] **Step 5:** Commit `feat: catalog connection with read-only no-wait transactions`.

### Task 14: Grants (`PrivilegeRow`, `GrantIndex`, `GrantRenderer`) — port of `grants.py`

**Files:**
- Create: `src/FbDump/Catalog/PrivilegeRow.cs`, `src/FbDump/Catalog/Grants/GrantIndex.cs`, `src/FbDump/Catalog/Grants/GrantRenderer.cs`
- Test: `tests/FbDump.Tests/Catalog/GrantsTests.cs`

**Interfaces:**
- Consumes: `Log` (warnings), Phase-1 `Layout`-style ordinal conventions.
- Produces:
  - `sealed record PrivilegeRow(string UserName, char PrivilegeCode, string SubjectName, int? SubjectType, int? UserType, string? FieldName, bool GrantOption, string? Grantor)` — a raw `RDB$USER_PRIVILEGES` row; codes are the catalog's chars (`S I U D R X G M C L O`).
  - `static string QuoteIdent(string name, Func<string, bool>? isKeyword = null)` — `^[A-Z][A-Z0-9_$]*$` and not a keyword → bare; else double-quoted with `""` escaping.
  - `sealed class GrantIndex` — ctor buckets rows: `SubjectType == 21` or in the DDL-noun table (22–33) → `Database`; else subject-namespace table {0:relation, 1:relation, 5:procedure, 15:function, 18:package, 7:exception, 14:generator, 13:role} → bucketed by `(namespace, SubjectName)`; unknown → `Unmapped`. `ForObject(ns, name)` records consumption; `Unconsumed()` sorted ordinally.
  - `static class GrantRenderer` — `IReadOnlyList<string> RenderGrants(IEnumerable<PrivilegeRow>, string ns, string subject, string? owner = null, Func<string,bool>? isKeyword = null)`; `(IReadOnlyList<string> Stmts, int Skipped) RenderDatabaseGrants(IEnumerable<PrivilegeRow>, string? owner = null, Func<string,bool>? isKeyword = null)`.
  - Port the tables verbatim: grantee keyword map {8:"USER ", 13:"ROLE ", 5:"PROCEDURE ", 2:"TRIGGER ", 1:"VIEW ", 15:"FUNCTION ", 18:"PACKAGE ", 12:"GROUP "}, grantee order {8:0, 13:1, 12:2, 1:3, 2:4, 5:5, 15:6, 18:7}, `PUBLIC` bare, table privs S/I/U/D/R → SELECT/INSERT/UPDATE/DELETE/REFERENCES, DDL nouns 22–33 (…FILTER), DDL verbs C/L/O, database verbs 21 C/L/O, ON-keywords per namespace, role `M`-code membership, `field="D"` → DEFAULT, empty grantor on roles → skip (engine-written), implicit owner rights skipped unless DEFAULT, different grantors never merge, column-level UPDATE collapses to table-level when a table-level exists in the same group.
- Warnings through `Log` (unknown grantee type; unreadable grantee type).

- [ ] **Step 1: Failing tests** — port every case from `../firebird-dump-schema-deprecated/tests/test_grants.py` (all 10 tests, row-for-row; `FPriv` becomes `PrivilegeRow` construction — subject_type/user_type are plain `int?`, the UNKNOWN-enum tolerance needs no port). Each test name keeps the Python test's meaning.
- [ ] **Step 2:** FAIL. **Step 3:** port `grants.py` behavior verbatim (log warnings through `Log.Warning` with equivalent text). **Step 4:** PASS + full suite. 
- [ ] **Step 5:** Commit `feat: grant index and renderer`.

### Task 15: Collection records, queries, keywords (`CatalogReader`, `CatalogSnapshot`)

**Files:**
- Create: `src/FbDump/Catalog/Records.cs` (all collection records), `src/FbDump/Catalog/Queries.cs` (one const SQL per collection), `src/FbDump/Catalog/CatalogReader.cs`, `src/FbDump/Catalog/Keywords.cs`
- Test: `tests/FbDump.Tests/Catalog/CatalogReaderTests.cs`, `KeywordsTests.cs`

**Interfaces:**
- Consumes: `CatalogConnection.Fetch`, `CatalogRow`.
- Produces:
  - `sealed class CatalogSnapshot` — immutable lists: Roles, Collations, ExternalFunctions, Generators, Exceptions, Domains, Tables, Indices, Functions, Views, Procedures, Packages, Triggers, Privileges (→ `PrivilegeRow`), CharacterSets, Constraints, plus `DatabaseInfo` (dialect, description, default charset, owner). This is the Phase 3 seam.
  - `static class CatalogReader { static CatalogSnapshot ReadAll(CatalogConnection connection) }` — one `Fetch` per collection in the canonical category order, mapped to records; system filtering happens IN SQL or in the mapper per the rules below.
  - Record fields (minimum set Phase 3 needs — derive the exact list from the patch inventory in the deprecated repo's CLAUDE.md §"Что fb-dump добавляет поверх firebird-lib" and the `FObj`/`FConstraint`/`FChild` fakes; every field below is required):
    - **Domain**: name, field type + precision/scale/subtype/length/char-length, default source (stripped of leading `=`/`DEFAULT` — port `db.py::_parameter_default`), computed source (trailing-`)`-only tail stripped — port `db.py` §"hanging paren"), description, system flag (NULL → user).
    - **TableRecord**: name, relation type (4/5 → GTT + on-commit mode), SQL security (FB4), description, owner; **Column**: name, position, type info, default source (same strip), identity type + generator name (FB4), computed source, description, system flag.
    - **Constraint**: name, kind (pkey/unique/check/fkey/not-null), own segments, partner table+constraint+segments, check source; **Index**: name, segments, expression source, condition source (FB5 partial), active flag.
    - **Routine records** (procedure/function/trigger): name, PSQL source, input/output params (with defaults), deterministic (functions), external-engine name (UDR — `RDB$ENGINE_NAME` non-null means header-only), packaged flag (procedures/functions inside packages are NOT top-level), SQL security, active flag + sequence + trigger type: DML type string AND the DDL bitmask (`RDB$TRIGGER_TYPE` decoded per the bitmask rule), relation name, description.
    - **Generator**: name, initial value, increment; **Exception**: name, number, message; **Role**: name; **Collation**/**CharacterSet**: name, default collation; **UDF**: name, entrypoint, module name.
  - `static class Keywords { bool IsKeyword(string ident) }` — the Firebird 3/4/5 reserved-word set as data (generate the list in this task; source: the Firebird language reference word list, committed as a data file with its source noted).
- **Query rules (each pinned in a mapping test with synthetic `CatalogRow`s):** system objects filtered by `RDB$SYSTEM_FLAG` (NULL = user, the InterBase rule); constraint-enforcing indices excluded (`RDB$INDEX_INACTIVE` etc. per the Python tool's exclusions); packaged routines excluded from top-level procedures/functions; identity generators excluded; the privilege query selects the raw codes (`RDB$USER`, `RDB$PRIVILEGE`, `RDB$GRANTOR`, `RDB$GRANT_OPTION`, `RDB$FIELD_NAME`, `RDB$OBJECT_TYPE`, `RDB$USER_TYPE`) mapped into `PrivilegeRow`.

- [ ] **Step 1: Failing tests** — per collection: synthetic rows in → expected record out (NULL system flag → user; FB4/5 fields carried; default-source stripping; computed-tail strip; DDL bitmask decode; packaged/identity exclusions); keywords: `USER`/`SCHEMA`/`TYPE` → true, `ACCOUNT` → false.
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS + full suite + AOT clean.
- [ ] **Step 5:** Commit `feat: catalog records, collection queries and reader`.

### Task 16: Charset fallback (`ResilientCatalog`)

**Files:**
- Create: `src/FbDump/Catalog/ResilientCatalog.cs`
- Test: `tests/FbDump.Tests/Catalog/ResilientCatalogTests.cs`

**Interfaces:**
- Consumes: `CatalogConnectionFactory.Open` (twice: primary + lazy fallback with `Settings.FallbackCharset`), `CatalogReader.ReadAll` per connection.
- Produces: `sealed class ResilientCatalog : IDisposable` — `static ResilientCatalog Open(Settings settings)`; `CatalogSnapshot ReadAll()`; on `CatalogCharsetException` from the primary connection's collection fetch, logs `WARNING` naming the collection, lazily opens the fallback connection (fallback charset) and re-reads THAT collection only; `Dispose` closes both. If the fallback also fails → the exception propagates (exit 1 territory, Phase 3/4 wires it). A diagnostic `IReadOnlyList<string> FallbackCollections` records what took the fallback path (the CLI prints this in Phase 4, mirroring the Python tool's warnings).
- No fallback without `Settings.FallbackCharset` (null → the primary exception propagates immediately).

- [ ] **Step 1: Failing tests** — with a seam injecting fake connections: primary fails on `domains` only → domains re-read via fallback, everything else primary; `FallbackCollections == ["domains"]`; no fallback charset → primary exception propagates; both fail → fallback exception propagates; fallback connection opened lazily (never constructed when nothing fails).
- [ ] **Step 2:** FAIL. **Step 3:** implement. **Step 4:** PASS + full suite + AOT clean.
- [ ] **Step 5:** Commit `feat: charset fallback re-reads failed collections`.

### Task 17: Live validation (queries against the real server)

**Files:**
- Modify: whatever Task 15/16 got wrong against reality (expected — this is the point of the task).
- Test: extend `CatalogReaderTests` with rows captured from the live run where a bug was found.
- Create: `tools/live-check/` — a tiny console entry (or `dotnet run`-style scratch under the opencode temp dir, committed only if it earns its keep) that opens `ResilientCatalog` against a DSN and prints per-collection counts.

- [ ] **Step 1: Restart the spike server** per the Phase 1 task-0-report restart commands (private Firebird 5.0.3, port 30550). Create a scratch database with a handful of objects of every kind (role, table with constraints + column comments, view, procedure, generator, exception, domain, trigger, grants — an isql script; commit it under `tools/live-check/seed.sql` — it becomes the seed of Phase 3's fixture DB, Task S0).
- [ ] **Step 2:** `ResilientCatalog.Open` + `ReadAll` against it; print counts. Fix the query/mapping bugs reality reveals (there will be some); each fix adds a synthetic-row test from the live evidence.
- [ ] **Step 3:** Cross-check counts against the same database via the meta-mcp MCP server (`list_objects`/`search_metadata`) — the AGENTS.md rule for schema questions. Counts must agree.
- [ ] **Step 4:** Full suite green; AOT publish clean. Commit `feat: catalog validated against a live server` (or several, as fixes land).

## Phase 2 exit criteria

- Full suite green, build 0 warnings, AOT publish clean.
- Every collection query executes against the live server and returns rows that agree with meta-mcp's counts.
- Grants render correctly on the ported test suite (the Python test cases are all green in C#).
- Charset fallback demonstrably re-reads a failed collection (unit-tested; live dual-charset proof lands in Phase 3 with the fixture DB).
- `CatalogSnapshot` is the single seam Phase 3 consumes — no query SQL leaks into Phase 3 code.
