---
title: The command reference
description: Every fb-dump mode and flag — defaults, exact refusal texts, exit codes, environment variables.
---

`fb-dump` is one command with four modes. This page documents every option — its default, and the exact refusal each misuse produces, quoted verbatim, because a usage error is documented behavior, not implementation noise. What the modes write is the [output chapter](../output/)'s subject; why the tool behaves as it does is the [design chapter](../design/)'s.

## `fb-dump --help`, verbatim

`fb-dump --help` (or `-h`) prints this text on stdout and exits 0:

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

The sections below follow the help's own grouping: **options**, **connection**, **output**, **selection**, plus the positional `NAME`.

## How the command line is read

The parser follows Python's argparse, which the 1.x tool used — the scripts in use keep working:

- a long option takes its value after a space or after `=` (`--database employee`, `--database=employee`), and an unambiguous prefix of its name stands for it (`--data` is `--database`);
- short options cluster, with the switches first and a value-taking option last (`-qd employee` is `-q -d employee`), and one that takes a value also takes it attached (`-dDSN`, `-d=DSN`);
- a token that names an option is never taken as an object name, whatever else it looks like — so a value may contain a space (`--database='x y'`);
- object names are the first stretch of tokens that are not options, wherever it stands; a name outside that stretch is refused (`unrecognized arguments: …`);
- the first `--` ends the options: what follows is read as names, and the marker itself is dropped;
- a repeated option takes its last value, and an empty value counts as no value;
- no switch takes a value; `-h`/`--help` and `--version` end the command line where they stand — nothing after them is even read.

Object names match case-insensitively over the trimmed name (Firebird folds unquoted identifiers to upper case). A name that exists in several categories matches in each of them, and fb-dump says so once on stderr — `"LC_X" matched several categories: function, procedure` (illustrative: the shape of the line; no object of the fixture database actually shares a name across categories). A name nothing answers is a `[WARNING]` and taints the exit code, but what did match is still written.

## The four modes

### 1. Full dump to stdout — the apply script

```bash
fb-dump -d employee -u SYSDBA > schema.sql
```

The whole schema as one SQL document, in the apply order: run it against an empty database and the schema comes back. On stderr (the numbers are the project's fixture database, `livecheck` — yours are your database's):

```text
[INFO] Connecting (read-committed, read-only, NO WAIT)...
[INFO] Reading the schema...
[INFO] Privileges on 72 object(s) not in the dump (system objects) were not written
[INFO] Done: 188 statement(s) printed as a script
```

The privileges line is always there in script mode: system objects carry grants too, the dump never writes those, and the line says how many it left out.

### 2. Full dump to a tree — `--out`

```bash
fb-dump -d employee -u SYSDBA -o schema/
```

One `.sql` file per object in numbered category directories, plus `DATABASE.sql` and the `.fb-dump.toml` manifest:

```text
[INFO] Privileges on 72 object(s) not in the dump (system objects) were not written
[INFO] Done: 75 file(s) written to schema/
```

