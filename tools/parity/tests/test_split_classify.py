"""Split, classify and record — the parity harness's core, pinned by tests.

The splitter is the render rules in reverse (fb_dump/render.py and its C#
descendant src/FirebirdDumpSchema/Render.cs are one renderer); the snapshot against the
committed tests/Fixtures/goldens/livecheck.tree.txt is the fidelity proof:
a mis-split that silently drops statements would make the whole harness vacuous.
"""

from pathlib import Path

import pytest

from parity_check import (
    FROZEN_KINDS,
    ObjectRecord,
    _FOLD_TABLE,
    classify,
    normalize,
    parse_tree,
    split_statements,
    split_tree_text,
)

GOLDEN = Path(__file__).resolve().parents[3] / "tests" / "Fixtures" / "goldens" / "livecheck.tree.txt"


# --------------------------------------------------------------------- splitter

def test_split_two_plain_statements():
    text = "CREATE TABLE LC_A (X INTEGER);\nGRANT SELECT ON LC_A TO USER LC_USER1;\n"
    assert split_statements(text) == [
        "CREATE TABLE LC_A (X INTEGER)",
        "GRANT SELECT ON LC_A TO USER LC_USER1",
    ]


def test_split_psql_block_shares_one_terminator():
    text = (
        "SET TERM ^ ;\n"
        "\n"
        "CREATE OR ALTER PACKAGE LC_PKG\n"
        "AS\n"
        "BEGIN\n"
        "END\n"
        "^\n"
        "\n"
        "RECREATE PACKAGE BODY LC_PKG AS\n"
        "BEGIN\n"
        "END\n"
        "^\n"
        "\n"
        "SET TERM ; ^\n"
    )
    assert split_statements(text) == [
        "CREATE OR ALTER PACKAGE LC_PKG\nAS\nBEGIN\nEND",
        "RECREATE PACKAGE BODY LC_PKG AS\nBEGIN\nEND",
    ]


def test_split_psql_fallback_terminator():
    # The renderer picks the first candidate (^~@#!%) absent from every PSQL body;
    # the splitter reads the declared terminator instead of assuming '^'.
    text = (
        "SET TERM ~ ;\n"
        "\n"
        "CREATE OR ALTER TRIGGER LC_T ACTIVE BEFORE INSERT ON LC_X\n"
        "AS\n"
        "BEGIN END\n"
        "~\n"
        "\n"
        "SET TERM ; ~\n"
    )
    assert split_statements(text) == [
        "CREATE OR ALTER TRIGGER LC_T ACTIVE BEFORE INSERT ON LC_X\nAS\nBEGIN END",
    ]


def test_split_trailing_line_comment_stays_one_statement():
    # A body ending in a line comment is rendered with the terminator on its own
    # line (render.py/_ends_in_line_comment); the inverse joins them again.
    text = "CREATE TABLE LC_T (A INTEGER) -- the a column\n;\n"
    assert split_statements(text) == ["CREATE TABLE LC_T (A INTEGER) -- the a column"]


def test_split_comment_statement_needs_no_terminator():
    text = "-- Default character set: UTF8\n\nSET SQL DIALECT 3;\n"
    assert split_statements(text) == ["-- Default character set: UTF8", "SET SQL DIALECT 3"]


def test_split_comment_between_psql_statements_reopens_the_block():
    # render.py closes the SET TERM block around a comment and reopens it.
    text = (
        "SET TERM ^ ;\n"
        "\n"
        "CREATE OR ALTER PROCEDURE LC_P\n"
        "AS\n"
        "BEGIN END\n"
        "^\n"
        "\n"
        "SET TERM ; ^\n"
        "\n"
        "-- a comment between the blocks\n"
        "\n"
        "SET TERM ^ ;\n"
        "\n"
        "CREATE OR ALTER PROCEDURE LC_Q\n"
        "AS\n"
        "BEGIN END\n"
        "^\n"
        "\n"
        "SET TERM ; ^\n"
    )
    assert split_statements(text) == [
        "CREATE OR ALTER PROCEDURE LC_P\nAS\nBEGIN END",
        "-- a comment between the blocks",
        "CREATE OR ALTER PROCEDURE LC_Q\nAS\nBEGIN END",
    ]


def test_split_tree_join_headers_are_not_statements():
    # The tree golden joins files with `-- ===== path =====` lines; they are not
    # statements of any file.
    text = (
        "-- ===== DATABASE.sql =====\n"
        "SET SQL DIALECT 3;\n"
        "\n"
        "-- ===== 01_ROLES/LC_ROLE1.sql =====\n"
        "CREATE ROLE LC_ROLE1;\n"
    )
    assert split_statements(text) == ["SET SQL DIALECT 3", "CREATE ROLE LC_ROLE1"]


def test_split_preserves_interior_blank_lines_of_a_psql_body():
    # A PSQL body is emitted verbatim between terminator lines; interior blank
    # lines belong to the statement, while the padding blanks around the
    # terminator do not.
    text = (
        "SET TERM ^ ;\n"
        "\n"
        "CREATE OR ALTER PROCEDURE LC_P\n"
        "AS\n"
        "\n"
        "BEGIN END\n"
        "^\n"
        "\n"
        "SET TERM ; ^\n"
    )
    assert split_statements(text) == ["CREATE OR ALTER PROCEDURE LC_P\nAS\n\nBEGIN END"]


def test_split_string_and_block_comment_semicolons_do_not_terminate():
    text = "CREATE DOMAIN LC_D AS VARCHAR(10) DEFAULT 'a;b' /* c;d */;\n"
    assert split_statements(text) == ["CREATE DOMAIN LC_D AS VARCHAR(10) DEFAULT 'a;b' /* c;d */"]


def test_split_string_state_carries_across_lines():
    # A literal opened on one line and closed on a later one: the semicolon inside it is content,
    # and the statement's real end is where the string has closed again. Without the carry the
    # splitter re-opens a fresh string on each line and swallows the statement that follows.
    text = (
        "CREATE TABLE LC_T (A VARCHAR(10) DEFAULT 'a\nb');\n"
        "GRANT SELECT ON LC_T TO USER LC_USER1;\n"
    )
    assert split_statements(text) == [
        "CREATE TABLE LC_T (A VARCHAR(10) DEFAULT 'a\nb')",
        "GRANT SELECT ON LC_T TO USER LC_USER1",
    ]


