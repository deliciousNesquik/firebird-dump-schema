"""The deltas table and the differ — R3's pairing contract, the report, the exit
contract, and the loader that refuses an uncited row.

The one rule every test here guards: a delta row excuses a PAIR of differing
spellings — both sides' statements exist — and never an absence. A kind present
on one side only is UNEXPECTED, even when a row exists for that kind's spelling.
"""

import os
import re
from pathlib import Path

import pytest

from parity_check import (
    CaseResult,
    DeltaRow,
    Diff,
    FROZEN_KINDS,
    ObjectRecord,
    REPO_ROOT,
    RunResult,
    _gather_facts,
    base_normalize,
    classify,
    delta_excuses,
    diff_trees,
    harness_exit,
    load_deltas,
    main,
    normalize,
    parse_tree,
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


REASON_DOC = "docs/adr/0002-no-parity-canonical-csharp.md"


def record(category: str, name: str, statements: list[str]) -> ObjectRecord:
    """One object's record, kinds derived from the statements — parse_tree's shape."""
    kinds: dict[str, int] = {}
    for statement in statements:
        kind = classify(category, statement)
        kinds[kind] = kinds.get(kind, 0) + 1
    return ObjectRecord(category, name, kinds, [normalize(s) for s in statements])


# The plan's pinned example row is gone: 1.x omits any INTEG_-prefixed constraint name
# (firebird-lib 2.0.1, Constraint._get_create_sql), so 1.x's unnamed-constraint spelling
# EQUALS 2.0's after normalization and the row is documentation (see (b) below).


# ------------------------------------------------------------------- (a) absence

def test_missing_kind_is_unexpected_even_when_a_row_exists_for_that_spelling():
    # R3/Focus 1: the row maps two PRESENT spellings; a grant only python has is
    # a diff no row can excuse.
    grant_row = make_row(
        "grant-spelling",
        r"^GRANT SELECT ON (\S+) TO USER LC_USER1$", r"^GRANT SELECT ON (\S+) TO USER LC_USER1$",
        "grant",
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
# The corrected premise: 1.x omits any INTEG_-prefixed constraint name outright
# (firebird-lib 2.0.1, Constraint._get_create_sql), so both tools spell an unnamed
# constraint the same way and the per-kind rows are documentation pinning that
# spelling — table and column list captured, the constraint's action literal.

def test_unnamed_constraint_pair_normalizes_equal_and_makes_no_diff():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        'ALTER TABLE "LC_T" ADD PRIMARY KEY (ID)',
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
    ])}
    assert diff_trees(py, cs, deltas) == []


def test_delta_row_capture_disagreement_is_a_hole_not_a_mapping():
    # The rows pin their action literally, so a PK/CHECK mix matches no row at
    # all: a hole, never a mapping.
    deltas = load_deltas(DELTAStoml)
    assert delta_excuses(
        deltas,
        "ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
        "ALTER TABLE LC_T ADD CHECK (ID > 0)",
        "constraint-pk",
    ) is None


def test_same_kind_pair_with_disagreeing_captures_is_unexpected():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_A ADD UNIQUE (CODE)",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_B ADD UNIQUE (CODE)",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.row) for d in diffs] == [("constraint-unique", None)]


def test_a_reordered_column_list_is_unexpected():
    # The review's third probe, over the rows' old free shape: the column list is
    # captured, so a reordering can neither ride nor agree.
    deltas = load_deltas(DELTAStoml)
    assert delta_excuses(
        deltas,
        "ALTER TABLE LC_T ADD UNIQUE (CODE, NAME)",
        "ALTER TABLE LC_T ADD UNIQUE (NAME, CODE)",
        "constraint-unique",
    ) is None


def test_row_matching_only_the_python_statement_excuses_nothing():
    # The row's python regex matches the py statement, but the csharp statement the
    # row would have to pair it with is not there: counts differ, UNEXPECTED.
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD PRIMARY KEY (ID)",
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


def test_equal_spellings_pair_off_before_the_remainder_regardless_of_order():
    # A same-kind statement whose spelling normalizes equal pairs off wherever it
    # sits, so one genuinely differing grant is ONE unexpected diff, not a
    # double-UNEXPECTED cross of positionally zipped pairs (no-silent-drop: the
    # differing pair is still named).
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "GRANT SELECT ON LC_T TO USER LC_USER1",
        "GRANT UPDATE ON LC_T TO USER LC_USER2",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "GRANT UPDATE ON LC_T TO USER LC_USER3",
        'GRANT SELECT ON "LC_T" TO USER "LC_USER1"',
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
    # Both sides hold the kind, in different counts: a count diff that names the
    # statements, and no pairs.
    py = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD UNIQUE (CODE)",
        "ALTER TABLE LC_T ADD UNIQUE (NAME)",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [
        "ALTER TABLE LC_T ADD UNIQUE (CODE)",
    ])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.side, d.row) for d in diffs] == [("constraint-unique", None, None)]
    assert diffs[0].detail == (
        "count python=2 csharp=1 — python: ALTER TABLE LC_T ADD UNIQUE (CODE) | "
        "ALTER TABLE LC_T ADD UNIQUE (NAME) || csharp: ALTER TABLE LC_T ADD UNIQUE (CODE)"
    )


def test_presence_diff_names_the_statements_of_the_present_side():
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [
        "GRANT SELECT ON LC_T TO USER LC_USER1",
    ])}
    cs = {("table", "LC_T"): record("table", "LC_T", [])}
    diffs = diff_trees(py, cs, deltas)
    assert [(d.kind, d.side, d.row) for d in diffs] == [("grant", "python", None)]
    detail = diffs[0].detail or ""
    assert "GRANT SELECT ON LC_T TO USER LC_USER1" in detail


# ------------------------------------------- the fk pair: mechanism, red pair
# Not the bite proof. The fixture's real LC_FK_PARENT texts, one per tool's
# shape as the sources dictate: 1.x (firebird-lib Constraint._get_create_sql)
# writes a referential rule only when it is not RESTRICT, so the ON UPDATE the
# seed left undeclared is omitted; 2.0 (Constraints.cs ForeignKey/Rule) writes
# both rules always, spelling the catalog's RESTRICT as NO ACTION. normalize()
# folds NO ACTION from BOTH sides, so the real pair is EQUAL — quiet with or
# without the fk row, which is documentation pinning that shared spelling. What
# this test proves is the mechanism, independent of the table: a red pair —
# CASCADE against SET NULL — can neither match nor agree, and the harness
# refuses it through the whole CLI chain whether the table carries the row or
# not.

