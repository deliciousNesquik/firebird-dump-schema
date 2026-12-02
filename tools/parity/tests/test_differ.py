"""The deltas table and the differ — R3's pairing contract, the report, the exit
contract, and the loader that refuses an uncited row.

The one rule every test here guards: a delta row excuses a PAIR of differing
spellings — both sides' statements exist — and never an absence. A kind present
on one side only is UNEXPECTED, even when a row exists for that kind's spelling.
"""

import re
from pathlib import Path

import pytest

from parity_check import (
    CaseResult,
    DeltaRow,
    Diff,
    FROZEN_KINDS,
    ObjectRecord,
    RunResult,
    classify,
    delta_excuses,
    diff_trees,
    harness_exit,
    load_deltas,
    main,
    normalize,
    parse_tree,
    unexpected_count,
    write_report,
)

DELTAStoml = Path(__file__).resolve().parent.parent / "deltas.toml"


# ------------------------------------------------------------------- helpers

def make_row(id: str, python: str, csharp: str, kind: str) -> DeltaRow:
    """A row as the loader would build it, for tests that hand-craft deltas."""
    return DeltaRow(
        id=id, python=python, csharp=csharp, kind=kind, reason="pinned by tests/test_differ.py",
        python_re=re.compile(python), csharp_re=re.compile(csharp),
    )


def record(category: str, name: str, statements: list[str]) -> ObjectRecord:
    """One object's record, kinds derived from the statements — parse_tree's shape."""
    kinds: dict[str, int] = {}
    for statement in statements:
        kind = classify(category, statement)
        kinds[kind] = kinds.get(kind, 0) + 1
    return ObjectRecord(category, name, kinds, [normalize(s) for s in statements])


# The plan's pinned example row, spelled exactly as deltas.toml carries it.
UNNAMED_CONSTRAINT = make_row(
    "unnamed-engine-constraint",
    r"^ALTER TABLE (\S+) ADD CONSTRAINT \S+ (PRIMARY KEY|UNIQUE|CHECK|FOREIGN KEY)",
    r"^ALTER TABLE (\S+) ADD (PRIMARY KEY|UNIQUE|CHECK|FOREIGN KEY)",
    "constraint-{1}",
)


# ------------------------------------------------------------------- (a) absence

def test_missing_kind_is_unexpected_even_when_a_row_exists_for_that_spelling():
    # R3/Focus 1: the row maps two PRESENT spellings; a grant only python has is
    # a diff no row can excuse.
    grant_row = make_row(
        "grant-spelling",
        r"^GRANT SELECT ON (\S+) TO USER", r"^GRANT SELECT ON (\S+) TO USER", "grant-{1}",
    )
    py = {("table", "LC_T"): record("table", "LC_T", ["GRANT SELECT ON LC_T TO USER LC_USER1"])}
    cs = {("table", "LC_T"): record("table", "LC_T", [])}
    diffs = diff_trees(py, cs, [grant_row])
    assert [(d.kind, d.side, d.row) for d in diffs] == [("grant", "python", None)]


def test_object_present_on_one_side_only_is_unexpected_per_kind():
    deltas = load_deltas(DELTAStoml)
    py = {("role", "LC_ROLE9"): record("role", "LC_ROLE9", [
        "CREATE ROLE LC_ROLE9",
        "COMMENT ON ROLE LC_ROLE9 IS 'only python knows this role'",
    ])}
    cs = {}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.side, d.row) for d in diffs] == [
        ("comment", "python", None),
        ("create-role", "python", None),
    ]


# --------------------------------------------------- (b) the constraint pair

def test_unnamed_constraint_pair_is_excused_by_the_committed_row():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        'ALTER TABLE "LC_T" ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID)',
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.row) for d in diffs] == [("constraint-pk", "unnamed-engine-constraint")]


