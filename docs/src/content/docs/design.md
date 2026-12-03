---
title: Why it works this way
description: The design rationale — canonical output, the native binary, all-or-nothing dumps, triggers and the tail, determinism.
---

fb-dump's behavior has reasons, and most of them were argued against an alternative before being decided. This chapter distills those decisions for the user — the full arguments, with the options rejected along the way, live in the repository's [architecture decision records](https://github.com/deliciousNesquik/firebird-dump-schema/tree/main/docs/adr) (ADR-0001 through ADR-0003). The [command reference](../cli/) says *what*; this page says *why this way, and why not otherwise*.

## Canonical output: 2.0's bytes are its own

**What changed.** fb-dump 2.0 is a full rewrite (the 1.x line was a Python tool). Its output is *canonical*: deterministic and self-consistent across 2.0 runs — but not byte-equal to 1.x output, and that is not a bug. The original plan demanded byte parity with 1.x to keep users' schema trees diff-clean; it was deliberately retracted: the goal is a codebase that is only C#, with no Python naming, no transplanted Python internals, and no Python-behavioral quirks kept for the sake of identical bytes. The one-time cost was accepted: **your first full 2.0 dump of a 1.x tree diffs every file**; after that, the tree is diff-clean again as only 2.0 ever writes it. A targeted export into a 1.x tree diffs just the touched files.

**What stayed compatible** — deliberately, because scripts and habits should keep working:

- the command surface and the four modes, the layout presets, the category set, and the script's phase order;
- the exit codes 0/1/2/3 and the stdout-data-only / stderr-diagnostics split;
- **1.x trees are still read**: a targeted export into a tree written by 1.x works — the `.fb-dump.toml` manifest format is shared, and 1.x manifests are parsing fixtures in the test suite.

**Why not the alternative.** Keeping byte parity would have meant porting Python's exact string formatting, its case-folding tables, its TOML loader — owning CPython internals forever to avoid a one-time diff. A schema tree is regenerable by construction (it is a dump); the diff is loud once and honest, and everything after it is clean. A `diff` across a 1.x → 2.0 cutover deserves a read, not a fix.

## A native executable, no Firebird client to install

fb-dump ships as one native binary per OS/architecture, built with .NET 10 and NativeAOT. Two consequences you can feel:

- **No runtime to install** — not .NET, not Python; unpack the zip and run.
- **No `libfbclient` needed** — the binary speaks the Firebird wire protocol in managed code (through `FirebirdSql.Data.FirebirdClient`), so the classic "works only where the Firebird client is installed" caveat of the 1.x packaging is gone.

**Why the whole rendering engine is owned code.** The .NET provider reads and writes the wire protocol but offers no DDL generation — its schema API is far too shallow for the Firebird 4/5 details fb-dump renders (identity columns, partial and expression indices, UDR routines, DDL-trigger masks, `SQL SECURITY`, grants). There was no library to call, so the catalog→DDL engine is fb-dump's own, proven by the isql round-trip: dump → apply to an empty database → re-dump → the two dumps must be equal.

**Why not the alternative.** The alternatives were keeping Python (the team's maintenance language is C#, and PyInstaller binaries need `libfbclient` at runtime), or self-contained .NET deployment (works, at 81 MB instead of ~13 MB). NativeAOT was proven in a spike before the rewrite began; where AOT would have broken, the plan had the fallback ready — it never fired.

## All-or-nothing: a skipped object discards the dump

When fb-dump cannot render some object — and it names every such object in a `[WARNING]` while the run works — the full dump does not write 99% of your schema and hope you notice. Without `--allow-partial` it writes **nothing** and exits 3. The reasoning: a script that silently restores almost everything is worse than no script — you apply it to an empty database, the schema comes back incomplete, and nothing tells you. The warnings tell you *during* the dump, the exit code tells your automation *after* it, and the disk stays honest.

`--allow-partial` exists for the case where you have read the warnings and decided the missing objects do not matter to you — then the incomplete result is written, missing exactly what the warnings named, and the exit stays 3 so no automation mistakes it for success.

**Why not the alternative.** The alternative — write the objects that rendered and let the exit code carry the miss — is not forbidden by anything outside fb-dump: it is what `--allow-partial` does, per run, on purpose. That the default refuses it is the project's own rule — one skipped object discards a full dump, exit 3, nothing written — argued for above: "almost everything" must never masquerade as success, and a partial result is something you ask for by name.

## Triggers and the tail: what the script can and cannot promise

The script's DDL and database triggers stand last among the definitions (phase 19 of 22). That is not cosmetic: once created, a DDL trigger fires on every statement that follows — so if they stood anywhere but last, a trigger would fire on the creation of objects that existed in the original database long before it. Standing last, a DDL trigger the script creates sees exactly the creation of the DDL and database triggers that follow it in ordinal order, and **nothing else** — because the engine itself fires no DDL trigger for `COMMENT ON`, `GRANT`, `REVOKE` or `ALTER DATABASE`, and those are the only statements that follow.

So the residual, in user terms: restore a database with an `ANY DDL STATEMENT` audit trigger, and its log holds one `CREATE TRIGGER` event per later peer — nothing more. A database trigger (`ON CONNECT`, `ON TRANSACTION START`, …) fires from the moment it exists, including during the apply session — that is its nature in the original database too.

**Why not the alternatives** — each was examined and rejected (ADR-0003):

- *Move the triggers after the grants* — breaks `COMMENT ON TRIGGER`: the comment would precede the definition, and the engine refuses a comment on an object that does not exist. And it fixes nothing: within the moved phase the earlier triggers still precede their peers.
- *Create them `INACTIVE`, activate at the end* — activation is itself DDL: each `ALTER TRIGGER … ACTIVE` fires the already-created peers. The residual moves, it does not disappear — and the script stops being the schema's own text, carrying statements the engine never stored.
- *`isql -nodbtriggers`* — the engine's own switch, available to the database owner and SYSDBA: apply with it and no database trigger fires at all. It is the operator's choice, not fb-dump's to make — fb-dump cannot pass it for you, which is why [Applying the script](../applying-the-script/) documents the switch instead.

## Determinism and the manifest

**Same database, same bytes — always.** Not "usually": every number is written with invariant culture formatting, names compare and sort ordinally, line endings are LF, the encoding is UTF-8 without a BOM, and the output is a pure function of what the catalog returned. This is a hard rule of the codebase, enforced by tests that dump the same database twice and demand equal bytes. Two reasons it matters to you:

- the tree is **diff-clean in git** — a schema change shows up as exactly the lines that changed, and a no-change dump diffs to nothing;
- the **refresh** can trust the bytes: a file whose content differs is rewritten, one that matches is left alone (modification time included), so `git status` in the tree is exactly the set of objects the database changed.

**Why the manifest matters.** `.fb-dump.toml` is three things at once: the layout record (a targeted export reads its layout from the tree instead of guessing, and an explicit `--layout` must agree with it — a refresh never re-lays-out a tree), the safety marker (a full dump refuses a non-empty directory fb-dump did not write, and `--force` is the override), and the version stamp (a tree written by a *newer* fb-dump is refused, never guessed at). That division of labor is what the records decide, not taste: ADR-0002 binds 2.0 to read trees written by 1.x — the targeted exports and the safety marker travel with the shared manifest format — and pins the behavior in its risk table: every 1.x-manifest fixture keeps a green parser test, and the safety-marker and version-refusal behavior may not change. The manifest, in short, is what makes a tree fb-dump's and no one else's.

## The dump never locks anything

Every catalog read runs in a transaction that is **read-only and NO WAIT**: it never blocks on someone else's lock, and it never blocks a writer. The lock-conflict case fails fast instead of hanging your session — which is what you want from a tool that reads production databases. The three isolation levels on offer differ in what they guarantee: `read-committed` (the default) sees committed changes as it goes, `read-consistency` (Firebird 4+) per collection, `snapshot` one consistent moment of the whole schema.

**Why not the alternative.** The levels that would block writers (`SNAPSHOT TABLE STABILITY`) or fail on any concurrent modification (read committed without record version) are deliberately not offered: a schema dumper has no business freezing writes or dying on a busy table. Where the guarantee is wanted, `--isolation snapshot` gives the consistent view without locking anyone out.

Each decision on this page has its full argument — the options weighed and the reasons they lost — in the repository's [architecture decision records](https://github.com/deliciousNesquik/firebird-dump-schema/tree/main/docs/adr). What fb-dump's two artifacts are *for*, and how they apply, is [Applying the script](../applying-the-script/).