def test_split_bare_terminator_line_inside_a_multiline_literal_is_content():
    # The same carry, at the standalone-terminator form: a line holding only `;` inside the open
    # literal is the literal's content, not the end of the statement.
    text = (
        "COMMENT ON TABLE LC_T IS 'a\n;\nb';\n"
        "GRANT SELECT ON LC_T TO USER LC_USER1;\n"
    )
    assert split_statements(text) == [
        "COMMENT ON TABLE LC_T IS 'a\n;\nb'",
        "GRANT SELECT ON LC_T TO USER LC_USER1",
    ]


def test_split_trailing_whitespace_after_the_terminator_is_dropped_with_it():
    # Whitespace after the `;` must not keep the terminator in the statement: a kept `;` fails
    # every `$`-anchored rule (this one is alter-index-inactive).
    statements = split_statements("ALTER INDEX LC_IX_NAME INACTIVE;  \n")
    assert statements == ["ALTER INDEX LC_IX_NAME INACTIVE"]
    assert classify("index", statements[0]) == "alter-index-inactive"


def test_split_mismatched_terminator_raises():
    with pytest.raises(ValueError, match="closed with"):
        split_statements("SET TERM ^ ;\nX\n~\nSET TERM ; ~\n")


def test_split_unterminated_statement_raises():
    with pytest.raises(ValueError, match="unterminated"):
        split_statements("CREATE TABLE LC_A (X INTEGER);\nGRANT SELECT ON LC_A")


def test_split_open_psql_block_at_eof_raises():
    with pytest.raises(ValueError, match="SET TERM"):
        split_statements("SET TERM ^ ;\nCREATE OR ALTER PROCEDURE LC_P\nAS\nBEGIN END\n^\n")


def test_split_tree_text_pairs():
    text = (
        "-- ===== DATABASE.sql =====\n"
        "SET SQL DIALECT 3;\n"
        "\n"
        "-- ===== 01_ROLES/LC_ROLE1.sql =====\n"
        "CREATE ROLE LC_ROLE1;\n"
    )
    assert split_tree_text(text) == [
        ("DATABASE.sql", "SET SQL DIALECT 3;\n\n"),
        ("01_ROLES/LC_ROLE1.sql", "CREATE ROLE LC_ROLE1;\n"),
    ]


def test_split_tree_text_refuses_text_before_the_first_header():
    with pytest.raises(ValueError, match="before the first"):
        split_tree_text("SET SQL DIALECT 3;\n-- ===== DATABASE.sql =====\n")


# ------------------------------------------------------------------ normalize

def test_normalize_unquotes_and_uppercases_identifiers():
    assert normalize('ALTER TABLE "MiXeD Case" ADD PRIMARY KEY ("Id")') == (
        "ALTER TABLE MIXED CASE ADD PRIMARY KEY (ID)"
    )


def test_normalize_drops_position_entirely():
    # 1.x always spells `POSITION {n or 0}` (categories.py), 2.0 only when nonzero:
    # the same rule masks both.
    assert (
        normalize("CREATE OR ALTER TRIGGER X ACTIVE BEFORE INSERT POSITION 0 ON T AS BEGIN END")
        == normalize("CREATE OR ALTER TRIGGER X ACTIVE BEFORE INSERT ON T AS BEGIN END")
        == "CREATE OR ALTER TRIGGER X ACTIVE BEFORE INSERT ON T AS BEGIN END"
    )
    assert "POSITION" not in normalize("CREATE OR ALTER TRIGGER X ACTIVE AFTER UPDATE POSITION 12 ON T AS BEGIN END")


def test_normalize_sorts_and_dedupes_trigger_events():
    # ADR-0002's declared-order spelling vs firebird-lib's bit order: both fold to
    # the sorted token set (ViewsPackagesTriggers.cs, categories.py:_ddl_trigger_event).
    declared = normalize("CREATE OR ALTER TRIGGER X ACTIVE AFTER INSERT OR UPDATE ON T AS BEGIN END")
    bit_order = normalize('CREATE OR ALTER TRIGGER "X" ACTIVE AFTER UPDATE OR INSERT POSITION 0 ON T AS BEGIN END')
    assert declared == bit_order == "CREATE OR ALTER TRIGGER X ACTIVE AFTER INSERT UPDATE ON T AS BEGIN END"
    ddl = normalize("CREATE OR ALTER TRIGGER X ACTIVE AFTER ALTER TABLE OR CREATE TABLE AS BEGIN END")
    assert ddl == normalize("CREATE OR ALTER TRIGGER X ACTIVE AFTER CREATE TABLE OR ALTER TABLE AS BEGIN END")


def test_normalize_drops_start_with_zero_only():
    # 1.x emits START WITH under `if start:` truthiness, 2.0 under != 0: zero folds away.
    assert normalize("CREATE SEQUENCE LC_X START WITH 0") == normalize("CREATE SEQUENCE LC_X")
    assert normalize("CREATE SEQUENCE LC_X START WITH 10") != normalize("CREATE SEQUENCE LC_X")


def test_normalize_collapses_whitespace():
    # 1.x breaks constraint clauses across lines ("... ADD CONSTRAINT LC_UQ\n  UNIQUE ...").
    assert normalize('ALTER TABLE "T" ADD CONSTRAINT "LC_UQ"\n  UNIQUE ("NAME")') == (
        "ALTER TABLE T ADD CONSTRAINT LC_UQ UNIQUE (NAME)"
    )


def test_normalize_canonicalizes_comma_spacing_outside_string_literals():
    # 1.x joins segment lists with `,` (firebird-lib's ','.join, _quote_segments untouched when
    # no quoting is needed), 2.0 with `, ` (Ddl/Constraints.cs Columns) — spelling, not semantics.
    assert normalize("CREATE INDEX LC_IX ON LC_T (A,B)") == normalize("CREATE INDEX LC_IX ON LC_T (A, B)")
    assert normalize("FOREIGN KEY (PARENT_CODE,PARENT_NAME) REFERENCES T (CODE,NAME)") == (
        "FOREIGN KEY (PARENT_CODE, PARENT_NAME) REFERENCES T (CODE, NAME)"
    )
    # A literal's contents are values: never re-spaced.
    assert normalize("COMMENT ON TABLE LC_T IS 'a,b'") == "COMMENT ON TABLE LC_T IS 'A,B'"
    assert normalize("COMMENT ON TABLE LC_T IS 'it''s,a',1") == "COMMENT ON TABLE LC_T IS 'IT''S,A', 1"


