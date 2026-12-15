# Changelog

All notable, user-facing changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/).

The changelog starts at **2.0.0** — the release in which the native C# `fb-dump`
replaced the published Python 1.x line outright. The Python history lives on the
`python-1x-legacy` branch and at the v1.x tags, not in this file. Every known
output difference of 2.0 against 1.x is accounted in the parity evidence
preserved at the v2.0.0 tag; see the
[2.0.0 release notes](docs/release/v2.0.0.md).

## [2.2.1] — 2026-12-15

### Fixed

- `fb-dump --help`, `--version` and `--print-layout` — and every command line that is refused — no
  longer ask for a password on an interactive terminal. The prompt was resolved at process start,
  before the command line was read, so even looking up the usage asked `ISC_PASSWORD:` first, and a
  terminal whose input closes hung the run on a question it never needed to ask. The password is
  asked only when the run resolves its connection settings — after every earlier decision has had
  its say: the filters and the `--out` precheck are decided before the settings now, and an unknown
  `--charset`/`--fallback-charset` is refused with the other settings, before the Connecting line.

## [2.2.0] — 2026-12-11

### Added

- The computed columns' apply order: fb-dump reads the engine's own `RDB$DEPENDENCIES` rows and
  orders the tables so a computed read stands behind its read table — the name order wherever
  nothing forces a move. What no order can take (the read partner outside the dump or a view; a
  computed-columns loop, which falls back to the name order whole) is warned about at dump time,
  per reference and per loop (ADR-0005).
- Five RIDs ship from this release: `osx-x64` (cross-compiled on the arm64 macOS runner) and
  `linux-arm64` (the free arm64 ubuntu runner) join the three. The Homebrew formula and the winget
  manifests are prepared in `packaging/` — the tap repository
  and the winget-pkgs pull request are the publish steps.
- The per-project config file, `fb-dump.toml`: connection defaults (`database`, `user`, `role`,
  `charset`, `isolation`, `fallback-charset`, `layout`) found walking up from the current directory
  or named by `--config`. The command line beats the environment beats the file; the password has no
  key there — a file meant to be committed cannot carry one — and unknown keys or non-string values
  are refusals, never guesses (ADR-0006).

### Changed

- The one-letter abbreviation `--c` — previously the unique prefix of `--charset` — became
  ambiguous with the config file's `--config` and is refused: spell `--ch` or `--co` (ADR-0006).

## [2.1.0] — 2026-12-11

### Added

- `--include PATTERN` / `--exclude PATTERN`: shell-glob filters over object names — case-insensitive
  (`pay*` hits `PAYROLL`), `*`, `?`, `[a-z]`/`[!a-z]` classes, repeatable, exclude always winning,
  a `type/PATTERN` prefix scoping a pattern to one category. `--list` is the dry run of the same
  selection; a pattern matching nothing warns once; a selection keeping nothing on a database that
  has objects is `[ERROR] nothing to write …` and exit 3 (ADR-0004).
- An interactive terminal is asked for the password with the echo off when
  `ISC_PASSWORD` is unset; a redirected input behaves exactly as before, and
  there is still no password flag — it cannot leak through `ps`.
- The documentation site is available in Russian: a `/ru/` section with all six
  pages translated, a language switcher in the site header, and a Russian
  `README.ru.md` alongside the English original. The README also shows the CI
  badge for the three-OS matrix.
- Contributor files: `CONTRIBUTING.md` (setup, the rules the code obeys, the
  commit style), `SECURITY.md` (the private reporting channel, the scope split
  against the engine and the provider), GitHub issue forms and a pull-request
  template; the README links all of them.

### Changed

- **The license is MIT** (© deliciousNesquik), superseding PolyForm Noncommercial
  1.0.0 from this release forward. The released 2.0.0 keeps the license it shipped
  under, and the IDPL note for `FirebirdSql.Data.FirebirdClient` is unchanged.
  Recorded as ADR-0001's third amendment.
- `--type TYPE` given alone — without names — now dumps just that category; it
  used to be a usage error, while `--list --type TYPE` already worked this way.
  The two-letter abbreviation `--i` became ambiguous (`--include`/`--isolation`)
  and is refused: spell `--iso` or `--in` (ADR-0004).

### Fixed

- The NativeAOT publish died under SDK 10.0.405 (the 2026-12-08 security release)
  on every OS: the `KnownILCompilerPack` pin moved to 10.0.16 — a pin older than
  the SDK's own band mixes the runtime packs and fails with "Overriding
  System.Private.CoreLib.dll with a newer version is not supported".

### Removed

- `tools/parity` retired from the tree to the v2.0.0 tag (ADR-0002 amendment):
  the fixture parity it ran was a one-time release proof, not a standing test —
  the goldens are the contract. Restore with `git worktree add <dir> v2.0.0`
  should a future output change ever need re-verification against 1.x. The
  fixture-coverage gaps it documented moved into `AGENTS.md`.

## [2.0.0] — 2026-12-03

The first release of the native C# tool, and the succession release: fb-dump 2.0
replaces the published Python 1.x line outright — the same command surface,
modes, exit codes, layout presets and manifest format; the output is canonical —
deterministic and self-consistent across 2.0 runs — not byte-identical to 1.x.
Full notes: [docs/release/v2.0.0.md](docs/release/v2.0.0.md).

### Added

- `fb-dump`: a live Firebird 3/4/5 catalog to SQL — one `.sql` file per object in
  a git-friendly tree plus the `.fb-dump.toml` manifest, or one ordered apply
  script on stdout.
- Single-file native binaries (`linux-x64`, `osx-arm64`, `win-x64`): no .NET
  runtime to install, no Firebird client library — the wire protocol is managed.
- `--isolation` (`read-committed` | `read-consistency` | `snapshot`) — read-only
  and NO WAIT at every level; `--fallback-charset` for mixed-encoding legacy
  databases; `--allow-partial`, `--force`, `--type`/`--list` selection.
- Deterministic, self-consistent output across runs; layout presets `numbered`,
  `plain`, `flat` or a TOML layout file; targeted export into an existing tree
  through the tree's own manifest.

### Changed

- The version starts at **2.0.0** because the C# tool replaces 1.x rather than
  standing beside it (ADR-0002's amended decision). The first 2.0 dump of an
  existing 1.x tree is a one-time full diff; the manifest format is unchanged and
  trees written by 1.x stay readable.

[Unreleased]: https://github.com/deliciousNesquik/firebird-dump-schema/compare/v2.2.1...HEAD
[2.2.1]: https://github.com/deliciousNesquik/firebird-dump-schema/compare/v2.2.0...v2.2.1
[2.2.0]: https://github.com/deliciousNesquik/firebird-dump-schema/compare/v2.1.0...v2.2.0
[2.1.0]: https://github.com/deliciousNesquik/firebird-dump-schema/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/deliciousNesquik/firebird-dump-schema/releases/tag/v2.0.0