PY_FK_PARENT = ("ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
                "REFERENCES LC_PARENT (ID) ON DELETE CASCADE")
CS_FK_PARENT = ("ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
                "REFERENCES LC_PARENT (ID) ON DELETE CASCADE ON UPDATE NO ACTION")
CS_FK_WRONG_ACTION = ("ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
                      "REFERENCES LC_PARENT (ID) ON DELETE SET NULL ON UPDATE NO ACTION")

FK_TREE_PY = {"07_TABLES/LC_CHILD.sql": f"{PY_FK_PARENT};\n"}
FK_TREE_CS = {"07_TABLES/LC_CHILD.sql": f"{CS_FK_PARENT};\n"}
FK_TREE_CS_WRONG = {"07_TABLES/LC_CHILD.sql": f"{CS_FK_WRONG_ACTION};\n"}


def deltas_without_row(tmp_path, row_id: str) -> Path:
    """The committed table minus one named row, as a loadable toml — citations
    resolve against this repo's root (the real cited files), so no fake tree."""
    blocks = DELTAStoml.read_text(encoding="utf-8").split("[[delta]]")
    body = "[[delta]]".join(b for b in blocks if f'id = "{row_id}"' not in b)
    toml = tmp_path / "deltas.toml"
    toml.write_text(body, encoding="utf-8", newline="\n")
    return toml


def test_mechanism_the_real_fk_pair_is_quiet_and_a_wrong_action_is_refused_regardless_of_the_table(tmp_path):
    # The mechanism, both directions of the red pair (R3): the real pair is
    # quiet because the fold leaves the spellings equal — no row engaged; the
    # red probe — CASCADE against SET NULL — is UNEXPECTED, exit 1, with or
    # without the row (the row's captured rules refuse to excuse it either way).
    def case(diffs):
        return CaseResult(name="livecheck", comparable=True, note=None, py_objects=1,
                          cs_objects=1, only_python=[], only_csharp=[], diffs=diffs)

    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_CHILD"): record("table", "LC_CHILD", [PY_FK_PARENT])}
    cs = {("table", "LC_CHILD"): record("table", "LC_CHILD", [CS_FK_PARENT])}
    assert diff_trees(py, cs, deltas) == []

    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, FK_TREE_PY),
        ("localhost/30550:livecheck", "csharp"): (0, FK_TREE_CS),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r1.txt")],
                runner=runner, facts=FACTS) == 0

    wrong = {("table", "LC_CHILD"): record("table", "LC_CHILD", [CS_FK_WRONG_ACTION])}
    bites = diff_trees(py, wrong, deltas)
    assert [(d.kind, d.row) for d in bites] == [("constraint-fk", None)]
    assert harness_exit([case(bites)]) == 1

    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, FK_TREE_PY),
        ("localhost/30550:livecheck", "csharp"): (0, FK_TREE_CS_WRONG),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r2.txt")],
                runner=runner, facts=FACTS) == 1
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, FK_TREE_PY),
        ("localhost/30550:livecheck", "csharp"): (0, FK_TREE_CS_WRONG),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r3.txt")],
                runner=runner, facts=FACTS,
                deltas_path=deltas_without_row(tmp_path, "fk-referential-rules")) == 1


# ------------------------------------------------ the generator and trigger rows
# The review's probes, over each tool's REAL shapes. 1.x's generator spelling is
# firebird-lib Sequence._get_create_sql driven by categories.py _generator
# (START WITH under truthiness, INCREMENT BY whenever the increment is not 0/1);
# 2.0's is SimpleCategories.cs (both clauses only when they differ from the
# engine's defaults, START WITH 0 folded by normalize()). 1.x's trigger headers
# are reconstructed from categories.py _trigger + firebird-lib
# Trigger._get_create_sql: `CREATE OR ALTER TRIGGER {name} FOR {relation}
# {ACTIVE|INACTIVE}` then `{events} POSITION {seq}` then the stored source —
# normalize() folds POSITION and sorts the events, so the tests feed the
# normalized fold; 2.0's are the golden's own statements, normalized the same way.

def test_the_generator_pair_is_excused_and_the_increment_is_pinned():
    deltas = load_deltas(DELTAStoml)
    excusing = delta_excuses(deltas, "CREATE SEQUENCE LC_G START WITH 1", "CREATE SEQUENCE LC_G",
                             "create-sequence")
    assert excusing is not None and excusing.id == "generator-start-with"
    excusing = delta_excuses(deltas, "CREATE SEQUENCE LC_G START WITH 1 INCREMENT BY 5",
                             "CREATE SEQUENCE LC_G INCREMENT BY 5", "create-sequence")
    assert excusing is not None and excusing.id == "generator-start-with"


def test_a_wrong_increment_is_unexpected():
    # The review's red probe: the increment rides the capture on both sides, so a
    # pair whose INCREMENT BY disagrees can neither match nor agree.
    deltas = load_deltas(DELTAStoml)
    assert delta_excuses(deltas, "CREATE SEQUENCE LC_G START WITH 1 INCREMENT BY 5",
                         "CREATE SEQUENCE LC_G INCREMENT BY 7", "create-sequence") is None


def test_a_start_with_10_pair_is_equal_and_needs_no_row():
    deltas = load_deltas(DELTAStoml)
    py = {("generator", "LC_SEQ1"): record("generator", "LC_SEQ1",
                                           ["CREATE SEQUENCE LC_SEQ1 START WITH 10 INCREMENT BY 5"])}
    cs = {("generator", "LC_SEQ1"): record("generator", "LC_SEQ1",
                                           ["CREATE SEQUENCE LC_SEQ1 START WITH 10 INCREMENT BY 5"])}
    assert diff_trees(py, cs, deltas) == []


def _normalized(text: str) -> str:
    return normalize(text)


