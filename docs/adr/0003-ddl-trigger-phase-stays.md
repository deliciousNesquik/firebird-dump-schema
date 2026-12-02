# ADR-0003: DDL triggers keep their phase — no DDL trigger fires in the tail

## Status

Accepted (2026-12-02, controller — after the whole-phase review's finding, the re-review against the engine sources, and the Task 34 gate exercising the `isql -nodbtriggers` switch live)

## Context

The single script sorts its statements by phase so it applies to an empty database in one pass. The DDL and database triggers stand in phase 19, dead last among the definitions — once created, a DDL trigger fires on every statement that follows. Phases 20–21 carry the comments (`COMMENT ON`) and the grants (`GRANT`), the script's tail.

The engine does not fire DDL triggers for those. `doc/sql.extensions/README.ddl_triggers.txt` (identical at tags v3.0.11, v4.0.5 and v5.0.3; master re-read 2026-12-02): "COMMENT ON, GRANT, REVOKE and ALTER DATABASE do not fire DDL triggers". What a DDL trigger created by the script therefore sees is exactly the `CREATE OR ALTER TRIGGER` statements of the DDL and database triggers that follow it in ordinal order within phase 19 — nothing else. The fixture database shows the shape: `LC_TRG_ANY_DDL` (`BEFORE ANY DDL STATEMENT`) stands first in the phase and fires on the creation of `LC_TRG_CONN`, `LC_TRG_DDL`, `LC_TRG_DISC` and `LC_TRG_TSTART`; after those, the tail is silent and the script ends. Every definition precedes the phase, so no other statement can ever fire it.

A database trigger fires on its own event — connect, disconnect, transaction start — from the moment it exists. That is its nature, in the original database exactly as after a restore: the peers fired it when they were created there too. The script neither can nor should suppress that.

The same README names the operator's switch: "the parameters -nodbtriggers (GBAK and ISQL) and -T (NBACKUP) also works for them", and adds: "These parameters could only be used by database owner and SYSDBA". Apply with `isql -nodbtriggers` and no database trigger fires at all.

## Decision

Keep the frozen phase order (ADR-0002): phase 19 stays where it is. No reordering, no `INACTIVE` workaround, no warning added to the dump. The residual is stated, in user terms, in `docs/applying-the-script.md`, together with the operator's switch.

## Options considered

1. **Move the DDL/database triggers after the grants.** Breaks `COMMENT ON TRIGGER`: the comment on a DDL or database trigger would precede its definition, and the engine refuses a comment on an object that does not exist yet. And it fixes nothing — the tail already fires nothing, and within the moved phase the ordinal order still puts the earlier triggers ahead of their peers, so the residual is unchanged.
2. **Option 1's move, plus a trailing comment phase for the triggers.** The DDL and database triggers move after the grants, and a new final phase carries their `COMMENT ON` statements, so `COMMENT ON TRIGGER` still follows its definition. It does not help: within the moved phase the ordinal order still puts the earlier triggers ahead of their peers, so the residual is unchanged — a change to the frozen phase contract for no effect.
3. **Create the triggers `INACTIVE`, `ALTER TRIGGER … ACTIVE` at the end.** Activation is itself DDL: each `ALTER TRIGGER … ACTIVE` fires the already-active peers created before it — the residual is moved, not removed. The script also stops being the schema's own text: it carries a `CREATE TRIGGER … INACTIVE` the engine never stored plus an `ALTER TRIGGER … ACTIVE` fix-up — a re-dump of the restored database equals the dump, but what was dumped is no longer what the schema has stored. And the workaround is ruled out at the decision above.
4. **The operator's tool: `isql -nodbtriggers`.** The engine's own switch, available to the database owner and SYSDBA. Not a change to the script — the residual stays, and the documentation states the switch.

## Consequences

### Positive

- The script is unchanged: the goldens do not move, and nothing already documented about the apply order shifts.
- The dumped text stays the schema's own — what a restore builds is what the engine has stored. Where a DDL trigger was created before its peers, the apply's firings mirror the original database's own history; the catalog keeps no creation order, and the fixture's `LC_TRG_ANY_DDL` was created last in the seed — it fired on none of its peers there, and fires on four after a restore.

### Negative

- The residual is irreducible for any script that creates active DDL triggers: an audit trigger's log after a restore holds one `CREATE TRIGGER` event per peer created after it, and nothing else.
- The switch is the operator's to use; fb-dump cannot pass it, and a plain `isql -i` apply fires the residual.

## Related decisions

- ADR-0002: canonical output with a frozen phase order — this ADR keeps that contract instead of amending it.
- `AGENTS.md` ("Known restore limits"): the binding record of the residual and the switch.
- `docs/applying-the-script.md`: the user-facing statement of the residual, the switch and the other limits.
