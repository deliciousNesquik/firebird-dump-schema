# tools/parity — the differential parity harness

Runs the Python 1.x oracle and the C# 2.0 product against the same fixture
databases (`livecheck`, `livecheck_d1`), splits both dumps with one statement
splitter, classifies the statements into kinds, and reports every difference —
each one either excused by a `deltas.toml` row that cites its document, or
UNEXPECTED with a non-zero exit.

**Status: in progress.** The core is landed (`parity_check.py` — `split_statements`
(the render rules in reverse), `classify` (the frozen kind table), `parse_tree`
(a dumped tree → per-object records), and with Task 36 the deltas table
(`deltas.toml`, every row citing its document), the differ (`diff_trees` — a row
excuses a pair of spellings, never an absence), the report writer and the
`parity_check` CLI. The live differential run and the full runbook arrive with
Task 37.

Run the harness tests from the repo root:

```bash
uv run --with pytest pytest tools/parity
```

The harness never imports the oracle (`fb_dump`): the oracle runs as
`uv run fb-dump …` from its own clone (`--oracle DIR`, default
`../firebird-dump-schema-deprecated`). Stdlib only; Python 3.11+.
