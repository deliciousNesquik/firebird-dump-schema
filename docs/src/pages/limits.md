---
title: Known limits
layout: ../layouts/Base.astro
---

# Known limits

Five shapes where an apply or a re-dump deserves your attention. Only one of them is loud — a stale package body warns on stderr at dump time; the other four are silent, and the linked document is how you know your database has one:

- a computed column that calls a PSQL routine cannot apply;
- a computed column that reads another table applies only when the partner table sorts first;
- a view over another view applies only when the view it reads sorts first — and may re-dump unequal;
- DDL and database triggers see parts of the script's own tail while it applies;
- a package whose header was altered after its body was written is dumped as stored, with a warning.

Each shape, with what to do about it, is described in the repository: [docs/applying-the-script.md · Known limits](https://github.com/deliciousNesquik/firebird-dump-schema/blob/main/docs/applying-the-script.md#known-limits).
