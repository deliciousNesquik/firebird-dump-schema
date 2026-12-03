# fb-dump Phase 3 — DDL Engine (TDD plan)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn `CatalogSnapshot` into the dump artifacts — per-object DDL (definitions, comments, grants), the single-script phase order, and `--list` — the actual product output.

**Architecture:** One generator per category (pure functions over `CatalogSnapshot` records + a small `DdlContext`), each emitting `Artifact`s (path, sql, psql, phase — Phase 1's model). A `Collector` groups artifacts into files by the layout (definition → comments → grants per file). Phase assignment happens AT GENERATION (no SQL parsing). Verification: exact-string unit tests per generator (the canonical format is defined here), self-goldens on the live fixture DB, and the **isql round-trip** (dump → apply to empty DB → re-dump → compare) as the phase exit gate.

**Tech Stack:** .NET 10, existing Phase 1/2 pieces only. isql (framework binary) for round-trip verification.

**Spec:** `docs/adr/0002-no-parity-canonical-csharp.md`; behavioral reference: the Python tool's output shapes (firebird-lib actions + `categories.py` — mirror the STRUCTURE, not the bytes); `tools/live-check/phase2-live-facts.md` (live catalog facts); `CLAUDE.md` patch inventory (deprecated repo).

## Global Constraints (carried + phase-specific)

- All Phase 1/2 rules (AGENTS.md): `\n`-only, invariant numbers, ordinal compares, NO-WAIT, serial tests, no AI mentions in commits.
- **A comment is its own artifact** — never prepend a comment line to a DDL artifact (Phase 1 M-3 ruling; the renderer drops the body's terminator).
- **Identifiers via the shared `QuoteIdent`** (lifted in Task 18); **numbers invariant**; **strings in literals escape `'` → `''`** (the only escaping; newlines stay raw inside literals).
- **Phase 3 may make ADDITIVE edits to `Queries.cs`/`Records.cs`** (e.g. adding `OwnerName` columns where a category's grant rendering needs the owner) — ruled by the controller; reviewer scrutinizes. Nothing else crosses the Phase 2 boundary.
- `--charset`/isolation stay out of the DDL engine; the engine is pure over `CatalogSnapshot` (+ owner map) — testable without a server.
- Verification ladder: exact-string unit tests → self-goldens (fixture DB dump pinned per category once stable) → **isql round-trip** (final task, live).

## Review Focus

1. **Unterminated DDL** — a category emitting a comment artifact with the DDL inside it, or forgetting the terminator on a rewritten body. (Every generator test asserts the full file text.)
2. **Identity/`SQL SECURITY`/GTT clauses lost** — the FB4/5 patch-inventory fields exist in records; each needs its own test row.
3. **Literal escaping** — an exception message or comment containing `'` must double it; a `--` inside a string literal must not become a comment.
4. **Phase mis-assignment** — a CHECK calling a routine must be ROUTINE_STUB→CHECK; DDL triggers dead last. Golden test per generator + the frozen enum order.
5. **Determinism** — same snapshot → same bytes (artifact lists compared as wholes, not per-statement).

---

### Task 18: DDL foundations + the simple categories

**Files:**
- Create: `src/FbDump/Ddl/DdlContext.cs`, `src/FbDump/Ddl/SimpleCategories.cs` (role, generator, exception, collation, character set, UDF)
- Modify: lift `QuoteIdent` from `GrantRenderer` to a shared `src/FbDump/Ident.cs` (call sites updated — the carried Phase 3 task 0)
- Test: `tests/FbDump.Tests/Ddl/SimpleCategoriesTests.cs`

**Interfaces:**
- `sealed class DdlContext(IReadOnlyList<PrivilegeRow> privileges, Func<string, bool> isKeyword, string? databaseOwner)` — the per-run inputs every generator takes; `GrantIndex Grants()` lazy (Phase 1 pattern).
- Generator shape (all categories follow it): `static IReadOnlyList<Artifact> Role(RoleRecord r, DdlContext ctx)` etc. — path from `Layout`? NO: paths are layout-dependent (Phase 4 wires layouts); in Phase 3 the path is the canonical numbered-layout path via `Layout.Preset("numbered").PathFor(...)` — pin that as the default and let Phase 4 inject a layout. So generators take the ctx and return artifacts with canonical numbered paths.
- **Canonical formats (pinned — test expectations):**
  - Role: `CREATE ROLE MY_ROLE` (phase Role) + `COMMENT ON ROLE MY_ROLE IS 'desc'` (phase Comment, escaped `'`→`''`) + memberships via `GrantRenderer.RenderGrants(rolePrivileges, "role", quotedName, owner, isKeyword)` (phase Grant), each as its own artifact, in that order.
  - Generator: `CREATE SEQUENCE MY_GEN` + ` START WITH 5` when `InitialValue != 1` + ` INCREMENT BY 3` when `Increment != 1` (phase Generator) + comment.
  - Exception: `CREATE OR ALTER EXCEPTION MY_EXC 'it''s bad'` — message `'`-escaped, raw newlines kept (phase Exception) + comment.
  - Collation: `CREATE COLLATION MY_COLL FOR UTF8` (charset resolved from the snapshot's character sets by id; phase Collation) + comment.
  - Character set: `ALTER CHARACTER SET UTF8 SET DEFAULT COLLATION MY_COLL` emitted ONLY when the charset's `DefaultCollationName` differs from the charset's own name (phase CHARACTER_SET) + comment.
  - UDF: `DECLARE EXTERNAL FUNCTION MY_UDF {args} RETURNS {ret} ENTRY_POINT 'entry' MODULE_NAME 'module'` (phase UDF) + comment. Argument/return spelling derived from the live-proven record fields (mechanism, type, length, charset — LangRef UDF syntax); pin at least: a CSTRING arg, an INTEGER BY VALUE return, and a NULL-marked return (`RETURNS type BY VALUE` vs `RETURNS type`).
- Comments: `COMMENT ON {KIND} {quoted-name} IS '{escaped}'` — `{KIND}` per category (ROLE, SEQUENCE, EXCEPTION, COLLATION, CHARACTER SET).

- [ ] **Step 1: Failing tests** — one per category: a record → the exact artifact list above (path, sql, psql=false, phase). Include: role with membership + DEFAULT + ADMIN OPTION (from Phase 2's renderer output), generator with non-default start AND increment, exception message with a quote, charset WITH a changed default collation and WITHOUT (no artifact), UDF with CSTRING arg + BY VALUE return.
- [ ] **Step 2:** FAIL. **Step 3:** implement (QuoteIdent lift first, call sites updated). **Step 4:** PASS + full suite + AOT clean.
- [ ] **Step 5:** Commit `feat: ddl foundations and the simple categories`.

### Task 19: Domains

**Files:** Create `src/FbDump/Ddl/Domains.cs`; Test `tests/FbDump.Tests/Ddl/DomainsTests.cs`

**Interfaces:** `static IReadOnlyList<Artifact> Domain(DomainRecord r, DdlContext ctx)` — `CREATE DOMAIN {name} AS {type}` + ` DEFAULT {source}` (the record's stripped default source, verbatim SQL fragment) + ` NOT NULL` when the record says so + ` CHECK {validation-source}` (verbatim fragment, starts with `(`) + ` COLLATE {coll}` when a non-default collation is set (phase Domain) + comment artifact.

**Type spelling (the hard part — pinned via `DataTypeInfo`):** port the Python `COLUMN_TYPES` map + `_FB4_TYPES` + the INTEGRAL subtypes rule: TEXT→`(n)` (chars) with `CHARACTER SET {cs}` when the domain's charset differs from the database default, VARYING→`VARCHAR(n)`, INT128→`INT128`, DEC16/34→`DECFLOAT(16|34)`, TIME/TIMESTAMP (with/without TZ), NUMERIC/DECIMAL via precision/scale (`NUMERIC(p,s)`), BLOB→`BLOB SUB_TYPE {n} SEGMENT {s}` (default subtype/segment omitted canonically), arrays → `{element-type} [1:3, 0:4]` from `Bounds` (lower:upper, comma-separated, brackets with the element type first). BOOLEAN, DOUBLE, FLOAT, INTEGER, BIGINT, SMALLINT, DATE, TIME bare.
- [ ] Steps 1–5 as Task 18. Tests: every type class above (one row each), a domain with DEFAULT + NOT NULL + CHECK + COLLATE combined, an array domain `[1:3, 0:4]`, a TEXT domain with charset, NULL-flag semantics per Task 15's record.
- Commit: `feat: domain ddl with the full type spelling`.

### Task 20: Tables + columns

**Files:** Create `src/FbDump/Ddl/Tables.cs`; Test `tests/FbDump.Tests/Ddl/TablesTests.cs`

**Interfaces:** `static IReadOnlyList<Artifact> Table(TableRecord t, IReadOnlyList<ColumnRecord> columns, DdlContext ctx)` — ONE artifact:
```
CREATE TABLE {name} (
  {col} {type}[ DEFAULT {src}][ NOT NULL][ COLLATE {c}][ COMPUTED BY ({src})],
  ...
)[
  GLOBAL TEMPORARY
][
  ON COMMIT PRESERVE ROWS|DELETE ROWS]
```
- GTT record (relation type 4/5) → `CREATE GLOBAL TEMPORARY TABLE ... ON COMMIT {DELETE|PRESERVE} ROWS`; external table (relation has external path) → `CREATE TABLE {name} EXTERNAL [FILE] '{path}' (...)`; `SQL SECURITY DEFINER|INVOKER` → a separate `ALTER TABLE {name} ALTER {COLLATE?} SQL SECURITY …` artifact (phase TABLE_ALTER) — match the Python tool's separate-alter structure. Identity columns (FB4) → separate `ALTER TABLE {name} ALTER {col} SET GENERATED ALWAYS` (+ `SET INCREMENT BY {n}` when ≠ default? match the record) artifacts (phase TABLE_ALTER).
- Column type spelling = Task 19's `DataTypeInfo` speller (shared helper — extract from Task 19 into a `TypeSpeller` used by both).
- NOT NULL: from `ColumnRecord.NotNull` (the catalog's own flag), never from synthetic constraint rows.
- [ ] Steps as usual; tests: plain table (2 cols, one NOT NULL, one default), GTT both modes, external table, computed column, identity alters, SQL SECURITY alter, collate on a column, long-table formatting (one line per column, trailing comma discipline, closing `)` placement pinned).
- Commit: `feat: table ddl with identity, security and gtt forms`.

### Task 21: Constraints + indices

**Files:** Create `src/FbDump/Ddl/Constraints.cs` (+ indices in the same file or `Indices.cs`); Test `tests/FbDump.Tests/Ddl/ConstraintsTests.cs`

**Interfaces:**
- Constraints (phase per kind: KEY, CHECK, FOREIGN_KEY): PK `ALTER TABLE {t} ADD CONSTRAINT {c} PRIMARY KEY ({cols})`; UNIQUE likewise; CHECK `ALTER TABLE {t} ADD CONSTRAINT {c} CHECK ({source})` (source verbatim fragment); FK `ALTER TABLE {t} ADD CONSTRAINT {c} FOREIGN KEY ({cols}) REFERENCES {p} ({pcols})[ ON DELETE {rule}][ ON UPDATE {rule}]` — rules from the ref record (CASCADE/SET NULL/SET DEFAULT/NO ACTION — emit only when not the engine default NO ACTION? PIN: emit always, canonical), with quoted segments.
- Indices (phase INDEX / INDEX_STATE): `CREATE [UNIQUE] INDEX {name} ON {table} ({cols})` + ` WHERE {condition}` for FB5 partial; descending segments if the record carries direction (verify-live); expression indices: `CREATE INDEX {name} ON {table} COMPUTED BY ({source})`; inactive → additional `ALTER INDEX {name} INACTIVE` artifact (phase INDEX_STATE) after the create.
- [ ] Tests: PK multi-column, UNIQUE, CHECK with a quote in the source, FK with both rules + partner segments, expression index, partial index, inactive index (two artifacts), not-null synthesis NOT re-emitted (the column carries it).
- Commit: `feat: constraint and index ddl`.

### Task 22: Routines (procedures, functions, UDR, stubs)

**Files:** Create `src/FbDump/Ddl/Routines.cs`; Test `tests/FbDump.Tests/Ddl/RoutinesTests.cs`

**Interfaces:**
- Procedure: header rebuilt from params — `( IN a INTEGER DEFAULT 1, OUT b VARCHAR(10) )`? PIN the parameter spelling: `{dir} {name} {type}[ DEFAULT {src}]` where dir = `IN`/`OUT`/`INOUT` per the record (Firebird procedures: input params bare in the taking-list, outputs in RETURNS). Canonical: `CREATE OR ALTER PROCEDURE {name}[ ({inputs})][\nRETURNS ({outputs})]\nAS\n{body}` — body = the record's source with a leading `AS` stripped (T17 fact: sources start with `AS`) — phase ROUTINE. UDR procedure (engine set): same header + `\nEXTERNAL NAME '{module!entry}'\nENGINE {engine}` — no body — phase ROUTINE_STUB (a UDR's only statement IS the stub).
- Function: `CREATE OR ALTER FUNCTION {name}[ ({args})]\nRETURNS {type}\n[DETERMINISTIC]\nAS\n{body}` — DETERMINISTIC when flagged; UDR variant as procedures.
- Stubs (script mode only): `Stub(bool on)` — when on, every PSQL routine ALSO emits a header artifact with `BEGIN END` body (phase ROUTINE_STUB) before its real body artifact; UDR/external routines never stub (their create is already header-only). PIN: stub path = same header, body `BEGIN END`.
- Packaged routines are NOT in the top-level collections (Task 15 filtered) — packages carry their own header/body sources (Task 23).
- [ ] Tests: procedure with in/out params + defaults (the `=1` no-space quirk comes through the strip — pin the spelled `DEFAULT 1`), deterministic function, UDR procedure + function (EXTERNAL NAME shape), stub on/off, a body containing `''` escapes, a body with `BEGIN END` empty.
- Commit: `feat: routine ddl with udr and stub forms`.

### Task 23: Views, packages, triggers

**Files:** Create `src/FbDump/Ddl/ViewsPackagesTriggers.cs`; Test `tests/FbDump.Tests/Ddl/ViewsPackagesTriggersTests.cs`

**Interfaces:**
- View: `CREATE OR ALTER VIEW {name}[ ({col names})] AS\n{source}` (source = the record's trimmed view source; column list from the view's columns — Task 15 carried them; phase VIEW) + comments on the view + its columns.
- Package: header `CREATE OR ALTER PACKAGE {name} AS\n{header source}` (phase ROUTINE_STUB — a package header is a stub for its body) + body `RECREATE PACKAGE BODY {name} AS\n{body source}` (phase ROUTINE); `SqlSecurity` → `SQL SECURITY DEFINER|INVOKER` clause right after the package name (null = omit, FB3) + comments.
- Trigger: header rebuilt from the decoded record — DML: `CREATE OR ALTER TRIGGER {name} {ACTIVE|INACTIVE} {type-string}[ POSITION {seq}] FOR {relation}\n{source}` (type-string from the Task 15 decode, e.g. `BEFORE INSERT OR UPDATE`; POSITION only when ≠ 0 — PIN); DDL: `CREATE OR ALTER TRIGGER {name} {ACTIVE|INACTIVE} {ddl-type-string}\n{source}` (e.g. `BEFORE ANY DDL` / per-event); database: same with STATEMENT suffix per firebird-lib's strings; UDR trigger: header + `EXTERNAL NAME ... ENGINE ...` (no body). Phase: TRIGGER for DML, TRIGGER_DDL for DDL/database. Sources have the leading `AS` stripped.
- [ ] Tests: DML BEFORE INSERT / AFTER UPDATE OR INSERT (declared-order decode from Task 15) / with POSITION 3 / INACTIVE / UDR trigger / DDL trigger (per-event + ANY) / database trigger / view with column list / package DEFINER with body.
- Commit: `feat: view, package and trigger ddl`.

**Controller rulings after the Task 23 review (2026-12-01, Approved) — these supersede the pinned text above where they differ:**

- **`ON {relation}`, not `FOR {relation}`** — the pinned events-then-`FOR` shape is not a parse.y production (`FOR` exists only in the legacy relation-first form). The shipped `…[ POSITION n] ON {relation}` is the only order carrying both POSITION and a relation (4.0.4 and 5.0.3 identical). A later reader must NOT "fix" this back to `FOR`.
- **DDL/database trigger event strings** — per-event DDL and `ANY DDL STATEMENT` carry `STATEMENT` (it belongs to `trigger_ddl_type`'s ANY form); database triggers (`CONNECT`/`DISCONNECT`/`TRANSACTION START`) carry NO `STATEMENT`. The dispatch's "database triggers append STATEMENT" was inverted.
- **`SQL SECURITY` on triggers is emitted** (after `ON`, before `AS`) — absent from the original pin but present in the grammar and the seed; omitting it would silently flip INVOKER to DEFINER on restore (invisible to the round-trip gate: NULL → omitted → NULL).
- **The AS-strip is guarded** (`Source.SaysAs`, word-boundary) instead of a literal `text[2..]` — accepted; on engine data the two coincide, the guard only protects hand-built records.
- **`Source.Stored` folds CRLF/CR → LF for view/package sources too** — accepted (the `\n`-only hard rule wins over "verbatim").
- **DDL-trigger ordering limitation documented, reorder deferred to Phase 4**: `Phase.TriggerDdl` sits before `Comment`/`Grant`, so an `ANY DDL STATEMENT` trigger created by the script fires on the script's own COMMENT/GRANT tail. The plan's "dead last" meant definitions only. The fix-round adds the documentation note; moving the frozen phase value is a Phase 4 writer decision (needs an ADR: naive reorder would put a DDL trigger's own comments ahead of its definition).

### Task 24: Database preamble, Collector, `--list`, self-goldens, isql round-trip

**Files:** Create `src/FbDump/Ddl/DatabasePreamble.cs`, `src/FbDump/Ddl/Collector.cs`, `src/FbDump/ListCommand.cs` (or in Cli); Test `tests/FbDump.Tests/Ddl/{DatabasePreambleTests,CollectorTests,ListTests}.cs`

**Interfaces:**
- Preamble: `SET SQL DIALECT {n}` (phase DIALECT) + `-- Default character set: {cs}` comment artifact (phase DIALECT) + `ALTER CHARACTER SET ...` for changed defaults (phase CHARACTER_SET, via the Task 18 rule over ALL charsets) + database-level grants (`GrantRenderer.RenderDatabaseGrants`, phase GRANT) — ordered by phase for the script.
- `Collector`: walks the snapshot in canonical category order, calls the generators, groups artifacts per file path, detects path collisions case-insensitively (ToLowerInvariant per ADR-0002) → collision = failure (exit-3 territory in Phase 4; here: a `CollectorException` with both paths). Produces `IReadOnlyList<(string Path, string Content)>` — content = the artifacts' rendered text joined per `Render` (statements per file, not phase-sorted).
- `--list` groundwork: `(type, name)` pairs sorted by category order then ordinal name — the CLI wiring stays Phase 4; the pure function lands here.
- Self-goldens: dump the live fixture DB (`tools/live-check`, DBs already seeded) via the real stack → pin `CatalogSnapshot`-derived artifacts per category as committed fixtures ONCE (self-goldens, ADR-0002: 2.0 is canonical). Any later byte change = reviewed change.
- **isql round-trip (the exit gate):** apply the assembled script of the fixture DB to a fresh empty DB via isql → run `ReadAll` + full artifact generation on it → the second dump's artifacts must equal the first's (the known documented limits — computed column referencing another table, view-on-view — are the only allowed diffs, and the fixture avoids them by design).

- [ ] Steps: preamble tests (dialect, charset comment, changed-collation rule over all charsets, DB grants) → Collector tests (grouping, order, collision) → list function tests → live: goldens + round-trip.
- [ ] Commit(s): `feat: database preamble and collector`, `feat: list command data`, `test: self-goldens and the isql round-trip`.

## Phase 3 exit criteria

- Full suite green, build 0 warnings, AOT clean; generators cover all 16 collections + preamble.
- Self-goldens committed for the fixture DB.
- **isql round-trip passes** on the fixture DB (dump → apply → re-dump → equal artifacts), with only the documented limits.
- `--list` data function ready for Phase 4's CLI wiring; no writer/CLI changes (Phase 4).

## Live facts and S0 gaps carried into this phase (from tools/live-check/phase2-live-facts.md)

- Trigger sources start with `AS`; body = source minus the leading `AS` (strip once, trimmed).
- Expression indices have no segment rows; identity generators are excluded; `RDB$INITIAL_VALUE` defaults to 1 (not 0); metadata text is UTF8 everywhere on 5.0; arrays: bounds exist on inline columns via engine-generated domain names; PSQL array parameters don't exist on 5.0.
- S0 seed gaps to close this phase: trigger on a view, self-referencing and circular FKs, a non-standard BLOB subtype, `LC_COLL` used on a column, the strict-decode fallback live repro (binary-written WIN1251 metadata).