PY_AIOUD_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_AIOUD FOR LC_PARENT ACTIVE\n"
                "AFTER DELETE OR UPDATE OR INSERT POSITION 0\n"
                "AS\nBEGIN\n    /* nothing */\nEND")
CS_AIOUD_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_AIOUD ACTIVE AFTER INSERT OR UPDATE OR DELETE "
                "ON LC_PARENT SQL SECURITY INVOKER\nAS\nBEGIN\n    /* nothing */\nEND")
PY_AU_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_AU FOR LC_PARENT ACTIVE\n"
             "AFTER UPDATE POSITION 1\nAS\nBEGIN\n    /* nothing */\nEND")
CS_AU_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_AU ACTIVE AFTER UPDATE POSITION 1 ON LC_PARENT\n"
             "AS\nBEGIN\n    /* nothing */\nEND")
PY_UIOU_RAW = ('CREATE OR ALTER TRIGGER "LC_TRG_UIOU" FOR "LC_PARENT" ACTIVE\n'
               "BEFORE UPDATE OR INSERT POSITION 0\nAS\nBEGIN\n    /* nothing */\nEND")
CS_UIOU_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_UIOU ACTIVE BEFORE UPDATE OR INSERT ON LC_PARENT\n"
               "AS\nBEGIN\n    /* nothing */\nEND")
PY_INACTIVE_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_INACTIVE FOR LC_CHILD INACTIVE\n"
                   "BEFORE DELETE POSITION 0\nAS\nBEGIN\n    /* nothing */\nEND")
CS_INACTIVE_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_INACTIVE INACTIVE BEFORE DELETE ON LC_CHILD\n"
                   "AS\nBEGIN\n    /* nothing */\nEND")
PY_UDR_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_UDR FOR LC_UDR_TABLE ACTIVE\n"
              "BEFORE INSERT POSITION 0\nEXTERNAL NAME 'udrcpp_example!replicate_persons'\nENGINE UDR")
CS_UDR_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_UDR ACTIVE BEFORE INSERT ON LC_UDR_TABLE\n"
              "EXTERNAL NAME 'udrcpp_example!replicate_persons'\nENGINE UDR")
PY_BI_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_BI FOR LC_PARENT ACTIVE\n"
             "BEFORE INSERT POSITION 0\nAS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND")
CS_BI_RAW = ("CREATE OR ALTER TRIGGER LC_TRG_BI ACTIVE BEFORE INSERT ON LC_PARENT\n"
             "AS\nBEGIN\n    IF (NEW.NAME IS NULL) THEN NEW.NAME = 'unnamed';\nEND")


def test_the_real_dml_trigger_pairs_are_excused():
    # All the fixture's DML shapes: with and without POSITION (normalize drops it
    # from both headers), INACTIVE, the declared-order events after the mask
    # (bit order vs declared order fold to one spelling), the SQL SECURITY
    # variant (its own test below), and the external tail — whose pair is
    # stub-external bucketed, so it rides its own stub row, never a
    # create-trigger row.
    deltas = load_deltas(DELTAStoml)
    for py_raw, cs_raw, row_id in (
        (PY_BI_RAW, CS_BI_RAW, "trigger-event-order"),
        (PY_AU_RAW, CS_AU_RAW, "trigger-event-order"),
        (PY_UIOU_RAW, CS_UIOU_RAW, "trigger-event-order"),
        (PY_INACTIVE_RAW, CS_INACTIVE_RAW, "trigger-event-order"),
        (PY_UDR_RAW, CS_UDR_RAW, "trigger-external-stub"),
    ):
        kind = classify("trigger", py_raw)
        excusing = delta_excuses(deltas, _normalized(py_raw), _normalized(cs_raw), kind)
        assert excusing is not None, (py_raw, cs_raw)
        assert excusing.id == row_id, (py_raw, excusing.id)


def test_the_sql_security_pair_is_excused_by_its_own_row():
    deltas = load_deltas(DELTAStoml)
    excusing = delta_excuses(deltas, _normalized(PY_AIOUD_RAW), _normalized(CS_AIOUD_RAW),
                             "create-trigger")
    assert excusing is not None and excusing.id == "trigger-sql-security"


def test_the_external_trigger_pair_is_excused_by_its_own_stub_row():
    # LC_TRG_UDR's pair sits in the stub-external bucket — both spellings end
    # `EXTERNAL NAME ... ENGINE UDR`, which classify stubs — not create-trigger:
    # with the kind gate, trigger-event-order (a create-trigger row) can no
    # longer excuse it, and the stub pair rides a row of its own kind.
    deltas = load_deltas(DELTAStoml)
    excusing = delta_excuses(deltas, _normalized(PY_UDR_RAW), _normalized(CS_UDR_RAW),
                             "stub-external")
    assert excusing is not None and excusing.id == "trigger-external-stub"
    assert excusing.kind == "stub-external"


def test_a_cast_in_a_function_body_does_not_fool_the_function_row():
    # The function row's python RETURNS capture is lazy, like the csharp side's:
    # a CAST's ` AS ` in the body is not the body's start. The old greedy capture
    # split the python statement at the CAST, the captures disagreed and the pair
    # went UNEXPECTED — a loud false alarm for a body both tools spell alike.
    deltas = load_deltas(DELTAStoml)
    py = ("CREATE OR ALTER FUNCTION LC_FN_CAST (A INTEGER) RETURNS VARCHAR(10) "
          "AS BEGIN RETURN CAST(A AS VARCHAR(10)); END")
    cs = ("CREATE OR ALTER FUNCTION LC_FN_CAST (A INTEGER) RETURNS VARCHAR(10) "
          "SQL SECURITY INVOKER AS BEGIN RETURN CAST(A AS VARCHAR(10)); END")
    excusing = delta_excuses(deltas, normalize(py), normalize(cs), "create-function")
    assert excusing is not None and excusing.id == "function-sql-security"


