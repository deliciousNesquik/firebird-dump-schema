# AGENTS.md

`fb-dump` is a native C# CLI (`src/FbDump`, .NET 10, published with NativeAOT) that reads a live Firebird 3/4/5 catalog and writes the schema as one `.sql` file per object. It replaces the Python 1.x tool outright: same command surface, canonical — not byte-compatible — output. Decisions live in `docs/adr/`.

## Commands

```bash
dotnet build                                                   # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                    # the whole suite (Microsoft.Testing.Platform)
dotnet test -- --filter-class FbDump.Tests.RenderTests         # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FbDump -r osx-arm64 -p:PublishAot=true      # the native binary for one RID; no diagnostic allowed
```

A filter that matches nothing exits 8. Run the whole suite before a commit, never a filter alone.

## Hard rules

- **Output lines end in an explicit `\n`** — never `Environment.NewLine`, `WriteLine` or `AppendLine`. No BOM and no `\r` in anything fb-dump writes.
- **Every number in output uses `CultureInfo.InvariantCulture`** — no locale formatting.
- **Names are compared and sorted ordinally** — `StringComparer.Ordinal` / `StringComparison.Ordinal`; never the default, culture-aware comparer.
- **Firebird transactions are read-only and NO WAIT** — begin every transaction with explicit options (`Read | ReadCommitted | RecVersion | NoWait` + the isolation the user chose, through `CatalogConnectionFactory.TransactionFactory`). The provider's parameterless begin builds a WRITABLE transaction: only the `Read` flag gives read-only, and only the isolation flags decide what the run sees. Never call `BeginTransaction()` without options.
- **Exit codes**: `0` success, `1` infrastructure failure, `2` usage error, `3` incomplete result (one skipped object discards a full dump). stdout carries data only; every diagnostic is a `[TAG] message` line on stderr.
- **Tests run serially** because `Log` is static state. Every test class that touches it, itself or through `Cli.Run`, holds a `LogScope` per test (`tests/FbDump.Tests/Support/LogScope.cs`): a field initializer opens it, `Dispose` restores the writer and the level.
- **`tests/Fixtures/` holds 1.x manifests**: parsing input, never byte fixtures. They carry `-text` in `.gitattributes`, so git never touches their bytes.
- **Commits carry no AI mentions** — no `Co-Authored-By`, no "generated with". Conventional commit, subject states what changed (descriptive is fine — "feat: argument parsing and validation" is the house style), body says why.

## Known restore limits

- **DDL triggers fire on the script's own tail.** `Phase.TriggerDdl` (19) precedes Comment (20) and
  Grant (21), so an `ANY DDL STATEMENT` trigger the script creates fires on the script's own
  COMMENT/GRANT statements that follow. When restoring into a live system, keep dumped DDL triggers
  INACTIVE — fb-dump writes them as the catalog keeps them, so edit the script. A full reorder is a
  Phase 4 writer decision (the naive one puts a DDL trigger's own comment ahead of its definition;
  ADR to follow).
