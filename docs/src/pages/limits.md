---
title: Known limits
layout: ../layouts/Base.astro
---

# Known limits

Five shapes where an apply or a re-dump deserves your attention. Only one of them is loud — a stale package body warns on stderr at dump time; the other four are silent, and the linked document is how you know your database has one:

- a computed column that calls a PSQL routine cannot apply;
- a computed column that reads another table applies only when the partner table sorts first;
- a view over another view applies only when the view it reads sorts first — and may re-dump unequal;
- DDL triggers see each other's creation and nothing else in the script's tail; a database trigger sees its own events from the moment it exists;
- a package whose header was altered after its body was written is dumped as stored, with a warning.

Each shape, with what to do about it, is described in the repository: [docs/applying-the-script.md · Known limits](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/docs/applying-the-script.md#known-limits).