def test_a_row_whose_kind_is_not_the_pairs_bucket_excuses_nothing():
    # The kind gate: delta_excuses is told the pair's bucket, and a row whose
    # kind names another bucket is skipped even when both its regexes match —
    # a row cannot excuse a pair its kind does not name.
    lying = make_row(
        "lying-kind",
        r"^GRANT SELECT ON (\S+) TO USER LC_USER1$", r"^GRANT SELECT ON (\S+) TO USER LC_USER1$",
        "comment",
    )
    assert delta_excuses([lying], "GRANT SELECT ON LC_T TO USER LC_USER1",
                         "GRANT SELECT ON LC_T TO USER LC_USER1", "grant") is None
    honest = make_row(
        "honest-kind",
        r"^GRANT SELECT ON (\S+) TO USER LC_USER1$", r"^GRANT SELECT ON (\S+) TO USER LC_USER1$",
        "grant",
    )
    assert delta_excuses([honest], "GRANT SELECT ON LC_T TO USER LC_USER1",
                         "GRANT SELECT ON LC_T TO USER LC_USER1", "grant") is honest


def test_a_differing_trigger_body_is_unexpected():
    deltas = load_deltas(DELTAStoml)
    other_body = _normalized(CS_BI_RAW.replace("'unnamed'", "'other'"))
    assert delta_excuses(deltas, _normalized(PY_BI_RAW), other_body, "create-trigger") is None


def test_a_differing_trigger_relation_is_unexpected():
    deltas = load_deltas(DELTAStoml)
    other_relation = _normalized(CS_BI_RAW.replace("ON LC_PARENT", "ON LC_OTHER"))
    assert delta_excuses(deltas, _normalized(PY_BI_RAW), other_relation, "create-trigger") is None


# ------------------------------------------------------------- the bite proof
# The proof of record (the re-review's probe of the real fixture pairs): with
# the committed table the fixture shows seven EXPECTED diffs — six
# trigger-event-order (LC_TRG_AU, BI, INACTIVE, UDR, UIOU, VIEW) and one
# trigger-sql-security (LC_TRG_AIOUD). The bite is those pairs: through the
# whole CLI chain, the real LC_TRG_BI pair rides trigger-event-order and the
# real LC_TRG_AIOUD pair rides trigger-sql-security — and removing that one row
# from the loaded table flips the very same pair to UNEXPECTED, exit 1, the
# pair named.

def trigger_tree(name: str, raw: str) -> dict[str, str]:
    """One trigger file as the tools write it: the PSQL body rides a SET TERM
    block, so the splitter keeps it one statement."""
    return {f"13_TRIGGERS/{name}.sql": f"SET TERM ^ ;\n{raw}\n^\nSET TERM ; ^\n"}


BI_PY_TREE = trigger_tree("LC_TRG_BI", PY_BI_RAW)
BI_CS_TREE = trigger_tree("LC_TRG_BI", CS_BI_RAW)
AIOUD_PY_TREE = trigger_tree("LC_TRG_AIOUD", PY_AIOUD_RAW)
AIOUD_CS_TREE = trigger_tree("LC_TRG_AIOUD", CS_AIOUD_RAW)


def test_bite_proof_the_real_trigger_pairs_flip_when_their_row_leaves(tmp_path):
    # Both directions, both rows, one CLI run each (R3). With the committed
    # table both real pairs are EXPECTED and the run exits 0; removing the
    # row from the loaded table flips its pair to UNEXPECTED, exit 1, the
    # pair named in the report — while the other row's pair stays EXPECTED,
    # so the flip is that row's, not the table's mere presence.
    sides = {
        ("localhost/30550:livecheck", "python"): (0, BI_PY_TREE | AIOUD_PY_TREE),
        ("localhost/30550:livecheck", "csharp"): (0, BI_CS_TREE | AIOUD_CS_TREE),
    }

    runner = scripted_runner(sides)
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r0.txt")],
                runner=runner, facts=FACTS) == 0
    report = (tmp_path / "r0.txt").read_text(encoding="utf-8")
    assert "EXPECTED(trigger-event-order) [trigger LC_TRG_BI create-trigger]" in report
    assert "EXPECTED(trigger-sql-security) [trigger LC_TRG_AIOUD create-trigger]" in report

    runner = scripted_runner(sides)
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r1.txt")],
                runner=runner, facts=FACTS,
                deltas_path=deltas_without_row(tmp_path, "trigger-event-order")) == 1
    report = (tmp_path / "r1.txt").read_text(encoding="utf-8")
    assert "UNEXPECTED [trigger LC_TRG_BI create-trigger]" in report
    assert "EXPECTED(trigger-sql-security) [trigger LC_TRG_AIOUD create-trigger]" in report

    runner = scripted_runner(sides)
    assert main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r2.txt")],
                runner=runner, facts=FACTS,
                deltas_path=deltas_without_row(tmp_path, "trigger-sql-security")) == 1
    report = (tmp_path / "r2.txt").read_text(encoding="utf-8")
    assert "UNEXPECTED [trigger LC_TRG_AIOUD create-trigger]" in report
    assert "EXPECTED(trigger-event-order) [trigger LC_TRG_BI create-trigger]" in report


# ------------------------------------------------------------------- (d) report