def test_delta_row_capture_disagreement_is_a_hole_not_a_mapping():
    # The row's kind template fills constraint-{1} from either side and {1} agrees
    # (the same table), but capture 2 maps PK to CHECK: a hole, never a mapping.
    assert delta_excuses(
        [UNNAMED_CONSTRAINT],
        "ALTER TABLE LC_T ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID)",
        "ALTER TABLE LC_T ADD CHECK (ID > 0)",
    ) is None


def test_same_kind_pair_with_disagreeing_captures_is_unexpected():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_A ADD CONSTRAINT INTEG_7 UNIQUE (CODE)",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_B ADD UNIQUE (CODE)",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.row) for d in diffs] == [("constraint-unique", None)]


# ------------------------------------------ (c) one-sided statement, row or not

def test_row_matching_only_the_python_statement_excuses_nothing():
    # The row's python regex matches the py statement, but the csharp statement the
    # row would have to pair it with is not there: counts differ, UNEXPECTED.
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        'ALTER TABLE "LC_T" ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID)',
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.side, d.row) for d in diffs] == [("constraint-pk", "python", None)]


# ------------------------------------------------------- pairing and normalize

def test_pairs_same_kind_statements_in_order_and_skips_equal_spellings():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "GRANT SELECT ON LC_T TO USER LC_USER1",
        "GRANT UPDATE ON LC_T TO USER LC_USER2",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        'GRANT SELECT ON "LC_T" TO USER "LC_USER1"',
        "GRANT UPDATE ON LC_T TO USER LC_USER3",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert len(diffs) == 1
    assert diffs[0].kind == "grant" and diffs[0].row is None
    assert "LC_USER2" in diffs[0].detail and "LC_USER3" in diffs[0].detail


def test_spellings_normalizing_equal_make_no_diff():
    deltas = load_deltas(DELTAStoml)
    # 1.x joins segment lists with `,`, 2.0 with `, ` — spelling, not semantics.
    py = {("index", "LC_IX"): record("index", "LC_IX", [
        "CREATE INDEX LC_IX ON LC_T (A,B)",
    ])}
    cs = {("index", "LC_IX"): record("index", "LC_IX", [
        "CREATE INDEX LC_IX ON LC_T (A, B)",
    ])}
    assert diff_trees(py, cs, deltas) == []


def test_counts_differing_is_unexpected_and_pairs_nothing():
    deltas = load_deltas(DELTAStoml)
    # Both sides hold the kind, in different counts: a count diff, and no pairs.
    py = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD UNIQUE (CODE)",
        "ALTER TABLE LC_T ADD UNIQUE (NAME)",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD UNIQUE (CODE)",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.side, d.detail, d.row) for d in diffs] == [
        ("constraint-unique", None, "count python=2 csharp=1", None),
    ]


# ------------------------------------------------------------- the bite proof

def test_bite_proof_without_the_row_the_pair_bites():
    # The machinery must be shown to bite: the exact pair of plan Step 1(b) is
    # EXPECTED under the committed table and UNEXPECTED — exit 1 — with the
    # unnamed-engine-constraint row commented out. Both directions, pinned.
    py = {("table", "LC_T"): record("table", "LC_T", [
        'ALTER TABLE "LC_T" ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID)',
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
    ])}

    def case(diffs):
        return CaseResult(name="livecheck", comparable=True, note=None, py_objects=1,
                          cs_objects=1, only_python=[], only_csharp=[], diffs=diffs)

    deltas = load_deltas(DELTAStoml)
    with_row = diff_trees(py, cs, deltas)
    assert [d.row for d in with_row] == ["unnamed-engine-constraint"]
    assert harness_exit([case(with_row)]) == 0

    without_row = [r for r in deltas if r.id != "unnamed-engine-constraint"]
    bites = diff_trees(py, cs, without_row)
    assert [d.row for d in bites] == [None]
    assert harness_exit([case(bites)]) == 1
    assert unexpected_count([case(bites)]) == 1