def test_normalize_folds_the_no_action_rules_from_both_sides():
    # 2.0 writes both referential rules always, spelling the catalog's RESTRICT as
    # NO ACTION (Ddl/Constraints.cs ForeignKey/Rule); 1.x writes a rule only when
    # it is not RESTRICT (firebird-lib Constraint._get_create_sql). The NO ACTION
    # spellings fold from BOTH sides, leaving every legitimate rule pair equal.
    py = normalize("ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
                   "REFERENCES LC_PARENT (ID) ON DELETE CASCADE")
    cs = normalize("ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
                   "REFERENCES LC_PARENT (ID) ON DELETE CASCADE ON UPDATE NO ACTION")
    assert py == cs
    assert normalize("ALTER TABLE T ADD FOREIGN KEY (A) REFERENCES P (B) "
                     "ON DELETE NO ACTION ON UPDATE CASCADE") == (
        "ALTER TABLE T ADD FOREIGN KEY (A) REFERENCES P (B) ON UPDATE CASCADE"
    )


def test_normalize_folds_no_action_outside_string_literals_only():
    # The re-review's probe: a literal may carry the fold's exact words — a
    # literal's contents are values, and the fold must not empty it (the same
    # rule the comma fold keeps). Outside literals the fold is unchanged.
    assert normalize("COMMENT ON TABLE LC_T IS ' ON UPDATE NO ACTION'") == (
        "COMMENT ON TABLE LC_T IS ' ON UPDATE NO ACTION'"
    )
    assert normalize("COMMENT ON TABLE LC_T IS 'x ON DELETE NO ACTION y'") == (
        "COMMENT ON TABLE LC_T IS 'X ON DELETE NO ACTION Y'"
    )
    assert normalize("ALTER TABLE T ADD FOREIGN KEY (A) REFERENCES P (B) "
                     "ON UPDATE NO ACTION") == (
        "ALTER TABLE T ADD FOREIGN KEY (A) REFERENCES P (B)"
    )


# ------------------------------------------------- normalize: the live-run folds
# Grown from the first live differential run (2026-12-02): the spelling-level pairs
# that sit inside one CREATE TABLE / CREATE DOMAIN / routine statement, where the
# differ's whole-statement pairing cannot carry a row. Each fold is symmetric (both
# sides fold alike, so equality is preserved) and literal-guarded (a value is never
# rewritten). Sources cited at the fold regexes in parity_check.py.

def test_normalize_unpads_routine_signature_parens():
    # 1.x pads `( A, B )` (firebird-lib's list rendering), 2.0 does not — both
    # fold to the unpadded form, so a padded CREATE TABLE list folds identically
    # on both sides.
    assert normalize("CREATE OR ALTER PROCEDURE LC_P ( A INTEGER, B INTEGER ) "
                     "RETURNS ( R VARCHAR(10) ) AS BEGIN END") == (
        "CREATE OR ALTER PROCEDURE LC_P (A INTEGER, B INTEGER) "
        "RETURNS (R VARCHAR(10)) AS BEGIN END"
    )
    assert normalize("CREATE TABLE LC_T ( A INTEGER )") == "CREATE TABLE LC_T (A INTEGER)"


def test_normalize_unpad_stops_at_string_literals():
    assert normalize("COMMENT ON TABLE LC_T IS '( padded )'") == (
        "COMMENT ON TABLE LC_T IS '( PADDED )'"
    )


def test_normalize_folds_the_parameter_default_spelling():
    # 1.x spells `= v` (firebird-lib), 2.0 `DEFAULT v` (Routines.cs:330); `= :var`
    # is spared — a default can never reference a variable, so a body's `= :`
    # comparisons survive verbatim.
    assert normalize("CREATE OR ALTER PROCEDURE LC_P (A INTEGER = 1) AS BEGIN END") == (
        normalize("CREATE OR ALTER PROCEDURE LC_P (A INTEGER DEFAULT 1) AS BEGIN END")
    )
    assert normalize("CREATE OR ALTER PROCEDURE LC_P (A INTEGER) AS BEGIN X = :A; END") == (
        "CREATE OR ALTER PROCEDURE LC_P (A INTEGER) AS BEGIN X = :A; END"
    )
    # a differing value is still a differing value
    assert normalize("CREATE OR ALTER PROCEDURE LC_P (A INTEGER = 1) AS BEGIN END") != (
        normalize("CREATE OR ALTER PROCEDURE LC_P (A INTEGER DEFAULT 2) AS BEGIN END")
    )


def test_normalize_folds_array_bounds_to_the_spelled_form():
    # 1.x omits a lower bound of 1 (`INTEGER[3, 0:4]`, `[10]`) and puts no blank
    # before the bracket; 2.0 spells both bounds always (TypeSpeller.cs:245) after
    # a blank. `[0:4]` keeps its 0 — only a bare upper bound folds.
    assert normalize("CREATE DOMAIN LC_D AS INTEGER[3, 0:4]") == (
        normalize("CREATE DOMAIN LC_D AS INTEGER [1:3, 0:4]")
    )
    assert normalize("CREATE DOMAIN LC_D AS VARCHAR(10)[10]") == (
        normalize("CREATE DOMAIN LC_D AS VARCHAR(10) [1:10]")
    )
    assert normalize("CREATE DOMAIN LC_D AS INTEGER [0:4]") == "CREATE DOMAIN LC_D AS INTEGER[0:4]"
    assert normalize("CREATE DOMAIN LC_D AS INTEGER [5:8]") == "CREATE DOMAIN LC_D AS INTEGER[5:8]"


