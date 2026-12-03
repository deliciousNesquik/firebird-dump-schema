---
title: Applying the script
description: The two artifacts, the apply order, the empty-database rule and the exit-3 semantics.
---

`fb-dump` writes one of two artifacts. The **script** — the whole schema as one SQL document on stdout — is the artifact that applies: its statements are sorted so everything a statement needs exists before it runs (roles first, tables before their keys, routine stubs before the bodies that answer them, comments and grants last), and it is written for an **empty** database. The **tree** (`--out DIR`) — one `.sql` file per object plus the `.fb-dump.toml` manifest — is a description: for reading, diffing, keeping in git and targeted refreshes; it carries neither the apply order nor the routine stubs.

The full document — the apply order, the empty-database rule, what exit 3 means and how `--allow-partial` changes it — is the repository's single source of truth: [docs/applying-the-script.md](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/docs/applying-the-script.md).
