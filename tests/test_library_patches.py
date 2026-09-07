"""Regressions for the two firebird-lib patches added in 1.2.2.

Both defects live in catalog columns Firebird stores exactly as the parser saw
them, and firebird-lib hands both to the output verbatim. They are tested at the
property fb-dump replaces, because that property is the boundary: a library
upgrade that renames or reimplements it would take the patch away silently, and
these tests are what would notice.

Neither defect shows up while reading the dump — the file looks well formed. It
fails when the DDL is applied, which is where both were found.
"""

from __future__ import annotations

from types import SimpleNamespace

import pytest
from firebird.lib.schema import Domain, FunctionArgument, ProcedureParameter

from fb_dump import db  # noqa: F401  — importing it installs the patches


def _param(source: str | None) -> SimpleNamespace:
    return SimpleNamespace(_attributes={"RDB$DEFAULT_SOURCE": source})


def _domain(source: str | None, name: str = "RDB$42") -> SimpleNamespace:
    return SimpleNamespace(_attributes={"RDB$COMPUTED_SOURCE": source}, name=name)


@pytest.mark.parametrize("stored, expected", [
    ("=1", "1"),                        # what Firebird stores for `A INTEGER =1`
    ("= 2", "2"),                       # the only form firebird-lib handled
    ("=  -1", "-1"),
    ("DEFAULT 0", "0"),
    ("default null", "null"),
    ("=CURRENT_DATE", "CURRENT_DATE"),
    ("1", "1"),                         # no keyword at all
    ("", None),
    (None, None),
])
def test_a_parameter_default_loses_only_its_keyword(stored: str | None, expected: str | None) -> None:
    # get_sql_definition() writes `= {default}`, so a default that still carries
    # its own '=' produces `A INTEGER = =1` — unparseable.
    assert ProcedureParameter.default.fget(_param(stored)) == expected  # type: ignore[union-attr]
    assert FunctionArgument.default.fget(_param(stored)) == expected    # type: ignore[union-attr]


@pytest.mark.parametrize("stored, expected", [
    ("(A || B)", "(A || B)"),
    ("((SELECT COUNT(*) FROM T))", "((SELECT COUNT(*) FROM T))"),
    ("(iif(X, 1, 0))\r\n)", "(iif(X, 1, 0))"),          # the shape a production table stores
    ("(A)  )  ", "(A)"),
    ("(position(')', S) > 0)", "(position(')', S) > 0)"),   # ')' inside a literal
    ('(("odd)name" + 1))', '(("odd)name" + 1))'),           # and inside an identifier
    ("(A /* ) */ + 1)", "(A /* ) */ + 1)"),
    ("(A -- )\n + 1)", "(A -- )\n + 1)"),
    ("(A || '' || B)", "(A || '' || B)"),                   # doubled quote is an escape
    ("", ""),
    (None, None),
])
def test_a_computed_expression_drops_only_stray_parentheses(stored: str | None,
                                                            expected: str | None) -> None:
    assert Domain.expression.fget(_domain(stored)) == expected  # type: ignore[union-attr]


def test_dropping_stray_parentheses_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    assert Domain.expression.fget(_domain("(A))")) == "(A)"  # type: ignore[union-attr]
    assert "stray" in capsys.readouterr().err


def test_an_expression_broken_some_other_way_is_left_as_stored(
        capsys: pytest.CaptureFixture[str]) -> None:
    # Trailing text that is not just ')' means the assumption behind the patch
    # does not hold: guessing would corrupt the definition, so it is dumped as is.
    assert Domain.expression.fget(_domain("(A)) + 1")) == "(A)) + 1"  # type: ignore[union-attr]
    assert "unbalanced" in capsys.readouterr().err