def test_write_report_exact_lines():
    cases = [
        CaseResult(
            name="livecheck", comparable=True, note=None, py_objects=1, cs_objects=1,
            only_python=[], only_csharp=[],
            diffs=[
                Diff(("table", "LC_CHILD"), "constraint-fk", side=None,
                     detail=f"python: {PY_FK_PARENT} || csharp: {CS_FK_PARENT}",
                     row="fk-referential-rules",
                     reason="a foreign key's referential rules: NO ACTION folds away"),
                Diff(("table", "LC_T"), "grant", side="python",
                     detail="GRANT SELECT ON LC_T TO USER LC_USER1", row=None),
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
        oracle_version="fb-dump 1.2.2", dirty=False,
    )
    assert report == (
        "fb-dump parity report — 2026-12-02\n"
        "csharp commit: abc123\n"
        "bin: /bin/fb-dump (fb-dump 2.0.0)\n"
        "oracle: /oracle (def456, fb-dump 1.2.2)\n"
        "worktree: clean\n"
        "\n"
        "case livecheck: python 1 objects, csharp 1 objects\n"
        "files only in python: none\n"
        "files only in csharp: none\n"
        f"EXPECTED(fk-referential-rules) [table LC_CHILD constraint-fk] "
        f"python: {PY_FK_PARENT} || csharp: {CS_FK_PARENT}"
        " — a foreign key's referential rules: NO ACTION folds away\n"
        "UNEXPECTED [table LC_T grant] only in python: GRANT SELECT ON LC_T TO USER LC_USER1\n"
        "case livecheck_d1: not comparable (csharp exited 3: a partial dump is not compared)\n"
        "unexpected: 1\n"
    )


def test_write_report_marks_a_dirty_worktree():
    cases = [CaseResult(name="livecheck", comparable=True, note=None, py_objects=1,
                        cs_objects=1, only_python=[], only_csharp=[], diffs=[])]
    report = write_report(
        cases, date="2026-12-02", cs_commit="abc", bin_path="/bin/fb-dump",
        bin_version="fb-dump 2.0.0", oracle_dir="/oracle", oracle_commit="def",
        oracle_version="fb-dump 1.2.2", dirty=True,
    )
    assert "worktree: dirty\n" in report


def test_diff_line_names_the_reason_and_the_statements():
    present = Diff(("table", "LC_T"), "grant", side="python",
                   detail="GRANT SELECT ON LC_T TO USER LC_USER1", row=None)
    assert present.line() == ("UNEXPECTED [table LC_T grant] only in python: "
                              "GRANT SELECT ON LC_T TO USER LC_USER1")
    excused = Diff(("table", "LC_CHILD"), "constraint-fk",
                   detail=f"python: {PY_FK_PARENT} || csharp: {CS_FK_PARENT}",
                   row="fk-referential-rules",
                   reason="a foreign key's\nreferential rules: NO ACTION folds away")
    assert excused.line() == (
        f"EXPECTED(fk-referential-rules) [table LC_CHILD constraint-fk] "
        f"python: {PY_FK_PARENT} || csharp: {CS_FK_PARENT}"
        " — a foreign key's referential rules: NO ACTION folds away"
    )


def test_gather_facts_records_whether_the_tree_is_dirty():
    facts = _gather_facts("unused-bin", REPO_ROOT, lambda *a: RunResult(0, "fb-dump 2.0.0"))
    assert isinstance(facts["dirty"], bool)


def test_write_report_lists_the_file_set_diff():
    cases = [CaseResult(
        name="livecheck", comparable=True, note=None, py_objects=2, cs_objects=1,
        only_python=[("table", "LC_U")], only_csharp=[], diffs=[],
    )]
    report = write_report(
        cases, date="2026-12-02", cs_commit="abc", bin_path="/bin/fb-dump",
        bin_version="fb-dump 2.0.0", oracle_dir="/oracle", oracle_commit="def",
        oracle_version="fb-dump 1.2.2", dirty=False,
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
    "oracle_version": "fb-dump 1.2.2", "dirty": False,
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


# ------------------------------------------------------------- the FOLDED pairs
# The report accounts for every raw pair the way rows do: a pair equal only
# under a live-run fold stands in the report as FOLDED(<ids>) — the folds no
# longer equalize silently. The proof pair is the array-bounds shape of
# LC_DOM_ARR: equal under normalize(), UNEXPECTED-spelled without the folds.

def test_a_pair_equal_only_under_a_fold_stands_in_the_report_as_folded(tmp_path):
    py_raw = "CREATE DOMAIN LC_DOM_ARR AS INTEGER[3, 4]"
    cs_raw = "CREATE DOMAIN LC_DOM_ARR AS INTEGER [1:3, 1:4]"
    assert normalize(py_raw) == normalize(cs_raw)            # equal under the folds
    assert base_normalize(py_raw) != base_normalize(cs_raw)  # UNEXPECTED without them
    tree_py = {"06_DOMAINS/LC_DOM_ARR.sql": f"{py_raw};\n"}
    tree_cs = {"06_DOMAINS/LC_DOM_ARR.sql": f"{cs_raw};\n"}
    report = tmp_path / "r.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, tree_py),
        ("localhost/30550:livecheck", "csharp"): (0, tree_cs),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(report)],
                runner=runner, facts=FACTS) == 0
    text = report.read_text(encoding="utf-8")
    assert ("FOLDED(array-bounds,array-space) [domain LC_DOM_ARR create-domain] "
            f"python: {base_normalize(py_raw)} || csharp: {base_normalize(cs_raw)}") in text


def test_a_pair_equal_without_the_folds_makes_no_folded_line(tmp_path):
    # A spelling pair the core normalization already equals (the comma fold is
    # the harness's own, pre-run) is not a fold's doing: no FOLDED line.
    tree_py = {"08_INDICES/LC_IX.sql": "CREATE INDEX LC_IX ON LC_T (A,B);\n"}
    tree_cs = {"08_INDICES/LC_IX.sql": "CREATE INDEX LC_IX ON LC_T (A, B);\n"}
    report = tmp_path / "r.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, tree_py),
        ("localhost/30550:livecheck", "csharp"): (0, tree_cs),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(report)],
                runner=runner, facts=FACTS) == 0
    assert "FOLDED" not in report.read_text(encoding="utf-8")


def test_a_pair_the_core_position_mask_equalizes_makes_no_folded_line(tmp_path):
    # The first live addendum run showed this as bare FOLDED() lines: the py
    # side's always-spelled POSITION 0 and the whitespace it leaves behind are
    # the CORE mask's work (normalize() ends by collapsing whitespace, and so
    # must base_normalize) — 1.x always spells POSITION {n or 0} on the
    # database and DDL triggers, 2.0 only when nonzero, and the pair is equal
    # before any live-run fold is consulted.
    py_raw = ("CREATE OR ALTER TRIGGER LC_TRG_DDL ACTIVE AFTER CREATE TABLE OR ALTER TABLE "
              "POSITION 0 AS\nBEGIN\n    /* nothing */\nEND")
    cs_raw = ("CREATE OR ALTER TRIGGER LC_TRG_DDL ACTIVE AFTER CREATE TABLE OR ALTER TABLE "
              "AS\nBEGIN\n    /* nothing */\nEND")
    assert normalize(py_raw) == normalize(cs_raw)
    assert base_normalize(py_raw) == base_normalize(cs_raw)  # no fold needed
    tree_py = {"13_TRIGGERS/LC_TRG_DDL.sql": "SET TERM ^ ;\n%s\n^\nSET TERM ; ^\n" % py_raw}
    tree_cs = {"13_TRIGGERS/LC_TRG_DDL.sql": "SET TERM ^ ;\n%s\n^\nSET TERM ; ^\n" % cs_raw}
    report = tmp_path / "r.txt"
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, tree_py),
        ("localhost/30550:livecheck", "csharp"): (0, tree_cs),
    })
    assert main(ARGS + ["--skip-d1", "--report", str(report)],
                runner=runner, facts=FACTS) == 0
    assert "FOLDED" not in report.read_text(encoding="utf-8")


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