# ------------------------------------------------------------------- (d) report

def test_write_report_exact_lines():
    cases = [
        CaseResult(
            name="livecheck", comparable=True, note=None, py_objects=1, cs_objects=1,
            only_python=[], only_csharp=[],
            diffs=[
                Diff(("table", "LC_T"), "constraint-pk", side=None,
                     detail="python: ALTER TABLE LC_T ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID) "
                            "|| csharp: ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
                     row="unnamed-engine-constraint"),
                Diff(("table", "LC_T"), "grant", side="python", detail=None, row=None),
            ],
        ),
        CaseResult(name="livecheck_d1", comparable=False,
                   note="csharp exited 3: a partial dump is not compared", py_objects=None,
                   cs_objects=None, only_python=[], only_csharp=[], diffs=[]),
    ]
    report = write_report(
        cases,
        date="2026-12-02", cs_commit="abc123", bin_path="/bin/fb-dump",
        bin_version="fb-dump 2.0.0", oracle_dir="/oracle", oracle_commit="def456",
        oracle_version="fb-dump 1.2.2",
    )
    assert report == (
        "fb-dump parity report — 2026-12-02\n"
        "csharp commit: abc123\n"
        "bin: /bin/fb-dump (fb-dump 2.0.0)\n"
        "oracle: /oracle (def456, fb-dump 1.2.2)\n"
        "\n"
        "case livecheck: python 1 objects, csharp 1 objects\n"
        "files only in python: none\n"
        "files only in csharp: none\n"
        "EXPECTED(unnamed-engine-constraint) [table LC_T constraint-pk] "
        "python: ALTER TABLE LC_T ADD CONSTRAINT INTEG_2 PRIMARY KEY (ID) "
        "|| csharp: ALTER TABLE LC_T ADD PRIMARY KEY (ID)\n"
        "UNEXPECTED [table LC_T grant] only in python\n"
        "case livecheck_d1: not comparable (csharp exited 3: a partial dump is not compared)\n"
        "unexpected: 1\n"
    )


def test_write_report_lists_the_file_set_diff():
    cases = [CaseResult(
        name="livecheck", comparable=True, note=None, py_objects=2, cs_objects=1,
        only_python=[("table", "LC_U")], only_csharp=[], diffs=[],
    )]
    report = write_report(
        cases, date="2026-12-02", cs_commit="abc", bin_path="/bin/fb-dump",
        bin_version="fb-dump 2.0.0", oracle_dir="/oracle", oracle_commit="def",
        oracle_version="fb-dump 1.2.2",
    )
    assert "files only in python: table/LC_U\n" in report
    assert "files only in csharp: none\n" in report
    assert "unexpected: 0\n" in report  # the file-set diff rides the presence diffs; none here


# --------------------------------------------------------- (e) the exit contract

def write_tree(root: Path, files: dict[str, str]) -> None:
    for path, text in files.items():
        target = root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8", newline="\n")


def scripted_runner(sides: dict[tuple[str, str], tuple[int, dict[str, str]]]):
    """A fake tool runner: (dsn, side) -> (exit code, tree files). Refuses any
    command the harness did not script."""
    def runner(command, cwd, out_dir):
        dsn = command[command.index("-d") + 1]
        side = "python" if command[:2] == ["uv", "run"] else "csharp"
        exit_code, files = sides[(dsn, side)]
        if files:
            write_tree(Path(out_dir), files)
        return RunResult(exit_code)
    return runner


FACTS = {
    "date": "2026-12-02", "cs_commit": "abc123", "bin_path": "/bin/fb-dump",
    "bin_version": "fb-dump 2.0.0", "oracle_dir": "/oracle", "oracle_commit": "def456",
    "oracle_version": "fb-dump 1.2.2",
}

ARGS = [
    "--bin", "/bin/fb-dump", "--oracle", "/oracle",
    "--dsn-livecheck", "localhost/30550:livecheck",
    "--dsn-d1", "localhost/30550:livecheck_d1",
]