def test_normalize_folds_the_lower_bound_on_every_array_dimension():
    # firebird-lib omits the defaulted lower bound 1 on EVERY dimension
    # (`INTEGER[3, 4]`), 2.0 spells both bounds of every dimension
    # (`INTEGER [1:3, 1:4]`): the old folds handled only the first dimension's
    # bound and the later ones stayed loud.
    assert normalize("CREATE DOMAIN LC_D AS INTEGER[3, 4]") == (
        normalize("CREATE DOMAIN LC_D AS INTEGER [1:3, 1:4]")
    )
    assert normalize("CREATE DOMAIN LC_D AS INTEGER[3, 4, 10]") == (
        normalize("CREATE DOMAIN LC_D AS INTEGER [1:3, 1:4, 1:10]")
    )


def test_normalize_folds_the_blob_spellings():
    # 1.x writes the text subtype as the keyword and names the binary subtype and
    # the default segment size; 2.0 spells SUB_TYPE 1 and omits the defaults
    # (TypeSpeller.cs). A non-default segment size survives, a differing subtype
    # stays loud, and a literal keeps its words.
    assert normalize("BLOB SUB_TYPE TEXT SEGMENT SIZE 100") == "BLOB SUB_TYPE 1 SEGMENT SIZE 100"
    assert normalize("BLOB SUB_TYPE BINARY SEGMENT SIZE 80") == "BLOB"
    assert normalize("BLOB SUB_TYPE -5 SEGMENT SIZE 80") == "BLOB SUB_TYPE -5"
    assert normalize("BLOB SUB_TYPE BINARY SEGMENT SIZE 100") == "BLOB SEGMENT SIZE 100"
    assert normalize("BLOB SUB_TYPE TEXT") != normalize("BLOB SUB_TYPE 2")
    assert normalize("COMMENT ON TABLE LC_T IS ' SUB_TYPE BINARY SEGMENT SIZE 80 '") == (
        "COMMENT ON TABLE LC_T IS ' SUB_TYPE BINARY SEGMENT SIZE 80 '"
    )


def test_normalize_folds_the_default_charset_clause_before_a_collate():
    # 1.x spells `CHARACTER SET UTF8` whenever it spells a COLLATE (firebird-lib);
    # 2.0 writes a type of the database's default character set without its
    # CHARACTER SET clause (DdlContext.cs:113). Only the clause before a COLLATE
    # folds: a comment keeps its words, WIN1251 is never touched.
    assert normalize("VARCHAR(40) CHARACTER SET UTF8 COLLATE UNICODE_CI_AI") == (
        normalize("VARCHAR(40) COLLATE UNICODE_CI_AI")
    )
    assert normalize("VARCHAR(40) CHARACTER SET UTF8 NOT NULL COLLATE UNICODE_CI_AI") == (
        normalize("VARCHAR(40) NOT NULL COLLATE UNICODE_CI_AI")
    )
    assert normalize("VARCHAR(10) CHARACTER SET WIN1251") == "VARCHAR(10) CHARACTER SET WIN1251"
    assert normalize("COMMENT ON CHARACTER SET UTF8 IS 'x'") == "COMMENT ON CHARACTER SET UTF8 IS 'X'"
    assert normalize("ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL") == (
        "ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL"
    )


def test_normalize_folds_the_identity_clauses():
    # 1.x spells the identity's default start `(START WITH 1)` and never spells the
    # implicit NOT NULL; 2.0 omits the default start (Tables.cs:23) and spells the
    # NOT NULL. A start that is not the default survives, and a plain column's own
    # NOT NULL is untouched.
    assert normalize("ID INTEGER GENERATED BY DEFAULT AS IDENTITY (START WITH 1)") == (
        normalize("ID INTEGER GENERATED BY DEFAULT AS IDENTITY NOT NULL")
    )
    assert normalize("ID INTEGER GENERATED BY DEFAULT AS IDENTITY (START WITH 100)") == (
        "ID INTEGER GENERATED BY DEFAULT AS IDENTITY (START WITH 100)"
    )
    assert normalize("ID INTEGER GENERATED BY DEFAULT AS IDENTITY (START WITH 100) NOT NULL") == (
        normalize("ID INTEGER GENERATED BY DEFAULT AS IDENTITY (START WITH 100)")
    )
    assert normalize("V VARCHAR(10) NOT NULL") == "V VARCHAR(10) NOT NULL"


def test_normalize_identity_start_fold_is_anchored_to_identity():
    # The start fold's scope, made literal: it follows AS IDENTITY. A sequence's
    # RESTART (START WITH 1) is not an identity clause — no live effect today,
    # but an ALTER SEQUENCE spelled that way keeps its words.
    assert normalize("ALTER SEQUENCE LC_S RESTART (START WITH 1)") == (
        "ALTER SEQUENCE LC_S RESTART (START WITH 1)"
    )


# --------------------------------------------------- the folds' literal guards
# One guard row per fold in parity_check.py's _FOLD_TABLE: the fold's trigger
# words sit inside a string literal, and a literal's contents are values — the
# fold must leave them exactly as written (uppercased only, as normalize() is
# allowed to be). These are regression pins, one per fold id, in the table's
# own order.

FOLD_LITERAL_GUARDS = [
    ("paren-padding",
     "COMMENT ON TABLE LC_T IS '( padded )'",
     "( PADDED )"),
    ("param-default",
     "COMMENT ON TABLE LC_T IS 'x = y'",
     "'X = Y'"),
    ("array-space",
     "COMMENT ON TABLE LC_T IS 'x [n]'",
     "'X [N]'"),
    ("array-bounds",
     "COMMENT ON TABLE LC_T IS 'a[3, 4]'",
     "'A[3, 4]'"),
    ("blob-subtype-text",
     "COMMENT ON TABLE LC_T IS ' SUB_TYPE TEXT '",
     "' SUB_TYPE TEXT '"),
    ("blob-subtype-binary",
     "COMMENT ON TABLE LC_T IS ' SUB_TYPE BINARY SEGMENT SIZE 80 '",
     "' SUB_TYPE BINARY SEGMENT SIZE 80 '"),
    ("segment-size-default",
     "COMMENT ON TABLE LC_T IS ' SEGMENT SIZE 80 '",
     "' SEGMENT SIZE 80 '"),
    ("charset-default-clause",
     "COMMENT ON TABLE LC_T IS ' CHARACTER SET UTF8 COLLATE X '",
     "' CHARACTER SET UTF8 COLLATE X '"),
    ("identity-start-one",
     "COMMENT ON TABLE LC_T IS 'AS IDENTITY (START WITH 1)'",
     "'AS IDENTITY (START WITH 1)'"),
    ("identity-not-null",
     "COMMENT ON TABLE LC_T IS 'AS IDENTITY NOT NULL'",
     "'AS IDENTITY NOT NULL'"),
]


