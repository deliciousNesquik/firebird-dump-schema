# AGENTS.md

`firebird-dump-schema` is a native C# CLI (`src/FirebirdDumpSchema`, .NET 10, published with NativeAOT) that reads a live Firebird 3/4/5 catalog and writes the schema as one `.sql` file per object; its command is `fb-dump`. It replaces the Python 1.x tool outright: same command surface, canonical — not byte-compatible — output. The shipped version is 2.0.0, the succession ADR-0002's amended decision names. Decisions live in `docs/adr/`.

## Commands

```bash
dotnet build                                                   # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                    # the whole suite (Microsoft.Testing.Platform)
dotnet test -- --filter-class FirebirdDumpSchema.Tests.RenderTests         # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true      # the native binary for one RID; no diagnostic allowed
uv run --with pytest pytest tools/parity                                   # the parity harness's suite (the oracle runs as a subprocess, never imported)
```

A filter that matches nothing exits 8. Run the whole suite before a commit, never a filter alone. The live gate and the differential harness run against the private Firebird server (port 30550): the recipes are `tools/live-check/README.md` and `tools/parity/README.md` — the phase 5 exit gate's recipe (build → suite → AOT publish → harness → the bite proofs) is the parity README's, and its evidence is `tools/parity/phase5-gate-2026-12-03.txt`. The push and everything after it is `docs/release/cutover.md`.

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
  any byte that changes in them is a reviewed change, never regenerated in passing.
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
- **A computed column referencing another table cannot apply.** The plan's
  round-trip limit: the partner table is created later in the walk (tables are
  ordinal within the category), and the expression needs it in place. The
  fixture avoids one by design.
- **A view over another view may re-dump unequal.** The plan's round-trip
  limit: what the re-dumped view spells depends on the underlying view's
  engine-assigned ordinal column names, so the second dump can differ from the
  first with nothing wrong on either side. The fixture avoids one by design.
- **A package whose header was altered after its body was written is dumped
  as stored, with a warning.** The engine sets `RDB$VALID_BODY_FLAG` false on
  every header ALTER — it says "altered since the body was written", not
  "body does not match": a `RECREATE PACKAGE BODY` is refused only where the
  header changed a routine signature or added one (PackageNodes.epp). The
  body is dumped with an apply warning naming the package
  (ViewsPackagesTriggers); a NULL flag means no body at all — `DROP PACKAGE
  BODY` nulls the source — so nothing is dumped for it.

## The carried ledger, at phase 5's close

The phase plans (`docs/history/plans/`) carried open items forward; at the
phase 5 exit gate (2026-12-03) nothing is carried open any more:

- ~~**Symlinked-ancestor canonicalization**~~ → closed: the writer resolves the
  current directory's ancestors before comparing it with the target
  (`Writer.cs`), pinned by `WriterTests.The_directory_under_a_symlinked_ancestor_holding_the_current_directory_is_rebuilt_in_place`
  — the `/tmp` → `/private/tmp` alias case.
- ~~**Windows cwd cases live; Firebird 3/4 catalog forms**~~ → closed: `ci.yml`'s
  3-OS matrix is configured to run the whole suite on real Windows on every
  push — the first push is its first run — and the Firebird 3 shapes are the
  `*Firebird3` queries (`Catalog/Queries.cs`), pinned by `QueriesTests` and
  `CatalogReaderTests`.
- **The strict-decode seed gap stays soak/future work** — no SQL on 5.0.3 writes
  metadata bytes that are not text in the connection's character set
  (tools/live-check/phase2-live-facts.md, finding 6): the gap cannot be produced
  by any SQL seed on 5.0.3, and its live proof requires an older-engine or
  binary-written database (the parity fixture cannot carry it either —
  tools/parity/README.md, "What the fixture cannot cover"). Real-schema soak
  with a meta-mcp cross-check is the future work that would meet it.
