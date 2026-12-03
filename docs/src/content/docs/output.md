---
title: What fb-dump writes
description: The script, the tree, the manifest and the listings — what each fb-dump mode writes, real output throughout.
---

fb-dump writes one of two artifacts — the **script** on stdout, or the **tree** at `--out` — plus two smaller outputs, the `--list` listing and the layout TOML. Everything shown on this page is real output, quoted from the committed golden dumps (`tests/Fixtures/goldens/`) of the project's fixture database and from live runs of the 2.0.0 binary; nothing is hand-written. The [command reference](../cli/) has the modes; this page is what each of them produces.

## The script

`fb-dump -d employee -u SYSDBA > schema.sql` writes the whole schema as one SQL document, sorted by *apply* phase so it executes against an empty database in one pass. Three things structure it:

**The preamble.** The script opens with the database's dialect and default character set:

```sql
SET SQL DIALECT 3;

-- Default character set: UTF8
```

**The definitions, phase-ordered.** Roles come first (everything grants to them), collations, the altered character sets, external functions, generators, exceptions, domains, then tables — emitted without their keys, so tables never reference each other — then the tables' own alters (identity, `SQL SECURITY`), the keys, the routine and package *stubs* (headers with empty bodies), checks, foreign keys, indices, the indices switched `INACTIVE`, views, the real routine and package bodies, triggers. Every stored function and procedure is created **twice**: first as a header with an empty body,

```sql
SET TERM ^ ;

CREATE OR ALTER FUNCTION LC_FN_DOM (A LC_DOM_STR)
RETURNS VARCHAR(40)
AS
BEGIN END
^
```

and later, once every callee exists by name, with its real body:

```sql
CREATE OR ALTER FUNCTION LC_FN_DOM (A LC_DOM_STR)
RETURNS VARCHAR(40)
AS
BEGIN
    RETURN A;
END
^
```

The PSQL bodies ride inside `SET TERM ^ ;` … `SET TERM ; ^` blocks so the semicolons inside them are not statement ends — the block stays open until the last body (in the fixture's dump, a trigger's) and closes there:

```sql
CREATE OR ALTER TRIGGER LC_TRG_TSTART ACTIVE ON TRANSACTION START
AS
BEGIN END
^

SET TERM ; ^
```

The stub headers are what break call cycles without a dependency graph — no order could satisfy CHECK constraints, view bodies and routines that reference each other.

**The tail.** Comments (`COMMENT ON`) and grants (`GRANT`) close the script, since they only name things that exist by then (`…` marks lines elided from the golden):

```sql
GRANT SELECT, INSERT, UPDATE ("NAME", NOTE), DELETE, REFERENCES (ID) ON LC_PARENT TO USER LC_USER1;

…

GRANT SELECT ON LC_PARENT TO PUBLIC;
```

The full fixture dump this page quotes from is the committed golden `tests/Fixtures/goldens/livecheck.script.sql` — 338 KB, the whole schema of the fixture database. The apply order, the empty-database rule and the five known limits are the subject of [Applying the script](../applying-the-script/).

## The tree

`fb-dump -d employee -u SYSDBA -o schema/` writes one `.sql` file per object under the `numbered` layout (the default) — `DATABASE.sql` at the root, then a directory per category:

```text
01_ROLES
02_COLLATIONS
03_EXTERNAL_FUNCTIONS
04_GENERATORS
05_EXCEPTIONS
06_DOMAINS
07_TABLES
08_INDICES
09_FUNCTIONS
10_VIEWS
11_PROCEDURES
12_PACKAGES
13_TRIGGERS
DATABASE.sql
.fb-dump.toml
```

Each file holds its object's own order — definition, comments, grants — without the script's stubs: a tree keeps one definition per routine. A small one, `04_GENERATORS/LC_GEN3.sql`, whole:

```sql
CREATE SEQUENCE LC_GEN3;

COMMENT ON SEQUENCE LC_GEN3 IS 'made with the legacy spelling';

GRANT USAGE ON SEQUENCE LC_GEN3 TO ROLE LC_ROLE1;
```

The database-level statements — the dialect, the altered character sets, the database comments and database grants — live in `DATABASE.sql`:

```sql
-- ===== DATABASE.sql =====
SET SQL DIALECT 3;

-- Default character set: UTF8

ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL;

COMMENT ON DATABASE IS 'live-check seed database — комментарий 😀';
```

(The `-- ===== path =====` headers above are the *listing form*'s — see below; as files, the content is what follows each header.)

The tree is a description, not an executable: what it lacks against the script is the apply order and the routine stubs. [Applying the script](../applying-the-script/) has the two-artifact story.

### The manifest

`.fb-dump.toml` records the layout the tree was written with:

```toml
version = 1

[dirs]
role = "01_ROLES"
collation = "02_COLLATIONS"
external_function = "03_EXTERNAL_FUNCTIONS"
generator = "04_GENERATORS"
exception = "05_EXCEPTIONS"
domain = "06_DOMAINS"
table = "07_TABLES"
index = "08_INDICES"
function = "09_FUNCTIONS"
view = "10_VIEWS"
procedure = "11_PROCEDURES"
package = "12_PACKAGES"
trigger = "13_TRIGGERS"
```

The manifest is exactly what `fb-dump --print-layout` prints — in the tested run, byte for byte. It makes the tree self-describing: a targeted export reads the layout from it instead of guessing, an explicit `--layout` has to agree with it, and a directory that has no manifest is not fb-dump's — a full dump refuses to touch it without `--force`. Custom templates (`file = "…"`), a custom database file name and per-category overrides appear in the manifest only when they differ from the defaults.

### The other presets

`--layout plain` drops the numbers (`ROLES`, …, `TRIGGERS`); `--layout flat` puts everything in one directory with files named `NAME.TYPE.sql` (e.g. `LC_PARENT.table.sql`); `--layout my.toml` takes a TOML file of the manifest's own shape, with `{name}` and `{type}` templates per category.

## The listing — `--list`

`fb-dump -d employee -u SYSDBA --list` prints one `type<TAB>name` line per object, in the dump's order — categories in canonical order, names ordinal within a category. The fixture database has 74 objects, and its listing starts:

```text
role	LC_ROLE1
role	LC_ROLE2
role	LC_USER2_ROLE
collation	LC_COLL
external_function	LC_UDF_ABS
```

`--type trigger` narrows the listing to one category. The listing's type keys are the manifest's (`role`, `collation`, `external_function`, …) — also what `--type` parses.

## The listing form of a targeted export

A targeted export without `--out` prints the matched objects' files to stdout, each behind a `-- ===== path =====` header spelling the path it would take in the tree. `fb-dump -d employee -u SYSDBA LC_GEN3` prints:

```sql
-- ===== 04_GENERATORS/LC_GEN3.sql =====
CREATE SEQUENCE LC_GEN3;

COMMENT ON SEQUENCE LC_GEN3 IS 'made with the legacy spelling';

GRANT USAGE ON SEQUENCE LC_GEN3 TO ROLE LC_ROLE1;
```

These headers are how the committed tree golden keeps one file per object in a single text file — and byte for byte, the listing form's output is what a refresh would write into those paths.

## Determinism: same database, same bytes

Dumping the same database twice gives the same bytes — across runs, directories, and machines. In the project's tested gate, the script dump was byte-identical to the committed golden on every run; two trees dumped into two directories differed nowhere (`diff -r`: no output); and re-dumping over the first tree changed no bytes. The guarantee is by construction: every number is formatted invariantly (no locale commas in `START WITH 10`), names sort ordinally, line endings are LF, the encoding UTF-8 without a BOM.

That is what makes the tree diff-clean in git and what makes the refresh's rule work: a file whose bytes did not change is not rewritten — its modification time is untouched — and the refresh reports it honestly:

```text
[INFO] Done: 0 file(s) written to schema/, 1 unchanged; 1 object(s), 0 skipped, 0 not found
```

A refresh writes only the files whose bytes differ, deletes nothing, and keeps the manifest — so `git status` in a schema tree shows exactly the objects the database changed, and nothing else. Where the bytes come from, and why the output is the same on every platform, is the [design chapter](../design/#determinism-and-the-manifest)'s subject.