@pytest.mark.parametrize(("fold_id", "statement", "must_keep"), FOLD_LITERAL_GUARDS,
                         ids=[row[0] for row in FOLD_LITERAL_GUARDS])
def test_the_fold_keeps_a_literal_that_carries_its_words(fold_id, statement, must_keep):
    assert must_keep in normalize(statement), fold_id


def test_the_literal_guard_table_covers_every_fold():
    # One guard per fold id, in the table's order — a fold added without its
    # guard row fails here.
    assert [row[0] for row in FOLD_LITERAL_GUARDS] == [fold_id for fold_id, _p, _r in _FOLD_TABLE]


# ------------------------------------------------------------------ classify

# The frozen kind table — one row per kind, both tools' real shapes side by side.
# 2.0's shape comes from the committed golden; 1.x's from fb_dump/render.py's
# upstreams (firebird-lib 2.0 get_sql_for, categories.py's hand-built headers).
KIND_ROWS = [
    ("role", "create-role", [
        "CREATE ROLE LC_ROLE1",
        'CREATE ROLE "lc_role1"',
    ]),
    ("collation", "create-collation", [
        "CREATE COLLATION LC_COLL FOR UTF8 FROM UNICODE "
        "CASE INSENSITIVE ACCENT INSENSITIVE 'COLL-VERSION=153.112;ICU-VERSION=71.1'",
    ]),
    ("external_function", "declare-udf", [
        "DECLARE EXTERNAL FUNCTION LC_UDF_ABS RETURNS INTEGER BY VALUE "
        "ENTRY_POINT 'ib_udf_abs' MODULE_NAME 'ib_udf'",
        "DECLARE EXTERNAL FUNCTION LC_UDF_LOWER CSTRING(255) RETURNS CSTRING(255) FREE_IT "
        "ENTRY_POINT 'ib_udf_lower' MODULE_NAME 'ib_udf'",
    ]),
    ("generator", "create-sequence", [
        "CREATE SEQUENCE LC_GEN3",
        "CREATE SEQUENCE LC_SEQ1 START WITH 10 INCREMENT BY 5",
        'CREATE SEQUENCE "LC_USER2_SEQ" START WITH 7',
    ]),
    ("exception", "create-exception", [
        "CREATE OR ALTER EXCEPTION LC_EX1 'something went wrong'",
    ]),
    ("domain", "create-domain", [
        "CREATE DOMAIN LC_DOM_CHECK AS INTEGER CHECK (VALUE BETWEEN 1 AND 10)",
        "CREATE DOMAIN LC_DOM_ARR AS INTEGER [1:3, 0:4]",
    ]),
    ("table", "create-table", [
        "CREATE TABLE LC_PLAIN (\n  A INTEGER\n)",
        "CREATE GLOBAL TEMPORARY TABLE LC_GTT_PRESERVE (\n  ID INTEGER NOT NULL\n)\nON COMMIT PRESERVE ROWS",
        "CREATE TABLE LC_EXT EXTERNAL FILE '../lc_ext.txt' (\n  A INTEGER\n)",
    ]),
    ("table", "alter-identity", [
        "ALTER TABLE LC_IDENT_ALWAYS ALTER COLUMN ID SET GENERATED ALWAYS",
        'ALTER TABLE "LC_IDENT_ALWAYS" ALTER COLUMN "ID" SET GENERATED ALWAYS',
    ]),
    ("table", "alter-increment", [
        "ALTER TABLE LC_PARENT ALTER COLUMN ID SET INCREMENT BY 2",
    ]),
    ("table", "alter-sql-security", [
        "ALTER TABLE LC_PLAIN ALTER SQL SECURITY DEFINER",
        'ALTER TABLE "LC_PLAIN" ALTER SQL SECURITY INVOKER',
    ]),
    ("table", "constraint-pk", [
        # An unnamed constraint: 1.x omits any INTEG_-prefixed name outright
        # (firebird-lib Constraint._get_create_sql) and 2.0 writes it unnamed
        # (Constraints.cs IsEngineNamed) — the spellings are one, the mapping
        # lives in the default rules; deltas.toml records the citations.
        "ALTER TABLE LC_CHILD ADD PRIMARY KEY (CHILD_ID)",
        'ALTER TABLE "LC_T" ADD PRIMARY KEY ("ID")',
    ]),
    ("table", "constraint-unique", [
        'ALTER TABLE "LC_PARENT" ADD CONSTRAINT "LC_UQ_CODE_NAME"\n  UNIQUE ("CODE", "NAME")',
        "ALTER TABLE LC_PARENT ADD CONSTRAINT LC_UQ_NAME UNIQUE (NAME)",
    ]),
    ("table", "constraint-check", [
        "ALTER TABLE LC_CHILD ADD CHECK (QTY > 0)",
        'ALTER TABLE "T" ADD CONSTRAINT "LC_CK_AMOUNT"\n  CHECK (AMOUNT >= 0)',
    ]),
    ("table", "constraint-fk", [
        # 2.0 writes both referential rules always, RESTRICT spelled NO ACTION
        # (Constraints.cs); 1.x omits a RESTRICT-equal rule (firebird-lib) —
        # normalize() folds NO ACTION from both sides, deltas.toml cites it.
        "ALTER TABLE LC_CHILD ADD CONSTRAINT LC_FK_PARENT FOREIGN KEY (PARENT_ID) "
        "REFERENCES LC_PARENT (ID) ON DELETE CASCADE ON UPDATE NO ACTION",
        "ALTER TABLE LC_CHILD ADD FOREIGN KEY (PARENT_ID) REFERENCES LC_PARENT (ID) "
        "ON DELETE CASCADE",
    ]),
    ("index", "create-index", [
        "CREATE INDEX LC_IX_COMP ON LC_CHILD (PARENT_ID, QTY)",
        "CREATE UNIQUE DESCENDING INDEX LC_IX_CODE_DESC ON LC_PARENT (CODE)",
        "CREATE INDEX LC_IX_EXPR_PARTIAL ON LC_PARENT COMPUTED BY (LOWER(CODE)) WHERE CODE IS NOT NULL",
    ]),
    ("index", "alter-index-inactive", [
        "ALTER INDEX LC_IX_NAME INACTIVE",
        'ALTER INDEX "LC_IX_NAME" INACTIVE',
    ]),
    ("procedure", "stub-external", [
        # `... EXTERNAL NAME` — UDR routines of any kind are the stub-external kind.
        "CREATE OR ALTER PROCEDURE LC_PROC_UDR (CNT INTEGER)\nRETURNS (ID INTEGER)\n"
        "EXTERNAL NAME 'udrcpp_example!gen_rows'\nENGINE UDR",
        'CREATE OR ALTER FUNCTION "LC_FN_UDR" (VAL DOUBLE PRECISION)\nRETURNS DOUBLE PRECISION\n'
        "EXTERNAL NAME 'udf_compat!UC_frac'\nENGINE UDR",
    ]),
    ("function", "create-function", [
        "CREATE OR ALTER FUNCTION LC_FN_DOUBLE (A INTEGER DEFAULT 1)\nRETURNS INTEGER\n"
        "DETERMINISTIC\nAS\nBEGIN\n  RETURN A * 2;\nEND",
        # A stub has no body: its clause is the statement's end. A PSQL function whose BODY merely
        # mentions the clause (this one, in a comment) is a create-function, never a stub-external.
        "CREATE OR ALTER FUNCTION LC_FN_COMMENTED (A INTEGER)\nRETURNS INTEGER\nAS\nBEGIN\n"
        "  -- born external: EXTERNAL NAME 'mod!fn' ENGINE UDR\n  RETURN A;\nEND",
    ]),
    ("procedure", "create-procedure", [
        "CREATE OR ALTER PROCEDURE LC_PROC_SEL (A_NN INTEGER NOT NULL)\nRETURNS (R_NAME VARCHAR(40))\n"
        "AS\nBEGIN\n  R_NAME = 'x';\n  SUSPEND;\nEND",
    ]),
    ("view", "create-view", [
        'CREATE OR ALTER VIEW LC_V_PARENT (ID, "NAME", AMOUNT, TOTAL) AS\n'
        "SELECT ID, NAME, AMOUNT, TOTAL FROM LC_PARENT",
        "CREATE OR ALTER VIEW LC_V_INV (ID, TOTAL) AS\n"
        "SELECT ID, TOTAL2 FROM LC_PARENT WHERE ID > 0 WITH CHECK OPTION",
    ]),
    ("package", "create-package", [
        "CREATE OR ALTER PACKAGE LC_PKG\nAS\nBEGIN\n  PROCEDURE P1(A INTEGER) RETURNS (B INTEGER);\nEND",
        "CREATE OR ALTER PACKAGE LC_PKG_DEF SQL SECURITY DEFINER\n"
        "AS\nBEGIN PROCEDURE P1(A INTEGER) RETURNS (B INTEGER); END",
    ]),
    ("package", "recreate-package-body", [
        "RECREATE PACKAGE BODY LC_PKG AS\nBEGIN\n  PROCEDURE P1(A INTEGER) RETURNS (B INTEGER)\n"
        "  AS\n  BEGIN\n    B = A;\n    SUSPEND;\n  END\nEND",
    ]),
    ("trigger", "create-trigger", [
        "CREATE OR ALTER TRIGGER LC_TRG_BI ACTIVE BEFORE INSERT ON LC_PARENT\nAS\nBEGIN END",
        # 1.x bit order + always POSITION vs 2.0 declared order — normalized to one spelling.
        'CREATE OR ALTER TRIGGER "LC_TRG_UIOU" ACTIVE BEFORE UPDATE OR INSERT POSITION 0 ON LC_PARENT\nAS\nBEGIN END',
        "CREATE OR ALTER TRIGGER LC_TRG_UIOU ACTIVE BEFORE INSERT OR UPDATE ON LC_PARENT\nAS\nBEGIN END",
        # DDL and database triggers.
        "CREATE OR ALTER TRIGGER LC_TRG_DDL ACTIVE AFTER CREATE TABLE OR ALTER TABLE\nAS\nBEGIN END",
        'CREATE OR ALTER TRIGGER "LC_TRG_CONN" ACTIVE ON CONNECT POSITION 0\nAS\nBEGIN END',
    ]),
    ("table", "comment", [
        "COMMENT ON TABLE LC_CHILD IS 'the child table'",
        "COMMENT ON COLUMN LC_PARENT.\"NAME\" IS 'the name, case-insensitively unique'",
        "COMMENT ON PARAMETER LC_PROC_SEL.A_ID IS 'the input'",
        "COMMENT ON TRIGGER LC_TRG_BI IS 'the bi trigger'",
    ]),
    ("table", "grant", [
        'GRANT SELECT, INSERT, UPDATE ("NAME", NOTE), DELETE, REFERENCES (ID) ON LC_PARENT TO USER LC_USER1',
        "GRANT LC_ROLE1 TO USER LC_USER1",
        "GRANT DEFAULT LC_ROLE1 TO USER LC_USER3",
        "GRANT RDB$ADMIN TO USER LC_USER3",
        "GRANT USAGE ON SEQUENCE LC_SEQ1 TO TRIGGER LC_TRG_BI",
    ]),
    ("database", "set-dialect", [
        "SET SQL DIALECT 3",
    ]),
    ("database", "charset-note", [
        "-- Default character set: UTF8",
    ]),
    ("database", "alter-charset-default", [
        "ALTER CHARACTER SET WIN1251 SET DEFAULT COLLATION PXW_CYRL",
    ]),
    ("database", "comment-database", [
        "COMMENT ON DATABASE IS 'live-check seed database'",
    ]),
    ("database", "comment-charset", [
        "COMMENT ON CHARACTER SET UTF8 IS 'the default character set'",
    ]),
]