def test_a_one_sided_record_with_no_statements_fails_the_harness():
    # A file one tool wrote and the other did not is an absence (R3) even when it
    # holds no statements: no kind diff can carry it, so harness_exit fails on the
    # file-set diff itself.
    py = {("table", "LC_EMPTY"): record("table", "LC_EMPTY", [])}
    cs = {}
    diffs = diff_trees(py, cs, load_deltas(DELTAStoml))
    assert diffs == []  # nothing to report per kind — the file-set diff is all there is
    case = CaseResult(name="livecheck", comparable=True, note=None, py_objects=1,
                      cs_objects=0, only_python=[("table", "LC_EMPTY")],
                      only_csharp=[], diffs=diffs)
    assert harness_exit([case]) == 1


def test_both_tools_are_invoked_with_the_numbered_layout_explicitly(tmp_path):
    seen = []

    def runner(command, cwd, out_dir):
        seen.append(list(command))
        dsn = command[command.index("-d") + 1]
        side = "python" if command[:2] == ["uv", "run"] else "csharp"
        files = FK_TREE_PY if side == "python" else FK_TREE_CS
        write_tree(Path(out_dir), files)
        return RunResult(0)

    code = main(ARGS + ["--skip-d1", "--report", str(tmp_path / "r.txt")],
                runner=runner, facts=FACTS)
    assert code == 0
    assert len(seen) == 2
    for command in seen:
        i = command.index("--layout")
        assert command[i + 1] == "numbered"


def test_a_missing_tree_is_a_parity_failure_not_a_traceback(tmp_path, capsys):
    # A tool that exits 0 but wrote no tree leaves nothing to parse: the case is
    # not comparable, one [PARITY] line, exit 1 — never an unhandled FileNotFoundError.
    runner = scripted_runner({
        ("localhost/30550:livecheck", "python"): (0, {}),
        ("localhost/30550:livecheck", "csharp"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "python"): (0, ONE_TABLE),
        ("localhost/30550:livecheck_d1", "csharp"): (0, ONE_TABLE),
    })
    code = main(ARGS + ["--report", str(tmp_path / "r.txt")], runner=runner, facts=FACTS)
    assert code == 1
    err = capsys.readouterr().err
    assert "[PARITY] case livecheck: not comparable" in err
    assert "Traceback" not in err


# ------------------------------------------------------- (f) the deltas loader

def write_toml(tmp_path, body: str, docs: tuple[str, ...] = ("docs/adr/0002-no-parity-canonical-csharp.md",)) -> Path:
    """A toml under a fake repo root, with the cited documents created there:
    PARITY_REPO_ROOT pins that root for the loader, so citation resolution is
    exercised against a chosen root rather than the toml's own parents[2]."""
    root = tmp_path / "repo"
    (root / "tools" / "parity").mkdir(parents=True, exist_ok=True)
    for doc in docs:
        path = root / doc
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("the cited document\n", encoding="utf-8", newline="\n")
    os.environ["PARITY_REPO_ROOT"] = str(root)
    toml = root / "tools" / "parity" / "deltas.toml"
    toml.write_text(body, encoding="utf-8", newline="\n")
    return toml


VALID_ROW = """\
[[delta]]
id = "r1"
python = '^GRANT SELECT ON (\\S+) TO USER LC_USER1$'
csharp = '^GRANT SELECT ON (\\S+) TO USER LC_USER1$'
kind = "grant"
reason = "spelling folded by normalize; docs/adr/0002-no-parity-canonical-csharp.md"
"""


def test_loader_loads_a_cited_row(tmp_path):
    toml = write_toml(tmp_path, VALID_ROW, docs=("docs/adr/0002-no-parity-canonical-csharp.md",))
    rows = load_deltas(toml)
    assert [r.id for r in rows] == ["r1"]
    assert rows[0].python_re.search("GRANT SELECT ON T TO USER LC_USER1")
    assert rows[0].kind == "grant"