The directory is replaced whole: a non-empty directory that fb-dump did not write (no `.fb-dump.toml`, or foreign entries such as a `.git/`) is refused with exit 1 and nothing touched, unless `--force` is given. See [the output chapter](../output/#the-tree).

### 3. Targeted export and refresh — `NAME …`

Give one or more object names and only those objects are dumped. With `--out`, this is the tree's **refresh**: the tree's own `.fb-dump.toml` names its layout, only the files whose bytes differ are rewritten, nothing is deleted, and the manifest is kept. A second run of the same command changes nothing:

```bash
fb-dump -d employee -u SYSDBA LC_PARENT -o schema/
```

```text
[INFO] Connecting (read-committed, read-only, NO WAIT)...
[INFO] Reading the schema...
[INFO] Done: 0 file(s) written to schema/, 1 unchanged; 1 object(s), 0 skipped, 0 not found
```

`0 written, 1 unchanged` — the file on disk already holds the right bytes, and its modification time is left alone. Without `--out`, the objects' files are printed to stdout, each behind a `-- ===== path =====` header — the same bytes the tree would hold. A targeted export has no `--allow-partial`: it writes what it found and exits 3 when a name matched nothing or an object was skipped.

### 4. Listing and layout — `--list`, `--print-layout`

```bash
fb-dump -d employee -u SYSDBA --list
```

```text
role	LC_ROLE1
role	LC_ROLE2
role	LC_USER2_ROLE
collation	LC_COLL
external_function	LC_UDF_ABS
```

One `type<TAB>name` line per object, in the dump's order — categories in canonical order, names ordinal within a category (the external functions of the fixture sort `LC_UDF_ABS`, `LC_UDF_ADD`, `LC_UDF_LOWER`). `--type TYPE` narrows the listing to one category, and the `--include`/`--exclude` patterns narrow it further — the listing is the dry run of the dump: it lists exactly what the same command line would dump. `--list` connects to the database; `--print-layout` does not:

```bash
fb-dump --print-layout
```

prints the effective layout as TOML — the tree's manifest format, and a starting point for your own `--layout` file — and exits 0 without connecting.

## The options

### General options

- **`-h`, `--help`** — show the usage text and exit 0. Ends the command line where it stands: nothing after it is read, not even the rules of combination (`fb-dump --help --list NAME` still just prints the help).
- **`--version`** — print `fb-dump 2.0.0` and exit 0, under the same rule.
- **`-q`, `--quiet`** — errors only: the `[INFO]` and `[WARNING]` lines are suppressed. stdout carries data only, whatever the level.
- **`-v`, `--verbose`** — debug output on stderr after the normal lines: the resolved connection settings, collections re-read through the fallback charset, the trace of an unexpected failure. Cannot be combined with `-q`; the message names them in the order given (`-q -v` first, `-v -q` second), exit 2 either way:

  ```text
  [ERROR] --verbose cannot be used with --quiet
  [ERROR] --quiet cannot be used with --verbose
  ```

### Connection

- **`-d`, `--database DSN`** — the database to dump: an alias, a file path, or `HOST:ALIAS_OR_PATH` (a port joins the host as `HOST/PORT:ALIAS`). Also read from `FB_DATABASE`. Without it, from either place:

  ```text
  [ERROR] no database given: use --database or set FB_DATABASE
  ```

  exit 2.
- **`-u`, `--user USER`** — the user to connect as; also `ISC_USER`. Without either, the run fails in the connect step (exit 1) before the server is contacted: with no user named, the provider attaches with Windows trusted authentication, and that path needs `secur32` — a library that exists only on Windows. The refusal on any other machine:

  ```text
  [ERROR] DllNotFoundException: Unable to load shared library 'secur32' or one of its dependencies. …
  ```

  (the rest of the line lists where the loader looked). A user — flag or variable — and the ordinary user/password attach runs.
- **`-r`, `--role ROLE`** — the SQL role to connect with; also `FB_ROLE`.
- **`--charset CHARSET`** — the connection character set; also `FB_CHARSET`; default `UTF8`. The value is normalized: surrounding blanks and dashes out, upper case (`win-1251` is `WIN1251`). When metadata text does not decode in it, the run fails with a hint naming what to do:

  ```text
  [ERROR] Cannot decode metadata: …
  [ERROR] The database charset is probably not UTF8: pass --charset (e.g. WIN1251), or --fallback-charset for mixed-encoding metadata
  ```

  exit 1.
- **`--isolation LEVEL`** — the transaction isolation for reading the catalog; also `FB_ISOLATION`; default `read-committed`. One of `read-committed`, `read-consistency`, `snapshot` — all read-only and NO WAIT (they never block on a lock, and never block a writer). `snapshot` sees the schema as one consistent moment; `read-consistency` (Firebird 4+) per collection. Anything else:

  ```text
  [ERROR] unknown isolation "bogus"; choose from read-committed, read-consistency, snapshot
  ```

  exit 2. The levels that would block writers (`SNAPSHOT TABLE STABILITY`) or fail on any concurrent modification are deliberately not offered — see [the design chapter](../design/#the-dump-never-locks-anything).
- **`--fallback-charset CHARSET`** — a second character set for mixed-encoding legacy databases: a collection that fails to decode as `--charset` is re-read through a second connection with this one (a `[WARNING]` names each collection re-read). Must differ from `--charset`:

  ```text
  [ERROR] --fallback-charset must differ from --charset
  ```

  exit 2.

There is **no password option**. The password comes from `ISC_PASSWORD`; when it names none and the input is an interactive terminal, fb-dump asks for it with the echo off. On the command line it would leak through `ps`, and a redirected input behaves exactly as before — the engine's own auth refusal says what is wrong.

### Output

- **`-o`, `--out DIR`** — write the tree here instead of printing the script to stdout. With object names, `--out` makes the run a refresh of that tree. The target is checked before anything connects: a doomed `--out` is reported in milliseconds, not after the schema came in.
- **`--layout PRESET|FILE`** — the directory layout: `numbered` (the default — `01_ROLES` … `13_TRIGGERS`), `plain` (`ROLES` … `TRIGGERS`), `flat` (everything in one directory, files named `NAME.TYPE.sql`), or a path to a TOML file of the same shape `--print-layout` writes. A targeted export into an existing tree uses that tree's own manifest, and an explicit `--layout` has to match it:

  ```text
  [ERROR] --layout differs from the layout recorded in schema/.fb-dump.toml; drop --layout to reuse it, or run a full dump to rebuild the tree
  ```

  exit 2. An unknown preset is refused the same way:

  ```text
  [ERROR] layout "fancy" is neither a preset (numbered, plain, flat) nor an existing file
  ```

- **`--print-layout`** — print the effective layout as TOML and exit 0. No database is resolved: `fb-dump --print-layout` works alone, and `fb-dump --layout my.toml --print-layout` shows what a file resolves to.
- **`--allow-partial`** — full dump only: produce the output even though some objects could not be dumped (each named by a `[WARNING]` while the run worked). Without it, one skipped object discards the whole dump and the exit is 3 with nothing written. Misused:

  ```text
  [ERROR] --allow-partial applies to the full dump only
  ```

  exit 2.
- **`--force`** — full dump: replace a non-empty directory that has no `.fb-dump.toml` or that contains foreign entries; targeted export: write into such a directory. Without `--out` it makes no sense:

  ```text
  [ERROR] --force applies to --out only
  ```

  exit 2.

### Selection

- **`NAME …`** — the objects to export; none means a full dump. Matched case-insensitively; see [how the command line is read](#how-the-command-line-is-read). A name may follow an option — `--quiet NAME` is one name after the switch, and fails only later, with the ordinary no-database refusal. A name *past* the stretch of names is what is refused: `fb-dump FIRST --quiet NAME` answers

  ```text
  [ERROR] unrecognized arguments: "NAME"
  ```

  exit 2.
- **`--type TYPE`** — the object type of the `NAME`s (a name that exists only in another category is then missing like an unknown one), the filter of `--list`, or — alone, without names — the category a full dump narrows itself to. Seventeen accepted values: the thirteen categories under their keys (`role`, `collation`, `external_function`, `generator`, `exception`, `domain`, `table`, `index`, `function`, `view`, `procedure`, `package`, `trigger`) plus the 1.x aliases — `external-function` and `udf` answer the external functions, `sequence` a generator, `proc` a procedure. A refusal lists them all, sorted ordinally: `collation`, `domain`, `exception`, `external-function`, `external_function`, `function`, `generator`, `index`, `package`, `proc`, `procedure`, `role`, `sequence`, `table`, `trigger`, `udf`, `view`. Matching is exact and ordinal: a case-changed alias is no alias. Anything else:

  ```text
  [ERROR] unknown type "bogus"; choose from collation, domain, exception, external-function, external_function, function, generator, index, package, proc, procedure, role, sequence, table, trigger, udf, view
  ```

  exit 2.
- **`--config PATH`** — the per-project config file, `fb-dump.toml`: connection defaults — `database`, `user`, `role`, `charset`, `isolation`, `fallback-charset`, `layout`. Without the flag the file is found walking up from the current directory; with it, the named file must exist. The command line beats the environment, the environment beats the file. The password has no key in the file — a file meant to be committed cannot carry one — and an unknown key, a non-string value or the `password` key is a refusal, never a guess. A relative `layout` resolves against the config file's own directory:

  ```toml
  # fb-dump.toml — committed next to the schema tree
  database  = "localhost/3050:employee"
  user      = "SYSDBA"
  isloation = "snapshot"
  ```

  ```text
  [ERROR] fb-dump.toml: unknown keys: "isloation"
  ```
- **`--include PATTERN` / `--exclude PATTERN`** — narrow the full dump to a selection of its objects, repeatable on either side. A pattern is a shell glob over the whole object name: `*` is any run of characters, `?` one, `[a-z]` and `[!a-z]` one inside or outside the set, `[*]` a literal star; matching folds the case the way NAMEs fold (`pay*` hits `PAYROLL`), and a pattern scoped `table/PAY*` hits the tables only. Exclude always wins over include; `--include` alone is an allow-list, `--exclude` alone a deny-list, and together the excludes carve the includes down. A pattern that matches nothing earns `[WARNING] … matched no object`; a selection that keeps nothing on a database that has objects is `[ERROR] nothing to write …` and exit 3. The filters go with `--type` and with `--list` — the listing is the dry run of the same command line's dump — but not with object names:

  ```text
  [ERROR] --include/--exclude cannot be combined with object names
  ```

- **`--list`** — print `type<TAB>name` for every object the selection keeps, and exit 0. It takes neither names nor `--out`:

  ```text
  [ERROR] --list cannot be combined with object names
  [ERROR] --list prints to stdout; --out makes no sense with it
  ```

## Refusals you may hit

A refusal is one `[ERROR] message` line on stderr (one per run — the first rule broken is the one reported), exit code 2 unless noted. The command-line syntax refusals:

| You wrote | fb-dump answers |
| :--- | :--- |
| `--quiet --verbose` | `[ERROR] --verbose cannot be used with --quiet` |
| `--verbose --quiet` | `[ERROR] --quiet cannot be used with --verbose` (the names follow the order given) |
| `--l` | `[ERROR] ambiguous option "--l" could match --layout, --list` |
| `--database` (no value) | `[ERROR] --database expects a value` |
| `--list=1` | `[ERROR] --list takes no value` |
| `--quiet NAME` (no database given — the name is legal where it stands) | `[ERROR] no database given: use --database or set FB_DATABASE` |
| `FIRST --quiet NAME` (a name past the stretch of names) | `[ERROR] unrecognized arguments: "NAME"` |
| `--type bogus` | `[ERROR] unknown type "bogus"; choose from …` |
| `--isolation bogus` | `[ERROR] unknown isolation "bogus"; choose from read-committed, read-consistency, snapshot` |
| `--config missing.toml` (a named config file must exist) | `[ERROR] the config file missing.toml does not exist` |

The rules of combination (checked before anything is done, `--print-layout` included):

| You wrote | fb-dump answers |
| :--- | :--- |
| `--list NAME` | `[ERROR] --list cannot be combined with object names` |
| `--list -o DIR` | `[ERROR] --list prints to stdout; --out makes no sense with it` |
| `--type table` (no names, no `--list`) | the dump narrows itself to tables — this refusal is gone |
| `--include A NAME` (filters and names together) | `[ERROR] --include/--exclude cannot be combined with object names` |
| `--allow-partial` with names or `--list` | `[ERROR] --allow-partial applies to the full dump only` |
| `--force` without `--out` | `[ERROR] --force applies to --out only` |

The connection and layout settings (exit 2), and the two infrastructure refusals (exit 1):

| You wrote | fb-dump answers |
| :--- | :--- |
| no `-d` and no `FB_DATABASE` | `[ERROR] no database given: use --database or set FB_DATABASE` |
| `--fallback-charset` equal to `--charset` | `[ERROR] --fallback-charset must differ from --charset` |
| `--charset bogus` | `[ERROR] unknown character set "BOGUS"; choose from NONE, OCTETS, …` |
| `--layout bogus` | `[ERROR] layout "bogus" is neither a preset (numbered, plain, flat) nor an existing file` |
| `--layout my.toml` with `version = 2` in it | `[ERROR] my.toml: layout version must be the integer 1, not 2` |
| `--layout X` on a refresh of a tree laid out by Y | `[ERROR] --layout differs from the layout recorded in DIR/.fb-dump.toml; drop --layout to reuse it, or run a full dump to rebuild the tree` |
| full dump into a foreign directory (exit 1) | `[ERROR] DIR is not empty and was not written by fb-dump (no .fb-dump.toml); refusing to touch it — pass --force to override` |
| full dump over a tree holding a manifest plus a stranger, `notes.txt` (exit 1) | `[ERROR] DIR contains entries a full dump would delete: notes.txt — move them out (keep the tree in its own directory) or pass --force` |

The charset refusal names the value as the connection will carry it — `bogus` is normalized to `"BOGUS"` — and spells out every character set it knows; the `…` above elides that list. A layout *file* carries a grammar of its own — unknown keys, bad templates, directories that would escape the tree — and every one of its refusals names the file and the key it balks at; `fb-dump --print-layout` prints a valid starting point, and [the manifest section of the output chapter](../output/#the-manifest) shows the shape.

A targeted run has two lines of its own: `[WARNING] Object not found: NAME` per missing name, and `[ERROR] Nothing to write` (exit 3) when no name matched anything.

## Exit codes

| Code | Meaning | What you get |
| :--- | :--- | :--- |
| `0` | success | the complete result — the script on stdout, or the tree in `--out` |
| `1` | infrastructure failure | nothing written: the server was unreachable, the `--out` target was refused, the metadata could not be decoded |
| `2` | usage error | nothing done: the command line, the layout or the connection settings cannot be used as they stand |
| `3` | incomplete result | without `--allow-partial`, one skipped object discards a full dump — nothing is written; with it, the incomplete result is written and the exit stays 3. A targeted export writes the objects it did find and exits 3 when a name matched nothing or an object was skipped |

stdout carries data only; every diagnostic is a `[TAG] message` line on stderr — `[INFO]`, `[WARNING]`, `[ERROR]`, plus `[DEBUG]` under `-v`. A script that automates fb-dump reads the exit code, never the stderr.

## Environment variables

| Variable | Feeds | Default |
| :--- | :--- | :--- |
| `FB_DATABASE` | `-d` / `--database` | — (required, here or on the flag) |
| `ISC_USER` | `-u` / `--user` | — (none: without a user the connect step fails — see `-u`) |
| `ISC_PASSWORD` | the password | asked for with the echo off when unset and the input is an interactive terminal |
| `FB_ROLE` | `-r` / `--role` | — |
| `FB_CHARSET` | `--charset` | `UTF8` |
| `FB_ISOLATION` | `--isolation` | `read-committed` |

`ISC_USER` and `ISC_PASSWORD` are the standard Firebird client variables: fb-dump reads them and passes them to the provider. A flag beats its environment variable; an empty value counts as not given on either side.

## Where next

[Applying the script](../applying-the-script/) is what to do with what fb-dump writes — and where its promises run out ([Known limits](../limits/)). [The design chapter](../design/) has the why behind the refusals on this page.