@pytest.mark.parametrize(("category", "kind", "spellings"), KIND_ROWS, ids=[row[1] for row in KIND_ROWS])
def test_kind_table_row_classifies_both_tools_shapes(category, kind, spellings):
    for spelling in spellings:
        assert classify(category, spelling) == kind


def test_kind_table_is_complete_and_frozen():
    # One test per row above (ids = kinds); this pins the table's exact token set.
    assert set(FROZEN_KINDS) == {row[1] for row in KIND_ROWS}


def test_classify_unknown_statement_raises():
    with pytest.raises(ValueError, match="unclassifiable"):
        classify("table", "DROP TABLE LC_PLAIN")
    with pytest.raises(ValueError, match="unclassifiable"):
        classify("table", "REVOKE SELECT ON LC_PLAIN FROM USER LC_USER1")


def test_create_package_body_spelling_is_not_a_package_header():
    # Neither tool spells a body CREATE PACKAGE BODY (both use RECREATE); the header rule must
    # not count that spelling as a header — the closed table refuses it loudly instead.
    with pytest.raises(ValueError, match="unclassifiable"):
        classify("package", "CREATE PACKAGE BODY LC_PKG AS\nBEGIN END")


# ----------------------------------------------------------------- parse_tree

def test_parse_tree_numbered_layout(tmp_path):
    (tmp_path / "DATABASE.sql").write_text(
        "-- Default character set: UTF8\n\nSET SQL DIALECT 3;\n", encoding="utf-8"
    )
    roles = tmp_path / "01_ROLES"
    roles.mkdir()
    (roles / "LC_ROLE1.sql").write_text("CREATE ROLE LC_ROLE1;\n\nCOMMENT ON ROLE LC_ROLE1 IS 'x';\n", encoding="utf-8")
    tables = tmp_path / "07_TABLES"
    tables.mkdir()
    # SafeComponent keeps interior blanks: a name with a blank survives as a file.
    (tables / "MY TABLE.sql").write_text('CREATE TABLE "MY TABLE" (A INTEGER);\n', encoding="utf-8")
    (tmp_path / ".fb-dump.toml").write_text("version = 1\n", encoding="utf-8")

    records = parse_tree(str(tmp_path))
    assert set(records) == {
        ("database", "DATABASE"),
        ("role", "LC_ROLE1"),
        ("table", "MY TABLE"),
    }
    assert records[("database", "DATABASE")].kinds == {
        "charset-note": 1, "set-dialect": 1,
    }
    assert records[("database", "DATABASE")].statements == [
        "-- DEFAULT CHARACTER SET: UTF8", "SET SQL DIALECT 3",
    ]
    assert records[("role", "LC_ROLE1")].kinds == {"comment": 1, "create-role": 1}
    assert records[("role", "LC_ROLE1")].statements == [
        "CREATE ROLE LC_ROLE1", "COMMENT ON ROLE LC_ROLE1 IS 'X'",
    ]
    assert records[("table", "MY TABLE")].kinds == {"create-table": 1}


