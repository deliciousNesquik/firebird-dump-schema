---
title: Known limits
description: The five shapes where an apply or a re-dump deserves attention.
---

Five shapes where an apply or a re-dump deserves your attention. Two of them are loud at dump time — a stale package body warns on stderr, and so does a computed column whose read no apply order can take; the other three are silent, and the linked document is how you know your database has one:

- a computed column that calls a PSQL routine cannot apply;
- a computed column that reads another table is ordered — the read table moves ahead of its readers — and warned about at dump time; it still refuses at apply when the read partner is outside the dump, is a view, or is part of a computed-columns loop;
- a view over another view applies only when the view it reads sorts first — and may re-dump unequal;
- DDL triggers see each other's creation and nothing else in the script's tail; a database trigger sees its own events from the moment it exists;
- a package whose header was altered after its body was written is dumped as stored, with a warning.

Each shape, with what to do about it, is described in [Applying the script](applying-the-script/), which points on to the repository document that carries the details.
