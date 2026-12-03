---
title: firebird-dump-schema
layout: ../layouts/Base.astro
---

# firebird-dump-schema

**`fb-dump`** reads a live Firebird 3/4/5 catalog and writes the schema out as SQL: one `.sql` file per object in a directory tree (`--out`), or one ordered apply script on stdout. One native executable per OS — no runtime to install, no Firebird client library needed.

## Getting started

Download a per-RID zip from [Releases](https://github.com/deliciousNesquik/firebird-dump-schema/releases), unpack and run:

```bash
fb-dump -d employee -u SYSDBA > schema.sql      # the apply script
fb-dump -d employee -u SYSDBA -o schema/        # the tree
```

The install table, SHA256 verification, the full command reference and building from source live in the repository's [README](https://github.com/deliciousNesquik/firebird-dump-schema#readme).

## Documentation

- [Applying the script](applying-the-script/) — the two artifacts and the apply order
- [Known limits](limits/) — the five shapes an apply or re-dump deserves attention for
- [Architecture decision records](https://github.com/deliciousNesquik/firebird-dump-schema/tree/main/docs/adr) — why the rewrite is canonical, why the phases are ordered the way they are
- [Glossary](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/GLOSSARY.md) — the Firebird and fb-dump terms the docs use