def test_parse_tree_refuses_flat_layout(tmp_path):
    (tmp_path / "LC_ROLE1.role.sql").write_text("CREATE ROLE LC_ROLE1;\n", encoding="utf-8")
    with pytest.raises(ValueError, match="numbered"):
        parse_tree(str(tmp_path))


def test_parse_tree_refuses_unknown_category_directory(tmp_path):
    (tmp_path / "14_WAT").mkdir()
    (tmp_path / "14_WAT" / "X.sql").write_text("CREATE ROLE X;\n", encoding="utf-8")
    with pytest.raises(ValueError, match="category directory"):
        parse_tree(str(tmp_path))


def test_parse_tree_refuses_a_missing_tree():
    with pytest.raises(ValueError, match="not a directory"):
        parse_tree("/nonexistent/parity-tree")


# ------------------------------------------------------------------- snapshot
# The fidelity proof: the committed C# golden, split, classified and pinned.
# Per-category counts and the exact records were read from the golden (75 files,
# 180 statements); any diff in these numbers is a reviewed change, never a
# regenerated expectation.

FILES_PER_CATEGORY = {
    "database": 1, "role": 3, "collation": 1, "external_function": 3, "generator": 4,
    "exception": 2, "domain": 9, "table": 16, "index": 7, "function": 4, "view": 3,
    "procedure": 6, "package": 4, "trigger": 12,
}

STATEMENTS_PER_CATEGORY = {
    "database": 18, "role": 9, "collation": 2, "external_function": 4, "generator": 9,
    "exception": 5, "domain": 10, "table": 68, "index": 9, "function": 7, "view": 6,
    "procedure": 10, "package": 9, "trigger": 14,
}

