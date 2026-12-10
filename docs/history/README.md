# Project history

The five planning documents of the C# rewrite — the master plan and one per
phase (2: catalog and grants, 3: the DDL engine, 4: the writer, 5: parity, CI,
release and cutover) — copied verbatim from the Python repository where the
project started (`docs/superpowers/plans/`, the clone that `python-1x-legacy`
preserves after the cutover). They are the record of how the tool was built and
why each phase is ordered the way it is; the plans record what was planned and
the dated controller amendments record the decisions that changed course — the
commit log is the record of what actually ran.

Where the plans and the architecture decision records disagree, the ADRs under
[docs/adr/](../adr/) supersede — most visibly [ADR-0002](../adr/0002-no-parity-canonical-csharp.md),
which retracted byte parity with 1.x after the early plans had taken it as the
goal, and whose Related-decisions amendment sets the version at 2.0.0. One
amendment is carried by this repo rather than only by the plan's text: the
Phase 5 plan's cutover steps were rewritten on 2026-12-03 to the force-push
variant, and the binding runbook is
[docs/release/cutover.md](../release/cutover.md).

The Python 1.x tool itself is not in this tree: it lives on the
`python-1x-legacy` branch (its final state is commit `896c635`, the v1.2.2 tag).
The parity harness that compared it with the C# tool retired at the v2.0.0
release and lives at the
[v2.0.0 tag](https://github.com/deliciousNesquik/firebird-dump-schema/tree/v2.0.0/tools/parity).
