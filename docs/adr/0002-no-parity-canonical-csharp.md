# ADR-0002: firebird-dump-schema 2.0 (C#) is the canonical implementation — no byte parity with 1.x

## Status

Accepted — supersedes the byte-parity decision in ADR-0001 (that ADR's other decisions stand).

## Context

ADR-0001 chose byte-identical output (same schema → same bytes as the Python 1.x tool) to keep users' schema trees diff-clean in git, with the Python tool kept locally as a differential oracle and the port driven by golden dumps recorded from it.

On 2026-11-28 the author retracted that decision: the goal is a codebase that is *only C#* — no Python naming, no transplanted CPython internals (`tomllib` loader port, `repr()` formatting), no Python-behavioral quirks, and no Python-based verification machinery. The choice was made informed: the one-time migration cost for users' existing trees is accepted.

## Decision

- **firebird-dump-schema 2.0 output is canonical**: deterministic and self-consistent across 2.0 runs; byte-equality with 1.x output is not a requirement and not a test.
- **Feature parity is retained**: same CLI surface and modes, exit codes, layout presets, category set, phase order for script mode, guarantees (all-or-nothing full dumps, read-only transactions, NO WAIT, determinism). The `.fb-dump.toml` manifest format stays compatible — **2.0 must read trees written by 1.x** (targeted exports, safety marker), so manifests produced by 1.x are parsing fixtures, not byte fixtures.
- **The Python oracle is retired from the process**: no differential-vs-Python tests, no goldens recorded from Python, no ports of Python behaviors (`tomllib` internals, `repr()` message formatting, the 29-code-point strip table, `str.casefold` fold tables). `PythonRepr.cs` and `TomlDocument.cs` (the tomllib port) are deleted; TOML parsing uses Tomlyn directly — **Tomlyn's accept/reject semantics are now the standard** (its duplicate-key incompleteness accepted as-is). Whitespace handling and casing use .NET APIs.
- **Verification basis changes**: unit tests; characterization fixtures recorded from firebird-dump-schema 2.0 itself; 1.x manifests as parsing fixtures; **isql round-trip as the core DDL-correctness gate** (dump → apply to an empty DB → re-dump → compare) in Phases 3–5; live-DB checks against real schemas.

## Consequences

### Positive

- The codebase reads as C# end to end; no transplanted CPython internals to own and explain.
- The Python-parity machinery disappears: the casefold fold-table generator (old Task 9), all differential-vs-Python suites, and the golden-recording steps — the heaviest verification overhead of the original plan.
- Implementation choices become idiomatic (`.NET Trim`, LINQ, Tomlyn's document model).

### Negative

- Users' existing trees produce a one-time full-file diff on the first 2.0 dump; targeted exports into 1.x trees diff just the touched files (accepted migration; must be documented in the 2.0 release notes).
- Edge cases 1.x handled via Python semantics (U+001C–001F stripping, `casefold` collisions on exotic identifiers) now follow .NET semantics — output stays valid and deterministic but may differ from 1.x on exotic inputs.
- DDL-engine correctness no longer has a reference implementation; it rests on round-trip validation, self-goldens, and live-DB checks.

### Risks and mitigations

| Risk | Mitigation |
| --- | --- |
| DDL engine regressions without an oracle | isql round-trip is mandatory in Phase 3–5 exit criteria; self-goldens pinned once 2.0 output stabilizes per category |
| 1.x tree compatibility breaks silently | every 1.x-manifest fixture keeps a green FromToml/LoadManifest test; safety-marker and version-refusal behavior unchanged |
| "Canonical" drifts into ad-hoc | determinism tests (same DB → same bytes across runs) stay mandatory; any output change is a deliberate, reviewed decision |

## Related decisions

- Supersedes: ADR-0001's parity decision (byte-identical output; Python oracle; porting checklist keyed to differential dumps).
- Stands: ADR-0001's platform decisions (.NET 10, FirebirdSql.Data.FirebirdClient, NativeAOT, clean break, repository naming).
- **Positioning amendment (2026-11-28, author):** the C# tool is NOT a successor version of the Python tool — it is a standalone tool that fully replaces it. Consequences: version numbering starts at **1.0.0** (not 2.0.0); the command/binary name stays `fb-dump` so users' scripts and habits keep working (replacement continuity); 1.x manifest/tree compatibility is part of the replacement, not of a version lineage; README/release framing is "native C# replacement", not "upgrade".
- **Amended 2026-12-02, controller:** the version starts at **2.0.0** — the clean-break cutover replaces the published 1.x line at the same repository (its history preserved on the `python-1x-legacy` branch and the v1.x tags); the command/binary name `fb-dump` keeps the replacement continuity. This supersedes the positioning amendment's version consequence; the replacement framing itself stands.
- **Amended 2026-12-10, controller:** the differential harness (`tools/parity`) retired from `main` after the release. The fixture parity it ran was a one-time proof at the phase 5 gate, not a standing test — the "only C#" consequence resumes in full. The harness, its delta table (`deltas.toml`) and the two committed reports are preserved byte-identical at the `v2.0.0` tag; restore with `git worktree add <dir> v2.0.0` should a future output change ever need re-verification against 1.x.