ONE_TABLE = {"07_TABLES/LC_T.sql": "CREATE TABLE LC_T (A INTEGER);\n"}
ONE_TABLE_PLUS_GRANT = {
    "07_TABLES/LC_T.sql": "CREATE TABLE LC_T (A INTEGER);\nGRANT SELECT ON LC_T TO USER LC_USER1;\n"
}


def test_exit_zero_when_every_case_is_quiet(tmp_path):
    report = tmp_path / "report.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck", "csharp"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--report", str(report)], runner=runner, facts=FACTS)
    assert code == 0
    assert "unexpected: 0\n" in report.read_text(encoding="utf-8")


def test_exit_one_names_the_case_and_the_diff_on_stderr(tmp_path, capsys):
    report = tmp_path / "report.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, ONE_TABLE_PLUS_GRANT),
        ("localhost/30550:livecheck", "csharp"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--report", str(report)], runner=runner, facts=FACTS)
    assert code == 1
    err = capsys.readouterr().err
    assert "[PARITY] case livecheck: 1 unexpected diff(s)" in err
    assert "UNEXPECTED [table LC_T grant] only in python" in err
    assert "unexpected: 1\n" in report.read_text(encoding="utf-8")


def test_skip_d1_runs_one_case_only(tmp_path):
    report = tmp_path / "r.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--skip-d1", "--report", str(report)], runner=runner, facts=FACTS)
    assert code == 0
    text = report.read_text(encoding="utf-8")
    assert "case livecheck:" in text
    assert "case livecheck_d1" not in text