# The total fidelity proof: the per-file kind multiset of ALL 75 golden records, in
# one dict. Derived from the golden by the same twice-over extraction as the counts
# above (throwaway script, then this pin, cross-checked against the hand-verified
# records of Task 35); any diff is a reviewed change, never a regenerated expectation.
GOLDEN_RECORDS = {
    ("collation", "LC_COLL"): {"comment": 1, "create-collation": 1},
    ("database", "DATABASE"): {"alter-charset-default": 1, "charset-note": 1, "comment-charset": 1, "comment-database": 1, "grant": 13, "set-dialect": 1},
    ("domain", "LC_DOM_ARR"): {"comment": 1, "create-domain": 1},
    ("domain", "LC_DOM_ARR1"): {"create-domain": 1},
    ("domain", "LC_DOM_CHECK"): {"create-domain": 1},
    ("domain", "LC_DOM_D1"): {"create-domain": 1},
    ("domain", "LC_DOM_DEC"): {"create-domain": 1},
    ("domain", "LC_DOM_INT"): {"create-domain": 1},
    ("domain", "LC_DOM_NOTNULL"): {"create-domain": 1},
    ("domain", "LC_DOM_STR"): {"create-domain": 1},
    ("domain", "LC_DOM_WIN"): {"create-domain": 1},
    ("exception", "LC_EX1"): {"comment": 1, "create-exception": 1, "grant": 2},
    ("exception", "LC_EX2"): {"create-exception": 1},
    ("external_function", "LC_UDF_ABS"): {"comment": 1, "declare-udf": 1},
    ("external_function", "LC_UDF_ADD"): {"declare-udf": 1},
    ("external_function", "LC_UDF_LOWER"): {"declare-udf": 1},
    ("function", "LC_FN_DOM"): {"create-function": 1},
    ("function", "LC_FN_DOUBLE"): {"comment": 1, "create-function": 1, "grant": 2},
    ("function", "LC_FN_SQLSEC"): {"create-function": 1},
    ("function", "LC_FN_UDR"): {"stub-external": 1},
    ("generator", "LC_GEN3"): {"comment": 1, "create-sequence": 1, "grant": 1},
    ("generator", "LC_SEQ1"): {"comment": 1, "create-sequence": 1, "grant": 2},
    ("generator", "LC_SEQ2"): {"create-sequence": 1},
    ("generator", "LC_USER2_SEQ"): {"create-sequence": 1},
    ("index", "LC_IX_CODE_DESC"): {"create-index": 1},
    ("index", "LC_IX_COMP"): {"comment": 1, "create-index": 1},
    ("index", "LC_IX_EXPR"): {"create-index": 1},
    ("index", "LC_IX_EXPR_PARTIAL"): {"create-index": 1},
    ("index", "LC_IX_GTT"): {"create-index": 1},
    ("index", "LC_IX_NAME"): {"alter-index-inactive": 1, "create-index": 1},
    ("index", "LC_IX_PARTIAL"): {"create-index": 1},
    ("package", "LC_PKG"): {"comment": 1, "create-package": 1, "grant": 1, "recreate-package-body": 1},
    ("package", "LC_PKG_DEF"): {"create-package": 1, "recreate-package-body": 1},
    ("package", "LC_PKG_HEADER_ONLY"): {"create-package": 1},
    ("package", "LC_PKG_INV"): {"create-package": 1, "recreate-package-body": 1},
    ("procedure", "LC_PROC_DEF"): {"create-procedure": 1},
    ("procedure", "LC_PROC_EXEC"): {"create-procedure": 1},
    ("procedure", "LC_PROC_LONG"): {"create-procedure": 1},
    ("procedure", "LC_PROC_SEL"): {"comment": 3, "create-procedure": 1, "grant": 1},
    ("procedure", "LC_PROC_UDR"): {"stub-external": 1},
    ("procedure", "LC_USER2_PROC"): {"create-procedure": 1},
    ("role", "LC_ROLE1"): {"comment": 1, "create-role": 1, "grant": 3},
    ("role", "LC_ROLE2"): {"comment": 1, "create-role": 1, "grant": 1},
    ("role", "LC_USER2_ROLE"): {"create-role": 1},
    ("table", "LC_ARR"): {"comment": 2, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_BLOB_SUB"): {"comment": 1, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_CHILD"): {"comment": 2, "constraint-check": 1, "constraint-fk": 2, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_CIRC_A"): {"comment": 1, "constraint-fk": 1, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_CIRC_B"): {"constraint-fk": 1, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_COLL_TABLE"): {"comment": 1, "create-table": 1},
    ("table", "LC_EXT"): {"comment": 1, "create-table": 1},
    ("table", "LC_GTT_DELETE"): {"create-table": 1},
    ("table", "LC_GTT_PRESERVE"): {"comment": 2, "constraint-pk": 1, "create-table": 1, "grant": 1},
    ("table", "LC_IDENT_ALWAYS"): {"alter-identity": 1, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_PARENT"): {"alter-increment": 1, "comment": 5, "constraint-check": 1, "constraint-pk": 1, "constraint-unique": 3, "create-table": 1, "grant": 7},
    ("table", "LC_PLAIN"): {"alter-sql-security": 1, "create-table": 1},
    ("table", "LC_SELF"): {"comment": 1, "constraint-fk": 1, "constraint-pk": 1, "create-table": 1},
    ("table", "LC_UDR_TABLE"): {"create-table": 1},
    ("table", "LC_USER2_TABLE"): {"comment": 1, "constraint-pk": 1, "create-table": 1, "grant": 3},
    ("table", "LC_WIN_TABLE"): {"comment": 1, "create-table": 1},
    ("trigger", "LC_TRG_AIOUD"): {"create-trigger": 1},
    ("trigger", "LC_TRG_ANY_DDL"): {"create-trigger": 1},
    ("trigger", "LC_TRG_AU"): {"create-trigger": 1},
    ("trigger", "LC_TRG_BI"): {"comment": 1, "create-trigger": 1},
    ("trigger", "LC_TRG_CONN"): {"create-trigger": 1},
    ("trigger", "LC_TRG_DDL"): {"comment": 1, "create-trigger": 1},
    ("trigger", "LC_TRG_DISC"): {"create-trigger": 1},
    ("trigger", "LC_TRG_INACTIVE"): {"create-trigger": 1},
    ("trigger", "LC_TRG_TSTART"): {"create-trigger": 1},
    ("trigger", "LC_TRG_UDR"): {"stub-external": 1},
    ("trigger", "LC_TRG_UIOU"): {"create-trigger": 1},
    ("trigger", "LC_TRG_VIEW"): {"create-trigger": 1},
    ("view", "LC_V_ARR"): {"create-view": 1},
    ("view", "LC_V_INV"): {"create-view": 1},
    ("view", "LC_V_PARENT"): {"comment": 2, "create-view": 1, "grant": 1},
}


def golden_records(tmp_path):
    for path, body in split_tree_text(GOLDEN.read_text(encoding="utf-8")):
        target = tmp_path / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(body, encoding="utf-8", newline="\n")
    return parse_tree(str(tmp_path))


def test_golden_snapshot_inventory(tmp_path):
    records = golden_records(tmp_path)
    assert len(records) == 75
    files_per_category: dict[str, int] = {}
    statements_per_category: dict[str, int] = {}
    for record in records.values():
        files_per_category[record.category] = files_per_category.get(record.category, 0) + 1
        statements_per_category[record.category] = (
            statements_per_category.get(record.category, 0) + sum(record.kinds.values())
        )
    assert files_per_category == FILES_PER_CATEGORY
    assert statements_per_category == STATEMENTS_PER_CATEGORY
    assert sum(statements_per_category.values()) == 180


def test_golden_snapshot_every_record_exact(tmp_path):
    # The whole inventory, one record at a time: no golden file's kinds escape the pin.
    records = golden_records(tmp_path)
    assert {key: record.kinds for key, record in records.items()} == GOLDEN_RECORDS


def test_golden_snapshot_kinds_are_within_the_frozen_table(tmp_path):
    records = golden_records(tmp_path)
    used = {kind for record in records.values() for kind in record.kinds}
    assert used <= set(FROZEN_KINDS)