def test_loader_refuses_a_row_without_a_reason(tmp_path):
    body = VALID_ROW.replace('reason = "spelling folded by normalize; '
                             'docs/adr/0002-no-parity-canonical-csharp.md"\n', "")
    with pytest.raises(ValueError, match="reason"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_without_both_patterns(tmp_path):
    for field in ("python", "csharp"):
        body = VALID_ROW.replace(f"{field} = " + "'^GRANT SELECT ON (\\S+) TO USER LC_USER1$'\n", "")
        with pytest.raises(ValueError, match=field):
            load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_an_empty_pattern(tmp_path):
    body = VALID_ROW.replace("python = '^GRANT SELECT ON (\\S+) TO USER LC_USER1$'",
                             "python = ''")
    with pytest.raises(ValueError, match="python"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_pattern_not_anchored_at_both_ends(tmp_path):
    # The structural guard against free tails: a pattern that does not anchor the
    # whole statement would let a row excuse text it never pins.
    for field, bad in (("python", "'GRANT SELECT ON (\\S+) TO USER LC_USER1$'"),
                       ("csharp", "'^GRANT SELECT ON (\\S+) TO USER LC_USER1'")):
        body = VALID_ROW.replace(f"{field} = '^GRANT SELECT ON (\\S+) TO USER LC_USER1$'",
                                 f"{field} = {bad}")
        with pytest.raises(ValueError, match="anchored"):
            load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_whose_kind_invents_a_kind(tmp_path):
    body = VALID_ROW.replace('kind = "grant"', 'kind = "banana"')
    with pytest.raises(ValueError, match="frozen"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_template_kind(tmp_path):
    # The kind is a literal frozen kind, checked by exact membership: a {n}
    # template is refused, never half-validated.
    body = VALID_ROW.replace('kind = "grant"', 'kind = "grant-{1}"')
    with pytest.raises(ValueError, match="frozen"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_whose_reason_names_no_existing_document(tmp_path):
    body = VALID_ROW.replace("docs/adr/0002-no-parity-canonical-csharp.md",
                             "docs/adr/9999-no-such-document.md")
    with pytest.raises(ValueError, match="document"):
        load_deltas(write_toml(tmp_path, body))


def test_loader_refuses_a_row_citing_a_src_file_that_does_not_exist(tmp_path):
    # The loader validates src/ citations like docs/ and tools/ — parity_check.py
    # cites source files as reasons, and a dead source path must fail the row even
    # when another citation in the same reason is live (the package-sql-security
    # row's dead src/FirebirdDumpSchema/Ddl/Packages.cs stayed invisible while the loader
    # only matched docs/|tools/ and accepted the row on any one live document).
    body = VALID_ROW.replace(
        "docs/adr/0002-no-parity-canonical-csharp.md",
        "src/FirebirdDumpSchema/Ddl/NoSuchFile.cs plus tools/live-check/README.md")
    with pytest.raises(ValueError, match="do not exist"):
        load_deltas(write_toml(tmp_path, body, docs=("tools/live-check/README.md",)))


def test_loader_refuses_duplicate_ids(tmp_path):
    body = VALID_ROW + "\n" + VALID_ROW
    with pytest.raises(ValueError, match="duplicate"):
        load_deltas(write_toml(tmp_path, body,
                               docs=("docs/adr/0002-no-parity-canonical-csharp.md",)))


def test_deltas_table_from_any_path_resolves_citations_against_the_repo_root(tmp_path):
    # `--deltas FILE` takes any path: a table copied to a bare tmp file — no
    # repo layout around it — loads when its citations resolve against this
    # repo's root. The old parents[2] rule resolved them against the copy's
    # own ancestors and refused the very same table.
    toml = tmp_path / "anywhere" / "deltas.toml"
    toml.parent.mkdir()
    toml.write_text(VALID_ROW, encoding="utf-8", newline="\n")
    rows = load_deltas(toml)
    assert [r.id for r in rows] == ["r1"]


def test_loader_refuses_a_row_without_an_id(tmp_path):
    body = VALID_ROW.replace('id = "r1"\n', "")
    with pytest.raises(ValueError, match="id"):
        load_deltas(write_toml(tmp_path, body))


def test_the_committed_deltas_table_loads_and_every_row_cites():
    rows = load_deltas(DELTAStoml)
    assert [r.id for r in rows] == [
        "unnamed-constraint-pk",
        "unnamed-constraint-unique",
        "unnamed-constraint-check",
        "trigger-event-order",
        "trigger-sql-security",
        "trigger-external-stub",
        "index-deactivate-spelling",
        "generator-start-with",
        "fk-referential-rules",
        "collation-pad-space",
        "comment-external-function-spelling",
        "index-direction-spelling",
        "package-sql-security",
        "procedure-sql-security",
        "function-sql-security",
        "fk-support-index",
        "unique-support-index",
    ]
    for row in rows:
        assert row.python and row.csharp and row.kind and row.reason
        assert row.python_re.pattern == row.python and row.csharp_re.pattern == row.csharp


# ------------------------------------------- rows grown from the live run (2026-12-02)
# Each row below carries one pair shape the first live differential run actually
# showed (the run's 32 UNEXPECTED pairs: 8 row shapes, the rest normalize()'s
# folds). The py statements are the oracle's spellings as firebird-lib writes
# them, the cs statements the committed golden's. The red probes pin the
# differ's guard: captures must agree, so a differing body, name or column list
# can neither match nor agree.

LIVE_PAIRS = [
    # (row id, kind, py statement, cs statement) — the run's real pairs, abridged
    # to one pair per row (the run showed: LC_COLL; LC_UDF_ABS; the six LC_IX_*;
    # LC_PKG_DEF, LC_PKG_INV; LC_PROC_DEF, LC_PROC_SEL; LC_FN_SQLSEC; the five
    # USING-INDEX foreign keys; the three LC_UQ_*).
    ("collation-pad-space", "create-collation",
     "CREATE COLLATION LC_COLL FOR UTF8 FROM UNICODE PAD SPACE "
     "CASE INSENSITIVE ACCENT INSENSITIVE 'COLL-VERSION=153.112;ICU-VERSION=71.1'",
     "CREATE COLLATION LC_COLL FOR UTF8 FROM UNICODE "
     "CASE INSENSITIVE ACCENT INSENSITIVE 'COLL-VERSION=153.112;ICU-VERSION=71.1'"),
    ("comment-external-function-spelling", "comment",
     "COMMENT ON EXTERNAL FUNCTION LC_UDF_ABS IS 'A LEGACY UDF, DECLARED AGAINST IB_UDF'",
     "COMMENT ON FUNCTION LC_UDF_ABS IS 'A LEGACY UDF, DECLARED AGAINST IB_UDF'"),
    ("index-direction-spelling", "create-index",
     "CREATE ASCENDING INDEX LC_IX_EXPR_PARTIAL ON LC_PARENT COMPUTED BY (LOWER(CODE)) WHERE CODE IS NOT NULL",
     "CREATE INDEX LC_IX_EXPR_PARTIAL ON LC_PARENT COMPUTED BY (LOWER(CODE)) WHERE CODE IS NOT NULL"),
    ("package-sql-security", "create-package",
     "CREATE OR ALTER PACKAGE LC_PKG_DEF AS BEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END",
     "CREATE OR ALTER PACKAGE LC_PKG_DEF SQL SECURITY DEFINER AS BEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END"),
    ("procedure-sql-security", "create-procedure",
     "CREATE OR ALTER PROCEDURE LC_PROC_SEL ( A_NN INTEGER NOT NULL, A_ID INTEGER = 1, "
     "A_NAME TYPE OF COLUMN LC_PARENT.NAME = NULL ) RETURNS ( R_ID INTEGER, R_CNT INTEGER ) "
     "AS BEGIN FOR SELECT ID FROM LC_PARENT WHERE ID = :A_ID INTO :R_ID DO SUSPEND; END",
     "CREATE OR ALTER PROCEDURE LC_PROC_SEL (A_NN INTEGER NOT NULL, A_ID INTEGER DEFAULT 1, "
     "A_NAME TYPE OF COLUMN LC_PARENT.NAME DEFAULT NULL) RETURNS (R_ID INTEGER, R_CNT INTEGER) "
     "SQL SECURITY INVOKER AS BEGIN FOR SELECT ID FROM LC_PARENT WHERE ID = :A_ID INTO :R_ID DO SUSPEND; END"),
    ("function-sql-security", "create-function",
     "CREATE OR ALTER FUNCTION LC_FN_SQLSEC ( A INTEGER NOT NULL ) RETURNS DECIMAL(12, 2) NOT NULL "
     "AS BEGIN RETURN A; END",
     "CREATE OR ALTER FUNCTION LC_FN_SQLSEC (A INTEGER NOT NULL) RETURNS DECIMAL(12, 2) NOT NULL "
     "SQL SECURITY INVOKER AS BEGIN RETURN A; END"),
    ("fk-support-index", "constraint-fk",
     "ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
     "REFERENCES LC_PARENT (ID) ON DELETE CASCADE ON UPDATE NO ACTION USING ASCENDING INDEX LC_FK_PARENT",
     "ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
     "REFERENCES LC_PARENT (ID) ON DELETE CASCADE"),
    ("unique-support-index", "constraint-unique",
     "ALTER TABLE LC_PARENT ADD CONSTRAINT LC_UQ_CODE UNIQUE (CODE) USING ASCENDING INDEX LC_UQ_CODE",
     "ALTER TABLE LC_PARENT ADD CONSTRAINT LC_UQ_CODE UNIQUE (CODE)"),
]


@pytest.mark.parametrize(("row_id", "kind", "py_stmt", "cs_stmt"), LIVE_PAIRS,
                         ids=[pair[0] for pair in LIVE_PAIRS])
def test_the_live_run_pairs_are_excused_by_their_rows(row_id, kind, py_stmt, cs_stmt):
    deltas = load_deltas(DELTAStoml)
    excusing = delta_excuses(deltas, normalize(py_stmt), normalize(cs_stmt), kind)
    assert excusing is not None and excusing.id == row_id


@pytest.mark.parametrize(("row_id", "kind", "py_stmt", "cs_stmt"), LIVE_PAIRS,
                         ids=[f"{pair[0]}-diff" for pair in LIVE_PAIRS])
def test_a_live_run_pair_whole_statement_round_trips_through_the_differ(row_id, kind, py_stmt, cs_stmt):
    # The pair as diff_trees sees it: one differing spelling on each side, excused
    # — and the same statement against ITSELF makes no diff at all (the folds keep
    # equal spellings equal).
    deltas = load_deltas(DELTAStoml)
    py = {("table", "LC_T"): record("table", "LC_T", [py_stmt])}
    cs = {("table", "LC_T"): record("table", "LC_T", [cs_stmt])}
    diffs = diff_trees(py, cs, deltas)
    assert len(diffs) == 1 and diffs[0].row == row_id
    assert diff_trees(py, {("table", "LC_T"): record("table", "LC_T", [py_stmt])}, deltas) == []


@pytest.mark.parametrize(("kind", "py_stmt", "cs_stmt"), [
    ("create-procedure",
     "CREATE OR ALTER PROCEDURE LC_PROC_DEF (A INTEGER) RETURNS (B VARCHAR(10)) AS BEGIN B = 'X'; END",
     "CREATE OR ALTER PROCEDURE LC_PROC_DEF (A INTEGER) RETURNS (B VARCHAR(10)) SQL SECURITY DEFINER AS BEGIN B = 'OTHER'; END"),
    ("create-index",
     "CREATE ASCENDING INDEX LC_IX_COMP ON LC_CHILD (PARENT_ID, QTY)",
     "CREATE INDEX LC_IX_OTHER ON LC_CHILD (PARENT_ID, QTY)"),
    ("constraint-unique",
     "ALTER TABLE LC_PARENT ADD CONSTRAINT LC_UQ_CODE UNIQUE (CODE) USING ASCENDING INDEX LC_UQ_CODE",
     "ALTER TABLE LC_PARENT ADD CONSTRAINT LC_UQ_CODE UNIQUE (NAME)"),
    ("constraint-fk",
     "ALTER TABLE LC_SELF ADD CONSTRAINT LC_FK_SELF FOREIGN KEY (PARENT_ID) REFERENCES LC_SELF (ID) "
     "ON DELETE SET NULL USING ASCENDING INDEX LC_FK_SELF",
     "ALTER TABLE LC_SELF ADD CONSTRAINT LC_FK_SELF FOREIGN KEY (PARENT_ID) REFERENCES LC_SELF (ID) "
     "ON DELETE CASCADE"),
    ("create-package",
     "CREATE OR ALTER PACKAGE LC_PKG_DEF AS BEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END",
     "CREATE OR ALTER PACKAGE LC_PKG_DEF SQL SECURITY DEFINER AS BEGIN PROCEDURE P2(A INTEGER) RETURNS (B INTEGER); END"),
], ids=["procedure-body", "index-name", "unique-columns", "fk-rule", "package-header"])
def test_red_pairs_stay_unexpected(kind, py_stmt, cs_stmt):
    deltas = load_deltas(DELTAStoml)
    assert delta_excuses(deltas, normalize(py_stmt), normalize(cs_stmt), kind) is None


def test_loaded_rows_keep_kinds_inside_the_frozen_table():
    # Every row's kind is a literal frozen kind — exact membership, the loader
    # enforces it, demonstrated on the committed table.
    rows = load_deltas(DELTAStoml)
    for row in rows:
        assert row.kind in FROZEN_KINDS, row.id


def test_every_committed_pattern_is_anchored_at_both_ends():
    rows = load_deltas(DELTAStoml)
    for row in rows:
        assert row.python.startswith("^") and row.python.endswith("$"), row.id
        assert row.csharp.startswith("^") and row.csharp.endswith("$"), row.id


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