def test_partial_dump_exits_one_before_any_diffing(tmp_path, capsys):
    # A tool exiting 3 wrote a partial tree: not comparable — and the python tree
    # is not even written, so an attempted parse would crash loudly instead of
    # exiting 1.
    report = tmp_path / "report.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (3, {}),
        ("localhost/30550:livecheck", "csharp"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--report", str(report)], runner=runner, facts=FACTS)
    assert code == 1
    assert "[PARITY] case livecheck" in capsys.readouterr().err
    text = report.read_text(encoding="utf-8")
    assert "case livecheck: not comparable (python exited 3: a partial dump is not compared)" in text
    # The not-comparable case contributes no diffs: the summary counts UNEXPECTED
    # diffs, the exit rides comparability as well.
    assert "unexpected: 0\n" in text


def test_tool_failure_exits_one_with_the_case_on_stderr(tmp_path, capsys):
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck", "csharp"): (1, {}),
        ("localhost/30550:livecheck_d1", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--report", str(tmp_path / "r.txt")], runner=runner, facts=FACTS)
    assert code == 1
    assert "[PARITY] case livecheck" in capsys.readouterr().err


# ------------------------------------------------------- (f) the deltas loader

def write_toml(tmp_path, body: str, docs: tuple[str, ...] = ()) -> Path:
    root = tmp_path / "repo"
    (root / "tools" / "parity").mkdir(parents=True, exist_ok=True)
    for doc in docs:
        path = root / doc
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("the cited document\n", encoding="utf-8", newline="\n")
    toml = root / "tools" / "parity" / "deltas.toml"
    toml.write_text(body, encoding="utf-8", newline="\n")
    return toml


VALID_ROW = """\
[[delta]]
id = "r1"
python = '^GRANT SELECT ON (\\S+) TO USER'
csharp = '^GRANT SELECT ON (\\S+) TO USER'
kind = "grant-{1}"
reason = "spelling folded by normalize; docs/adr/0002-no-parity-canonical-csharp.md"
"""


def test_loader_loads_a_cited_row(tmp_path):
    toml = write_toml(tmp_path, VALID_ROW, docs=("docs/adr/0002-no-parity-canonical-csharp.md",))
    rows = load_deltas(toml)
    assert [r.id for r in rows] == ["r1"]
    assert rows[0].python_re.search("GRANT SELECT ON T TO USER X")
    assert rows[0].kind == "grant-{1}"


def test_loader_refuses_a_row_without_a_reason(tmp_path):
    body = VALID_ROW.replace('reason = "spelling folded by normalize; '
                             'docs/adr/0002-no-parity-canonical-csharp.md"\n', "")
    with pytest.raises(ValueError, match="reason"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_without_both_patterns(tmp_path):
    for field in ("python", "csharp"):
        body = VALID_ROW.replace(f"{field} = " + "'^GRANT SELECT ON (\\S+) TO USER'\n", "")
        with pytest.raises(ValueError, match=field):
            load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_an_empty_pattern(tmp_path):
    body = VALID_ROW.replace("python = '^GRANT SELECT ON (\\S+) TO USER'",
                             "python = ''")
    with pytest.raises(ValueError, match="python"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_whose_kind_invents_a_kind(tmp_path):
    body = VALID_ROW.replace('kind = "grant-{1}"', 'kind = "banana-{1}"')
    with pytest.raises(ValueError, match="frozen"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_whose_reason_names_no_existing_document(tmp_path):
    body = VALID_ROW.replace("docs/adr/0002-no-parity-canonical-csharp.md",
                             "docs/adr/9999-no-such-document.md")
    with pytest.raises(ValueError, match="document"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_duplicate_ids(tmp_path):
    body = VALID_ROW + "\n" + VALID_ROW
    with pytest.raises(ValueError, match="duplicate"):
        load_deltas(write_toml(tmp_path, body,
                               docs=("docs/adr/0002-no-parity-canonical-csharp.md",)))


def test_loader_refuses_a_placeholder_beyond_the_patterns_groups(tmp_path):
    body = VALID_ROW.replace('kind = "grant-{1}"', 'kind = "grant-{3}"')
    with pytest.raises(ValueError, match="group"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_without_an_id(tmp_path):
    body = VALID_ROW.replace('id = "r1"\n', "")
    with pytest.raises(ValueError, match="id"):
        load_deltas(write_toml(tmp_path, body))


def test_the_committed_deltas_table_loads_and_every_row_cites():
    rows = load_deltas(DELTAStoml)
    assert [r.id for r in rows] == [
        "unnamed-engine-constraint",
        "trigger-event-order",
        "index-deactivate-spelling",
        "generator-start-with",
        "fk-referential-rules",
        "trigger-sql-security",
    ]
    for row in rows:
        assert row.python and row.csharp and row.kind and row.reason
        assert row.python_re.pattern == row.python and row.csharp_re.pattern == row.csharp


def test_loaded_rows_keep_kinds_inside_the_frozen_table():
    # Every row's kind template must be able to name only frozen kinds: the
    # loader's namespace check, demonstrated on the committed table.
    rows = load_deltas(DELTAStoml)
    for row in rows:
        lead = re.split(r"\{\d+\}", row.kind, maxsplit=1)[0]
        assert any(k.startswith(lead) or lead.startswith(k) for k in FROZEN_KINDS), row.id


# ------------------------------------------------------- the record's statements

def test_parse_tree_records_carry_normalized_statements_in_file_order(tmp_path):
    tables = tmp_path / "07_TABLES"
    tables.mkdir()
    (tables / "LC_T.sql").write_text(
        'CREATE TABLE "LC_T" (A INTEGER);\nGRANT SELECT ON LC_T TO USER LC_USER1;\n',
        encoding="utf-8",
    )
    records = parse_tree(str(tmp_path))
    assert records[("table", "LC_T")].statements == [
        "CREATE TABLE LC_T (A INTEGER)",
        "GRANT SELECT ON LC_T TO USER LC_USER1",
    ]
    assert records[("table", "LC_T")].kinds == {"create-table": 1, "grant": 1}
