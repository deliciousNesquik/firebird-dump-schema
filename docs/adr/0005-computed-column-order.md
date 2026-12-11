# ADR-0005: The computed columns' apply order comes from the engine's dependency rows

## Status

Accepted (2026-12-11, controller).

## Context

A table whose computed column reads another table applies only when the read table exists first, and the script's table order is the name order — so where the partner sorts later, the `CREATE TABLE` is refused (a documented limit of 2.0/2.1.0, hit by a real user's database). The fixture avoided such a column by design, so the limit stayed theoretical and silent: nothing at dump time said the script would fail.

## Decision

The dump orders the tables by the engine's own dependency rows and warns about what no order can take.

- **The dependency source is `RDB$DEPENDENCIES`, not the expression text.** The engine compiles a computed expression to BLR and records what it touches, exact to the object; reading the rows beats maintaining a SQL expression scanner that fails silently on whatever it misses. One query — the same on Firebird 3, 4 and 5 (the columns are ODS 8.0's; the row key the engine's `MET_get_dependencies` builds: `RDB$DEPENDENT_NAME` is the computed column's `RDB$FIELD_SOURCE`, `RDB$DEPENDENT_TYPE` 3) — fetched inside the existing `tables` collection, so a fallback-charset re-read keeps the columns and their edges from one transaction.
- **The order is Kahn's algorithm over the tables' edges, taking tables in name order.** Without edges it is the name order itself — byte for byte what every earlier release wrote, which is why the goldens did not move — and a table is delayed only when a dependency blocks it. A loop of computed columns (or a table that reads one) is where the ordering ends: no apply order can take a loop, so the plan falls back to the name order whole — a partial reorder would move tables without fixing the refusal — and names the leftovers.
- **The warnings are per reference, from the selection the run keeps.** A computed read of a table outside the dump (left out by `--include`/`--exclude`, or absent) and a computed read of a view (views are created after tables) each earn one `[WARNING]` naming the pair, the cause and the remedy; a loop earns one line with its read pairs. The warnings fire in the full dump and in `--list` — the listing is the dry run — and not in a targeted export, which has no apply order. Exit codes do not change, as with the stale package body.
- **The fixture carries the real pair**: `LC_DEP_A` reads `LC_DEP_Z`, spelled so the name order is exactly backwards. A loop cannot be seeded — the engine refuses `isc_circular_computed` at `CREATE` time — so loops are covered by offline dependency rows only. The fixture pair carries no comments and no grants, so the seed's own counts stay true.
- A computed column that calls a procedure or a function is the same class of refusal, and its warning is this ADR's declared follow-up — this release keeps the routine references as quiet as they have always been.

## Consequences

The silent limit goes loud, and the common case — a partner table that merely sorts later — stops being a refusal at all: the script applies as written. The rare cases (excluded partner, view partner, loop) are named at dump time, each with its remedy, and the remedy is honest: add the column by hand once the target exists, at a different position. Deferring the column is not the dumper's job — it is the restore tool's, whose plan can reorder and defer without the single-script constraint. The dependency rows are engine behaviour proven by the fixture on 5.0.3; Firebird 3 and 4 rest on identical engine source, and a run of the dependency query on a real 3.0 or 4.0 database is the release-time check.

## Related decisions

- ADR-0002 (canonical output): the order is deterministic and self-consistent — the dependencies move tables only where a dependency demands it.
- ADR-0003 (the DDL-trigger phase stays): the phase order is untouched; only the tables' order within their phase can move.
- ADR-0004 (the filters): the selection filters what is dumped; the apply order is computed over the whole snapshot and ignores the selection, so an excluded read table keeps its slot and its reader's warning stays truthful.
