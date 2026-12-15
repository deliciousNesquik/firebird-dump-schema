# AGENTS.md

`firebird-dump-schema` is a native C# CLI (`src/FirebirdDumpSchema`, .NET 10, published with NativeAOT) that reads a live Firebird 3/4/5 catalog and writes the schema as one `.sql` file per object; its command and binary are `fb-dump` (`FirebirdDumpSchema` is only the project and namespace name). It replaces the Python 1.x tool outright: same command surface, canonical — not byte-compatible — output. The shipped version is 2.2.0 — the 2.0.0 succession number was ADR-0002's amended decision: 2.0 replaced 1.x rather than standing beside it. Decisions live in `docs/adr/`; the terms the docs, code and ADRs use are fixed in `GLOSSARY.md`.

## Commands

```bash
dotnet build                                                   # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                    # the whole suite (Microsoft.Testing.Platform)
dotnet test -- --filter-class FirebirdDumpSchema.Tests.RenderTests         # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true      # the native binary for one RID; no diagnostic allowed
cd docs && npm ci && npm run build                                         # the Astro/Starlight docs site; docs.yml builds and deploys it to GitHub Pages
```

A filter that matches nothing exits 8. Run the whole suite before a commit, never a filter alone. The live gate runs against the private Firebird server (port 30550); its recipe is `tools/live-check/README.md`. The release gate (build → suite → AOT publish → parity harness → the bite proofs) ran at phase 5's close and is finished; the parity harness retired to the v2.0.0 tag — its recipe and evidence (`tools/parity/phase5-gate-2026-12-03.txt`) live there, restored by `git worktree add <dir> v2.0.0`. The push and everything after it is `docs/release/cutover.md`.

## Hard rules

- **Output lines end in an explicit `\n`** — never `Environment.NewLine`, `WriteLine` or `AppendLine`. No BOM and no `\r` in anything fb-dump writes.
- **Every number in output uses `CultureInfo.InvariantCulture`** — no locale formatting.
- **Names are compared and sorted ordinally** — `StringComparer.Ordinal` / `StringComparison.Ordinal`; never the default, culture-aware comparer.
- **Firebird transactions are read-only and NO WAIT** — begin every transaction with explicit options (`Read | ReadCommitted | RecVersion | NoWait` + the isolation the user chose, through `CatalogConnectionFactory.TransactionFactory`). The provider's parameterless begin builds a WRITABLE transaction: only the `Read` flag gives read-only, and only the isolation flags decide what the run sees. Never call `BeginTransaction()` without options.
- **Exit codes**: `0` success, `1` infrastructure failure, `2` usage error, `3` incomplete result (without `--allow-partial` one skipped object discards a full dump; with it the incomplete result is written and the exit stays 3). stdout carries data only; every diagnostic is a `[TAG] message` line on stderr.
- **Tests run serially** because `Log` is static state. Every test class that touches it, itself or through `Cli.Run`, holds a `LogScope` per test (`tests/FirebirdDumpSchema.Tests/Support/LogScope.cs`): a field initializer opens it, `Dispose` restores the writer and the level.
- **`tests/Fixtures/` holds 1.x manifests and 2.0's self-goldens** (under `goldens/`): the manifests
  are parsing input, never byte fixtures, and carry `-text` in `.gitattributes`, so git never touches
  their bytes; the goldens are the committed dump of the live fixture database — byte fixtures, and
  any byte that changes in them is a reviewed change, never regenerated in passing. `.editorconfig`
  exempts them too — editors must not "fix" their line endings or whitespace.
- **`InvariantGlobalization=false` is deliberate** (`Directory.Build.props`): fb-dump renders Unicode
  identifiers, so it needs full ICU — do not switch it to invariant mode; on hosts without libicu the
  answer is `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` at run time, which changes no bytes.
- **Pinned dependency bumps are reviewed changes, not routine updates.** `CatalogConnectionFactoryTests`
  reads FirebirdClient's internal character-set table by its private field name and `LayoutTomlTests`
  pin Tomlyn 2.11.1's diagnostic wording and positions — a bump that changes either fails the build by
  design. The csproj's `NoWarn` (IL2104/IL3053/IL3000) exists because FirebirdClient 10.3.4 ships no
  AOT/trim annotations — re-check the assembly of whatever version a bump lands. The
  `KnownILCompilerPack` pin (10.0.15) dodges a GHSA in the compiler pack the pinned SDK resolves
  (NU1903 fails restore under `TreatWarningsAsErrors`); remove it once the SDK resolves a patched pack.
- **Commits carry no AI mentions** — no `Co-Authored-By`, no "generated with". Conventional commit, subject states what changed (descriptive is fine — "feat: argument parsing and validation" is the house style), body says why.

## Known restore limits

The user-facing statement of these limits: `docs/applying-the-script.md`.

