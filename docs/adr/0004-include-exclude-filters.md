# ADR-0004: The include/exclude filters, and what selection means

## Status

Accepted (2026-12-11, controller).

## Context

The selection surface was two-sided: positional `NAME`s for a targeted export, and `--type` — which
needed the names or `--list`. There was no way to say "everything but the `LOG_*` tables" or "tables
and views only": `--type` is single-valued and excludes nothing, and env-driven full dumps re-dumped
everything. A user-visible consequence of the gap: databases whose computed columns reference other
tables produced dumps one had to hand-edit after the fact.

## Decision

The full dump narrows itself through `--include PATTERN` and `--exclude PATTERN`, repeatable on both
sides. One selection function feeds the dump and `--list` alike — the listing is the dry run of the
same command line's dump, and `--list --type TYPE` keeps meaning what it did.

- An object is selected iff no pattern of the exclude side matches it, and either no include was
  given or one matches it. **Exclude always wins**; the order of the flags never matters — no
  last-match-wins third mode, which would make `--include` an allow-list entry or an exception
  depending on where it stood.
- A pattern is a shell glob over the whole object name, folded in the invariant culture the way
  NAMEs fold (Firebird stores unquoted identifiers upper case): `*`, `?`, `[a-z]`, `[!a-z]`,
  `[*]` a literal star. A pattern whose text before the first `/` is a value `--type` accepts
  (`table/PAY*`) scopes itself to that category; anywhere else a slash is part of the name. The
  glob translates to an anchored regex — `IgnoreCase | CultureInvariant | Singleline |
  NonBacktracking`: the invariant fold keeps `tmp_i*` matching `TMP_I` whatever the host locale is,
  and the non-backtracking engine keeps a glob of many stars fast against hostile names.
- `--type TYPE` goes with the filters and means the same thing everywhere: the categories the run
  considers. Given alone — without names — it narrows the full dump to that category; the old
  refusal (`--type needs object names or --list`) is gone, the widening following `--list --type`
  which already worked this way.
- The filters do not combine with `NAME`s (exit 2): the names are already the narrowest selection.
- The filters select entries of the walk and nothing else: the manifest records no filter, nothing
  cascades, and a filtered script is a view of the schema — not an apply-ready dump for an empty
  database. A tree written filtered replaces the old one whole, excluded files included: the
  patterns belong to the calling script, not to the tree.
- A pattern that matches nothing is warned about once (`[WARNING] … matched no object`, hidden by
  `--quiet`, exit unchanged): silence would hide the typo that quietly leaves junk in the dump. A
  selection that keeps nothing on a database that has objects is `[ERROR] nothing to write …` and
  exit 3 — the run read the database and has nothing to show for it. The `Done:` line appends
  `; N object(s) filtered out` while a selection is active, and the privileges of filtered-out
  objects are forgotten silently — the system-objects line says nothing about what the user
  deliberately left behind.
- The two-letter abbreviation `--i`, previously the unique prefix of `--isolation`, now fits
  `--include` too and is refused as ambiguous; `--iso` and `--in` stay unique.

## Consequences

`fb-dump` gains a selection grammar without a comparison grammar: the tool still dumps, never
differs — the trees and their manifest format remain what git diffs against (ADR-0002). The
filtered-out side of a dump is chosen knowledge: whatever the patterns left out is documented by
the very command line that left it out, in the calling script. The cost of the feature is the cost
of the flags and their tests; the manifest, the apply script and the round-trip story are
untouched.

## Related decisions

- ADR-0002 (canonical output): the filters select what is dumped, never how it is spelled.
- ADR-0003 (the DDL-trigger phase stays): a filtered dump keeps the phase order — a filtered script
  is a narrower view, and its limits are the documented ones, unchanged.
