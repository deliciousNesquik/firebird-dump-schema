# Contributing to firebird-dump-schema

Issues and pull requests are welcome. For larger changes, please open an issue
first to discuss the direction; smaller fixes can go straight to a PR. Questions
belong in [GitHub issues](https://github.com/deliciousNesquik/firebird-dump-schema/issues)
too. Before contributing, read the [Code of Conduct](CODE_OF_CONDUCT.md) — no
change is accepted if its rules are violated.

## Setup

The [.NET 10 SDK](https://dotnet.microsoft.com/download) plus the NativeAOT
toolchain for your OS — the Xcode command line tools on macOS, clang on Linux,
the Visual Studio "Desktop development with C++" workload on Windows. Only the
publish step needs the toolchain; build and test run anywhere the SDK does.

```bash
dotnet build                                                   # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                    # the whole suite, runs serially
dotnet test -- --filter-class FirebirdDumpSchema.Tests.RenderTests   # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FirebirdDumpSchema -r <rid> -p:PublishAot=true    # the native binary; no diagnostic allowed
```

A filter that matches nothing exits 8. Run the whole suite before you claim
done — a passing filter alone does not count.

## The rules the code obeys

These are contracts, not style preferences; the suite and the CI matrix enforce
them:

- **The output contract.** Every line ends in an explicit `\n` — never
  `Environment.NewLine`, `WriteLine` or `AppendLine`; no BOM and no `\r` in
  anything fb-dump writes. Every number is formatted in
  `CultureInfo.InvariantCulture`. Names are compared and sorted with
  `StringComparer.Ordinal`.
- **Transactions.** Every Firebird transaction is read-only and NO WAIT, begun
  with explicit options through `CatalogConnectionFactory.TransactionFactory`.
  The provider's parameterless begin builds a WRITABLE transaction — never call
  `BeginTransaction()` without options.
- **Goldens are byte fixtures.** `tests/Fixtures/goldens/` is the committed dump
  of the live fixture database: any byte that changes there is a reviewed
  change, never regenerated in passing. The 1.x manifests beside them are
  parsing input and carry `-text` in `.gitattributes`; `.editorconfig` exempts
  the directory — editors must not "fix" fixtures.
- **Tests run serially** because `Log` is static state. Every test class that
  touches it, itself or through `Cli.Run`, holds a `LogScope` per test (see
  `tests/FirebirdDumpSchema.Tests/Support/LogScope.cs`).
- **Pinned dependency bumps are reviewed changes, not routine updates.** Tests
  read the provider's internals by name and pin Tomlyn's diagnostics on purpose;
  a bump that changes them fails the build by design. Explain the bump in the PR.

## Commit and pull-request style

Conventional Commits: the subject states what changed ("feat: argument parsing
and validation" is the house style), the body says why. Commits carry no AI
mentions — no `Co-Authored-By`, no "generated with". One subject per PR, small
enough to review; the PR template carries the checklist.

By opening a pull request you agree that your contribution is licensed under
the repository's [MIT license](LICENSE.md).

## Documentation

- The terms the docs, the code and the ADRs use are fixed in
  [GLOSSARY.md](GLOSSARY.md) — use them, and extend them when you name a new
  concept.
- User-visible changes update `README.md` and the docs site (`docs/`, Astro +
  Starlight: `cd docs && npm ci && npm run build`).
- Significant design decisions are recorded as ADRs in `docs/adr/` — context,
  decision, consequences — rather than in commit bodies alone.

## Reporting security issues

Please do not open a public issue for a vulnerability — see
[SECURITY.md](SECURITY.md) for the private channel.
