# firebird-dump-schema

The command-line tool `fb-dump` reads a live Firebird 3/4/5 catalog and writes the schema as SQL: one `.sql` file per object in a tree (`--out`), or one ordered apply script on stdout. This glossary fixes the language used in the docs, the code and the ADRs.

## Firebird

**System tables**:
The catalog tables whose names start with `RDB$` (`RDB$TABLES`, `RDB$PROCEDURES`, `RDB$TRIGGERS`, …) where the engine stores a database's metadata. `fb-dump` reads them through read-only transactions and writes nothing.
_Avoid_: catalog (as a noun on its own), data dictionary

**ODS** (on-disk structure):
The version of the database file format, stamped in the file itself. Firebird 3 = ODS 12.0, Firebird 4 = 13.0, Firebird 5 = 13.1 — the reader supports the servers whose ODS is one of these.
_Avoid_: file version, database version

**GTT** (global temporary table):
A table created with `CREATE GLOBAL TEMPORARY TABLE` whose rows are visible only to the transaction or session that put them there. The definition is ordinary persistent metadata and is dumped like any table.
_Avoid_: temp table, temporary table (unqualified)

**Identity**:
A column declared `GENERATED { ALWAYS | BY DEFAULT } AS IDENTITY` (Firebird 3+): the engine keeps the counter, replacing the generator-plus-trigger idiom. Its definition is emitted with the table's `ALTER TABLE` statements of phase 9, never inside the `CREATE TABLE`.
_Avoid_: autoincrement, serial

**SQL SECURITY**:
The `DEFINER` / `INVOKER` clause Firebird 3+ carries on tables, procedures, functions, triggers and packages; it says whose privileges the object runs with. An object whose dump carries no clause takes the restoring database's default at apply — the script does not carry that default (docs/applying-the-script.md, the note after the known limits).
_Avoid_: rights clause, owner

## fb-dump

**Phase**:
One numbered step of the script's apply order, 0 through 21: roles (1) before everything grants to them, tables (8) before their keys (10), routine stubs (11) before CHECK constraints (12) and views (16), real routine bodies (17), triggers (18), DDL triggers dead last among definitions (19), then comments (20) and grants (21). Defined in `Phase.cs`.
_Avoid_: step, category (for the script's order)

**Artifact**:
In the code, one statement of the dump with its phase number and — in the tree — its file path; the unit both outputs are built from (`tools/live-check` prints them one per line with `--artifacts`). In the user docs, one of the two outputs: the script or the tree. Context disambiguates.
_Avoid_: item, record

**Script**:
The whole schema as one SQL document on stdout — the artifact that applies. Statements sorted by phase, written for an empty database. See docs/applying-the-script.md.
_Avoid_: dump file, migration

**Tree** (`--out DIR`):
One `.sql` file per object, grouped by the layout's directories, plus the `.fb-dump.toml` manifest. A description: for reading, diffing, keeping in git and targeted refreshes — not executable as a whole.
_Avoid_: folder, dump directory

**Manifest** (`.fb-dump.toml`):
The file at the tree's root that makes a directory "a tree": it records the manifest format version and the layout. `fb-dump` refuses to write into a non-empty directory that has no manifest or has foreign entries, unless `--force`. The format stays compatible with the Python 1.x tool's trees.
_Avoid_: config, layout file

**Layout**:
The tree's directory scheme: the `numbered` preset (the default — `01_ROLES`, …, `13_TRIGGERS`), `plain`, `flat`, or a TOML file given with `--layout`. Recorded in the manifest; `--print-layout` prints the effective one as TOML.
_Avoid_: structure, hierarchy

**Targeted export**:
`fb-dump NAME … -o TREE` — dumping the named objects into an existing tree, using the tree's own manifest. A refresh when the object's file already exists: rewritten only when its content changes.
_Avoid_: partial dump, patch

**Routine stub**:
The empty-body header of a stored function or procedure (and the package header) created in phase 11, so CHECK constraints, views and sibling routines have every callee to resolve; the real bodies follow in phase 17. The reason the script creates each routine twice and the tree does not — a tree keeps one real definition per routine.
_Avoid_: forward declaration, prototype

**RID**:
The .NET runtime identifier naming the platform of a prebuilt zip: `linux-x64`, `osx-arm64`, `win-x64` — one zip per RID on a release.
_Avoid_: build, arch
