---
title: firebird-dump-schema
description: Reads a live Firebird 3/4/5 catalog and writes the schema out as SQL — one ordered apply script on stdout, or one .sql file per object in a directory tree.
template: splash
hero:
  title: firebird-dump-schema
  tagline: 'fb-dump reads a live Firebird 3/4/5 catalog and writes the schema out as SQL: one ordered apply script on stdout, or one .sql file per object in a directory tree (--out). One native executable per OS — no runtime to install, no Firebird client library needed.'
  actions:
    - text: Start in sixty seconds
      link: '#sixty-seconds'
      icon: right-arrow
    - text: View on GitHub
      link: https://github.com/deliciousNesquik/firebird-dump-schema
      icon: external
      variant: minimal
---

## Sixty seconds

1. **Install** — download a per-RID zip from [Releases](https://github.com/deliciousNesquik/firebird-dump-schema/releases), unpack, verify the SHA256 (the [README's install section](https://github.com/deliciousNesquik/firebird-dump-schema#install) has the table and the checksums).
2. **Dump** — point it at a database:
   ```bash
   export ISC_PASSWORD=…                    # the password has no flag, by design
   fb-dump -d employee -u SYSDBA > schema.sql   # the apply script, or:
   fb-dump -d employee -u SYSDBA -o schema/     # the tree
   ```
   (full reference: [the command reference](cli/))
3. **Apply** — run the script against an *empty* Firebird database and the schema comes back ([Applying the script](applying-the-script/)).

The two artifacts in two sentences: **the script** is executable SQL in the apply order — roles first, routine headers before anything that calls them, comments and grants last — written to restore the schema in one pass. **The tree** is the same schema as readable, diffable files plus a `.fb-dump.toml` manifest — what you keep in git and refresh object-by-object with `fb-dump -d employee -u SYSDBA LC_PARENT -o schema/`.

## The manual

- [The command reference](cli/) — every mode and every flag: defaults, exact refusal texts, exit codes, environment variables.
- [What fb-dump writes](output/) — the script, the tree, the manifest, the listings; real output throughout.
- [Why it works this way](design/) — the design rationale: canonical output, the native binary, all-or-nothing dumps, triggers and the tail, determinism.
- [Applying the script](applying-the-script/) — the two artifacts, the apply order, exit-3 semantics.
- [Known limits](limits/) — the five shapes an apply or re-dump deserves attention for.
- [Architecture decision records](https://github.com/deliciousNesquik/firebird-dump-schema/tree/main/docs/adr) — the full design arguments behind [the design chapter](design/).
- [Glossary](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/GLOSSARY.md) — the Firebird and fb-dump terms the docs use.

The repository's [README](https://github.com/deliciousNesquik/firebird-dump-schema#readme) carries the install table, SHA256 verification, building from source and the usage quick-start; this site is the full manual.

This site is English-only for now; a Russian translation of the manual is planned as future work.
