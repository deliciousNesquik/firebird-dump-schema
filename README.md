# firebird-dump-schema

**English** | [Русский](README.ru.md)

[![Latest release](https://img.shields.io/github/v/release/deliciousNesquik/firebird-dump-schema?sort=semver)](https://github.com/deliciousNesquik/firebird-dump-schema/releases)
[![CI](https://github.com/deliciousNesquik/firebird-dump-schema/actions/workflows/ci.yml/badge.svg)](https://github.com/deliciousNesquik/firebird-dump-schema/actions/workflows/ci.yml)
[![Downloads](https://img.shields.io/github/downloads/deliciousNesquik/firebird-dump-schema/total)](https://github.com/deliciousNesquik/firebird-dump-schema/releases)
[![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20macOS%20%7C%20Windows-blue)](#install)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE.md)
[![standard-readme compliant](https://img.shields.io/badge/readme%20style-standard-brightgreen.svg?style=flat-square)](https://github.com/RichardLitt/standard-readme)

Dump a Firebird schema as one .sql file per object — deterministic, atomic.

**A native C# command-line tool — `fb-dump` — that reads a live Firebird 3/4/5 database catalog and writes the schema out as SQL: one `.sql` file per object in a directory tree, or one ordered apply script on stdout.**

fb-dump is native and self-contained: .NET 10 published with NativeAOT — a single-file native executable per OS (`linux-x64`, `osx-arm64`, `win-x64`), no .NET runtime to install and no Firebird client library on the machine; the wire protocol is managed ([`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient)). One command, two artifacts: without `--out`, the whole schema as one script whose statement order applies against an empty database; with `--out`, a tree of one `.sql` file per object plus a `.fb-dump.toml` manifest — for reading, diffing, keeping in git and targeted refreshes.

It replaces the published Python 1.x tool outright: the same command surface, modes, exit codes, layout presets and manifest format. The output is canonical — deterministic and self-consistent across 2.0 runs — not byte-identical to 1.x ([ADR-0002](docs/adr/0002-no-parity-canonical-csharp.md)). Trees written by 1.x stay readable: the first 2.0 dump of an existing 1.x tree is a one-time full diff.

## Table of Contents

- [Security](#security)
- [Background](#background)
- [Install](#install)
  - [Prebuilt binaries](#prebuilt-binaries)
  - [Build from source](#build-from-source)
- [Usage](#usage)
  - [CLI](#cli)
  - [Applying the script](#applying-the-script)
- [Development](#development)
- [Maintainers](#maintainers)
- [Thanks](#thanks)
- [Contributing](#contributing)
- [License](#license)

## Security

fb-dump is safe by construction:

- Every transaction is **read-only and NO WAIT** — fb-dump never writes to your database and never blocks on a lock.
- A full dump is **all-or-nothing** unless `--allow-partial` says otherwise (the exit code stays `3`).
- The same database dumps to **the same bytes, every time**.

The password comes from `ISC_PASSWORD`; when it names none and the input is an interactive terminal, fb-dump asks for it with the echo off. It is never a command-line option, so it cannot leak into shell history or process listings, and a redirected input behaves exactly as before. The other connection settings also read environment variables (`FB_DATABASE`, `ISC_USER`, `FB_ROLE`, `FB_CHARSET`, `FB_ISOLATION`); see [Usage](#usage).

Every release carries `SHA256SUMS.txt` over its zips — verify before unpacking. The binaries carry no Developer ID signature and are not notarized (an ad-hoc local signature only); see [Install](#install).

## Background

fb-dump started as the Python 1.x tool and was rewritten in C# to dump the same `RDB$` catalog into SQL you can keep in git: readable per-object files, diffs you can review, targeted refreshes of single objects.

The design decisions and their reasons live in the [architecture decision records](docs/adr/): the C# rewrite ([ADR-0001](docs/adr/0001-csharp-rewrite.md)), canonical instead of byte-identical output ([ADR-0002](docs/adr/0002-no-parity-canonical-csharp.md)) and the DDL-trigger phase ([ADR-0003](docs/adr/0003-ddl-trigger-phase-stays.md)). The terms used across the docs, the code and the ADRs are fixed in [GLOSSARY.md](GLOSSARY.md).

The [user documentation site](https://deliciousnesquik.github.io/firebird-dump-schema/) is built from [docs/](docs/) with Astro.

## Install

### Prebuilt binaries

Prebuilt per-RID zips are on the [**Releases**](https://github.com/deliciousNesquik/firebird-dump-schema/releases) page — download, unpack and run. No Firebird client library is needed.

| File | Platform |
| :--- | :--- |
| `fb-dump-<version>-linux-x64.zip` | Linux x64 |
| `fb-dump-<version>-linux-arm64.zip` | Linux ARM64 |
| `fb-dump-<version>-osx-arm64.zip` | macOS Apple Silicon |
| `fb-dump-<version>-osx-x64.zip` | macOS Intel |
| `fb-dump-<version>-win-x64.zip` | Windows x64 |

Every platform installs the same way: unpack, run.

The version in the file name is the release tag without its `v` prefix. Every release also carries `SHA256SUMS.txt` over the three zips; verify before unpacking:

```bash
sha256sum -c SHA256SUMS.txt      # Linux; on macOS: shasum -a 256 -c SHA256SUMS.txt
```

The binaries carry no Developer ID signature and are not notarized — `codesign -dv` shows an ad-hoc local signature. On macOS, Gatekeeper quarantines the downloaded zip and refuses the first run; after unpacking, remove the quarantine attribute:

```bash
xattr -d com.apple.quarantine fb-dump
```

### Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) plus the NativeAOT toolchain for your OS — the Xcode command line tools on macOS, clang on Linux, and the Visual Studio "Desktop development with C++" workload on Windows.

```bash
git clone https://github.com/deliciousNesquik/firebird-dump-schema.git
cd firebird-dump-schema

dotnet build                                                # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                 # the whole suite, runs serially
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true   # one native binary per RID
```

## Usage

`fb-dump` connects to a running Firebird 3, 4 or 5 server, reads the catalog, and prints the apply script to stdout — or writes the tree when `--out` is given:

```bash
# full dump: the apply script on stdout
fb-dump -d employee -u SYSDBA > schema.sql

# full dump: the tree (one .sql per object + the .fb-dump.toml manifest)
fb-dump -d employee -u SYSDBA -o schema/

# targeted refresh of one object inside an existing tree (uses the tree's own manifest)
fb-dump -d employee -u SYSDBA CUSTOMER -o schema/

# what the database holds, as "type<TAB>name", one object per line
fb-dump -d employee -u SYSDBA --list

# the effective layout as TOML — the starting point for your own
fb-dump -d employee -u SYSDBA --print-layout
```

The password comes from `ISC_PASSWORD`; when it names none and the input is an interactive terminal, fb-dump asks for it with the echo off. `--database`, `--user` and `--role` also read the environment variables `FB_DATABASE`, `ISC_USER` and `FB_ROLE`; `--charset` and `--isolation` also read `FB_CHARSET` and `FB_ISOLATION`. Character sets and isolation are explicit options: `--charset` (default `UTF8`), `--fallback-charset` — re-read a metadata collection through a second connection when the primary one fails to decode it (mixed-encoding legacy databases) — and `--isolation` (`read-committed` | `read-consistency` | `snapshot`; all read-only and never waiting on a lock).

### CLI

The command surface, verbatim from `fb-dump --help`:

```text
usage: fb-dump [-h] [--version] [-q | -v] [--config PATH] [-d DSN] [-u USER] [-r ROLE] [--charset CHARSET]
               [--isolation LEVEL] [--fallback-charset CHARSET] [-o DIR] [--layout PRESET|FILE]
               [--print-layout] [--allow-partial] [--force] [--type TYPE] [--include PATTERN]
               [--exclude PATTERN] [--list] [NAME ...]

Dump a Firebird database schema as one .sql file per object.

positional arguments:
  NAME                        object names to export; none = full dump

options:
  -h, --help                  show this help message and exit
  --version                   show the version and exit
  -q, --quiet                 errors only
  -v, --verbose               debug output

connection:
  --config PATH               the per-project config file (fb-dump.toml): connection
                              defaults for the run — database, user, role, charset,
                              isolation, fallback-charset, layout; found walking up
                              from the current directory when the flag is not given;
                              the password has no key there (ISC_PASSWORD, or the
                              prompt)
          database: alias, path or HOST:ALIAS_OR_PATH [env FB_DATABASE]
  -u, --user USER             user name [env ISC_USER]; the password comes from ISC_PASSWORD, or the echo-off prompt
  -r, --role ROLE             SQL role to connect with [env FB_ROLE]
  --charset CHARSET           connection character set [env FB_CHARSET, default UTF8]
  --isolation LEVEL           transaction isolation for reading the catalog: read-committed |
                              read-consistency | snapshot [env FB_ISOLATION, default
                              read-committed]; snapshot gives one consistent view of the schema,
                              read-consistency (Firebird 4+) gives it per collection. All are
                              read-only and never wait on a lock
  --fallback-charset CHARSET  re-read a metadata collection through a second connection with this
                              charset when the primary one fails to decode it (mixed-encoding legacy
                              databases)

output:
  -o, --out DIR               write the tree here instead of stdout
  --layout PRESET|FILE        directory layout: numbered, plain, flat or a TOML file [default
                              numbered]; a targeted export into an existing tree uses the tree's own
                              .fb-dump.toml, and an explicit --layout must match it
  --print-layout              print the effective layout as TOML (a starting point for your own) and
                              exit
  --allow-partial             full dump: produce the output (tree or script) even if some objects
                              could not be dumped
  --force                     full dump: replace a non-empty directory that has no .fb-dump.toml or
                              that contains foreign entries; targeted export: write into such a
                              directory

selection:
  --type TYPE                 object type for NAME, the filter of --list, or the type a full dump
                              narrows itself to: collation, domain, exception, external-function,
                              external_function, function, generator, index, package, proc,
                              procedure, role, sequence, table, trigger, udf, view
  --include PATTERN           keep only objects the pattern matches (repeatable): a shell glob over
                              the whole name, case-insensitive — *, ?, [a-z], [!a-z]; a
                              "type/PATTERN" prefix scopes the pattern to that type; exclude wins
  --exclude PATTERN           drop every object the pattern matches (repeatable); a pattern matching
                              nothing earns a warning
  --list                      print "type<TAB>name" for every object the selection keeps and exit

Without --out the SQL is printed to stdout. Diagnostics always go to stderr.
Exit codes: 0 success, 1 infrastructure failure, 2 usage error, 3 incomplete result.
```

A project can carry its connection defaults in a `fb-dump.toml` config file — `database`, `user`, `role`, `charset`, `isolation`, `fallback-charset`, `layout` — found walking up from the current directory, or named with `--config`. The command line beats the environment, the environment beats the file; the file carries no password key (a file meant for git cannot hold one), so the password stays in `ISC_PASSWORD` or the prompt.

```toml
# fb-dump.toml — committed next to the schema tree
database  = "localhost/3050:employee"
user      = "SYSDBA"
isolation = "snapshot"
```

Selection narrows a full dump: `--include`/`--exclude` patterns — shell globs over object names, case-insensitive, with `*`, `?` and `[a-z]`/`[!a-z]` classes, repeatable on either side — where exclude wins over include and a `type/PATTERN` prefix scopes a pattern to one type. `--list` is the dry run: it lists exactly what the same command line would dump. A selection that keeps nothing on a database that has objects writes nothing and exits 3 — the filters are a view of the schema, not an apply-ready script.

Trees are laid out by a layout: the `numbered` preset (the default — `01_ROLES`, …, `13_TRIGGERS`), `plain`, `flat`, or a TOML file passed to `--layout`. A targeted export into an existing tree uses that tree's own `.fb-dump.toml`, and an explicit `--layout` must match it.

Exit codes:

| Code | Meaning |
| :--- | :--- |
| `0` | success |
| `1` | infrastructure failure |
| `2` | usage error |
| `3` | incomplete result (without `--allow-partial` one skipped object discards a full dump; with it the incomplete result is written and the exit stays 3) |

### Applying the script

The script is written for an **empty database**. The apply order, the two-artifact story, the exit-3 semantics and the known limits are documented once, in [docs/applying-the-script.md](docs/applying-the-script.md) — the single source of truth; this README deliberately does not restate them.

## Development

The commands:

```bash
dotnet build                                                            # 0 warnings required (TreatWarningsAsErrors)
dotnet test                                                             # the whole suite (Microsoft.Testing.Platform)
dotnet test -- --filter-class FirebirdDumpSchema.Tests.RenderTests      # one class; --filter-method and --filter-namespace likewise
dotnet publish src/FirebirdDumpSchema -r osx-arm64 -p:PublishAot=true   # the native binary for one RID; no diagnostic allowed
```

- **`tools/live-check`** — the private-server recipe: a user-level Firebird 5.0.3 instance on port 30550 (nothing in `/Library` is written), two seed databases, and the live catalog gate. See [tools/live-check/README.md](tools/live-check/README.md).
- **1.x parity evidence** — the differential harness that proved the 2.0 output against the Python 1.x oracle retired at the release; its delta table and the committed reports live at the [v2.0.0 tag](https://github.com/deliciousNesquik/firebird-dump-schema/tree/v2.0.0/tools/parity).

CI runs a three-OS matrix (ubuntu-latest, macos-latest, windows-latest) that builds with zero warnings, runs the full serial suite and publishes the NativeAOT binary for `linux-x64`, `osx-arm64` and `win-x64` on every push. No Firebird runs in CI: the offline suite never opens a socket and behaves identically on all three OS, while the live gate needs a private Firebird 5 root and stays a local recipe.

## Maintainers

[@deliciousNesquik](https://github.com/deliciousNesquik).

## Thanks

The [Firebird project](https://www.firebirdsql.org/) for the database whose catalog this tool reads, and the maintainers of [`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient) — the managed wire-protocol provider fb-dump connects through.

## Contributing

Issues and pull requests are welcome — [open an issue](https://github.com/deliciousNesquik/firebird-dump-schema/issues) to ask questions or report bugs. For larger changes, please open an issue first to discuss the direction; the [contributing guide](CONTRIBUTING.md) spells out the setup, the rules the code obeys and the commit style, and the [security policy](SECURITY.md) explains where vulnerability reports belong. Make sure the solution builds cleanly and all tests pass (`dotnet test`). Before contributing, read the [Code of Conduct](CODE_OF_CONDUCT.md) — no change is accepted if its rules are violated.

## License

[MIT](LICENSE.md) © deliciousNesquik — free to use, modify and distribute, commercial use included, as long as the copyright notice rides along.

The Firebird ADO.NET provider [`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient), through which fb-dump connects, is licensed separately by its project under the IDPL (Initial Developer's Public License, version 1.0), a license in the Mozilla family; this repository's license does not cover it.