- **DDL triggers do not fire on the script's tail.** Firebird does not fire DDL
  triggers for `COMMENT ON`, `GRANT`, `REVOKE`, or `ALTER DATABASE`
  (doc/sql.extensions/README.ddl_triggers.txt, identical at 3.0/4.0/5.0), and
  phases 20–21 (Comment, Grant) carry nothing else. An `ANY DDL STATEMENT`
  trigger the script creates therefore sees only the `CREATE OR ALTER TRIGGER`
  statements of the DDL/database triggers that follow it within phase 19.
  Decided in ADR-0003: the phase stays; the residual is exactly the creation of
  the DDL and database triggers that follow a DDL trigger in ordinal order
  within phase 19 — nothing else fires them. `isql -nodbtriggers`
  (owner/SYSDBA) applies the script with no database trigger firing.
- **A computed column that calls a PSQL routine cannot apply.** `COMPUTED BY`
  is emitted in `Phase.Table` (8), before `Phase.RoutineStub` (11), and Firebird
  resolves the function at CREATE TABLE time — a routine that does not exist
  yet is a refusal. No ALTER path preserves the column's position, so the
  create cannot be deferred or patched afterwards. The fixture avoids such a
  column by design.
- **A computed column referencing another table is ordered by the engine's dependency rows, and the fixture now carries the pair.** `RDB$DEPENDENCIES` (a `tables`-collection query, ADR-0005) drives a stable topological order — the name order wherever no dependency forces a move — and the warnings name every case the order cannot take: the partner outside the dump or a view, and a loop (which falls back to the name order whole). The fixture's pair is `LC_DEP_A` reading `LC_DEP_Z`, spelled backwards; the goldens carry the pair since the 2026-12-15 live gate — `LC_DEP_Z` dumped before `LC_DEP_A`, the script applied to a fresh 5.0.3 database with 0 SQLSTATE in both DDL-trigger modes, the re-dumps byte-equal. A computed column that calls a PSQL routine still cannot apply, and stays silent — the routine-reference warnings are ADR-0005's declared follow-up.
- **A view over another view may re-dump unequal.** The plan's round-trip
  limit: what the re-dumped view spells depends on the underlying view's
  engine-assigned ordinal column names, so the second dump can differ from the
  first with nothing wrong on either side. The fixture avoids one by design.
- **A package whose header was altered after its body was written is dumped
  as stored, with a warning.** The engine sets `RDB$VALID_BODY_FLAG` false on
  every header ALTER — it says "altered since the body was written", not
  "body does not match": a `RECREATE PACKAGE BODY` is refused only where the
  header changed a routine signature or added one (cited from the Firebird
  engine's own source, `PackageNodes.epp` — not a file in this repo). The
  body is dumped with an apply warning naming the package
  (ViewsPackagesTriggers); a NULL flag means no body at all — `DROP PACKAGE
  BODY` nulls the source — so nothing is dumped for it.

## Carried items, at phase 5's close

The phase plans (`docs/history/plans/`) carried open items forward; at the
phase 5 exit gate (2026-12-03) all but one are closed:

- Closed — symlinked-ancestor canonicalization: the writer resolves the current
  directory's ancestors before comparing it with the target (`Writer.cs`),
  pinned by `WriterTests.The_directory_under_a_symlinked_ancestor_holding_the_current_directory_is_rebuilt_in_place`
  (the `/tmp` → `/private/tmp` alias case).
- Closed — Windows coverage and the Firebird 3 catalog shapes: `ci.yml` runs the
  whole suite on real Windows on every push, and the Firebird 3 query shapes are
  the `*Firebird3` constants (`Catalog/Queries.cs`), pinned by `QueriesTests` and
  `CatalogReaderTests`.
- **Still open, soak/future work — the strict-decode seed gap**: no SQL on 5.0.3
  writes metadata bytes that are not text in the connection's character set
  (`tools/live-check/phase2-live-facts.md`, finding 6), so the gap cannot be
  produced by any seed, and its live proof needs an older-engine or
  binary-written database. A real-schema soak with a meta-mcp cross-check is
  the work that would meet it.
- **Still open, one-time owner check — the `RDB$DEPENDENCIES` shape on
  engines older than 5**: the computed-columns order is live-proven on 5.0.3
  (2026-12-15 gate); a real Firebird 3.0/4.0 database has not shown its
  dependency rows yet. One isql query against any 3.0/4.0 database settles it
  (does a `COMPUTED BY` column carry rows naming the read table and fields in
  `RDB$DEPENDENCIES`, the same shape ADR-0005's query reads).
- **Also never covered by the fixture pair** (soak/future work; the parity
  fixture retired with the harness and is preserved at the v2.0.0 tag):
  **package-body staleness** — no seed alters a package header after its body
  was written (`RDB$VALID_BODY_FLAG` false), though 2.0 dumps such a package
  as stored with a warning; and **unknown-grantee privilege rows** — grants
  whose grantee or grantor is a system object neither the 1.x oracle nor 2.0
  dumps ("Privileges on N object(s) not in the dump (system objects) were not
  written") — both skip them alike, so a difference there cannot surface.
