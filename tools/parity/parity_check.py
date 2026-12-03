"""The parity harness: split dumped tree files into statements, classify them
into kinds, reduce a dumped tree to one record per object, and — the differ —
compare two trees under the documented deltas table.

Everything here mirrors the render rules both tools descend from
(fb_dump/render.py and its C# descendant src/FirebirdDumpSchema/Render.cs) and the numbered
tree layout of src/FirebirdDumpSchema/Layout.cs. The harness never imports the oracle:
the oracle runs as a subprocess (see README.md); this module is stdlib-only,
Python 3.11+, LF/UTF-8/no BOM in everything it reads or writes.

The snapshot against the committed tests/Fixtures/goldens/livecheck.tree.txt
(tools/parity/tests/test_split_classify.py) is the fidelity proof; the pairing
contract is pinned by tools/parity/tests/test_differ.py — a deltas.toml row
excuses a PAIR of differing spellings, never an absence (R3).
"""

from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
import tempfile
import tomllib
from collections import Counter
from dataclasses import dataclass, field
from datetime import date
from pathlib import Path
from typing import Callable

# ---------------------------------------------------------------- constants

# The kind tokens classify() can return. The table is closed: an unknown
# statement raises, never silently kindless.
FROZEN_KINDS = frozenset({
    "create-role", "create-collation", "declare-udf", "create-sequence", "create-exception",
    "create-domain", "create-table", "alter-identity", "alter-increment", "alter-sql-security",
    "constraint-pk", "constraint-unique", "constraint-check", "constraint-fk",
    "create-index", "alter-index-inactive", "stub-external", "create-function",
    "create-procedure", "create-view", "create-package", "recreate-package-body",
    "create-trigger", "comment", "grant",
    "set-dialect", "charset-note", "alter-charset-default", "comment-database", "comment-charset",
})

# The numbered preset's category directories (Layout.cs PlainTable + the NN_ prefix),
# mapped to the canonical category keys. A tree that spells a directory differently
# is refused: the harness pins `--layout numbered` on both sides.
CATEGORY_DIRS = {
    "01_ROLES": "role",
    "02_COLLATIONS": "collation",
    "03_EXTERNAL_FUNCTIONS": "external_function",
    "04_GENERATORS": "generator",
    "05_EXCEPTIONS": "exception",
    "06_DOMAINS": "domain",
    "07_TABLES": "table",
    "08_INDICES": "index",
    "09_FUNCTIONS": "function",
    "10_VIEWS": "view",
    "11_PROCEDURES": "procedure",
    "12_PACKAGES": "package",
    "13_TRIGGERS": "trigger",
}

DATABASE_FILE = "DATABASE.sql"
DATABASE_KEY = ("database", "DATABASE")

# ----------------------------------------------------------------- splitter
# The render rules in reverse. render.py/Render.cs: plain statements end with `;`
# (on its own line when the body ends in a line comment), consecutive PSQL
# statements share one `SET TERM <t> ;` block with `<t>` between statements and
# `SET TERM ; <t>` at the end, and a statement starting with `--` is a comment
# emitted verbatim. The tree writer joins files with `-- ===== path =====` lines.

_SET_TERM_OPEN = re.compile(r"^SET TERM (\S+) ;$")
_SET_TERM_CLOSE = re.compile(r"^SET TERM ; (\S+)$")
_TREE_HEADER = re.compile(r"^-- ===== .+? =====$")
_TREE_HEADER_SPLIT = re.compile(r"^-- ===== (.+?) =====\n", re.MULTILINE)


def split_statements(file_text: str) -> list[str]:
    """One entry per statement: PSQL statements are the SET TERM blocks' bodies
    (terminator stripped, wrapper lines dropped); plain statements are the
    `;\\n`-terminated units. Blank lines and the `-- ===== path =====` headers
    the tree golden joins with are not statements. The rules mirror
    fb_dump/render.py (the one renderer both tools descend from).

    Statements come back without terminators — exactly what classify() expects.
    Malformed text raises: an unterminated statement, an unclosed SET TERM block,
    or a mismatched terminator is a loud error, never a silent mis-split.
    """
    statements: list[str] = []
    buf: list[str] = []
    terminator: str | None = None
    in_string = False
    in_block_comment = False

    def flush() -> None:
        joined = "\n".join(buf).strip()
        buf.clear()
        if joined:
            statements.append(joined)

    for line in file_text.split("\n"):
        stripped = line.strip()
        if terminator is not None:
            close = _SET_TERM_CLOSE.match(stripped)
            if close:
                if close.group(1) != terminator:
                    raise ValueError(
                        f"SET TERM block opened with {terminator!r} but closed with {close.group(1)!r}"
                    )
                flush()
                terminator = None
                continue
            if stripped == terminator:
                flush()
                continue
            # Keep the body's interior blank lines; skip the padding blanks the
            # renderer writes around bodies and terminators (buf empty = padding).
            if stripped or buf:
                buf.append(line)
            continue
        open_ = _SET_TERM_OPEN.match(stripped)
        if open_:
            if buf:
                raise ValueError(f"SET TERM opened inside an unterminated statement: {buf[-1]!r}")
            terminator = open_.group(1)
            continue
        if _TREE_HEADER.match(stripped):
            if buf:
                raise ValueError(f"tree join header inside an unterminated statement: {buf[-1]!r}")
            continue
        if not stripped:
            if buf:
                buf.append(line)  # interior blank of a multi-line plain statement
            continue
        if stripped.startswith("--") and not buf:
            statements.append(stripped)  # a comment statement, verbatim, no terminator
            continue
        # A bare `;` ends the statement only outside an open literal: a multi-line
        # string can carry a `;`-only line as its own content.
        if stripped == ";" and not in_string and not in_block_comment:
            flush()  # the standalone-terminator form: the body ended in a line comment
            continue
        buf.append(line)
        ends, in_string, in_block_comment = _plain_terminates(stripped, in_string, in_block_comment)
        if ends:
            # The terminator line stripped first: trailing whitespace after the `;`
            # must go with it, or the kept `;` fails every `$`-anchored rule.
            buf[-1] = stripped
            joined = "\n".join(buf)
            buf.clear()
            statements.append(joined[:-1].rstrip())  # drop the terminator, keep the body
    if buf:
        raise ValueError(f"unterminated statement at end of file: {buf[-1]!r}")
    if terminator is not None:
        raise ValueError(f"SET TERM block opened with {terminator!r} never closed")
    return statements


def _plain_terminates(line: str, in_string: bool, in_block_comment: bool):
    """(ends_statement, in_string_after, in_block_comment_after) for a plain-mode
    line: the statement ends iff the line's last character is `;` outside strings
    and comments. The string and block-comment states carry across lines — a
    literal opened on one line closes on a later one, and a semicolon inside it
    is content, not an end."""
    in_line_comment = False
    i, n = 0, len(line)
    while i < n:
        ch = line[i]
        if in_block_comment:
            if line.startswith("*/", i):
                in_block_comment = False
                i += 2
                continue
            i += 1
            continue
        if in_line_comment:
            break  # the rest of the line cannot hold the terminator
        if in_string:
            if ch == "'":
                if i + 1 < n and line[i + 1] == "'":  # the doubled-quote escape
                    i += 2
                    continue
                in_string = False
            i += 1
            continue
        if ch == "'":
            in_string = True
        elif line.startswith("--", i):
            in_line_comment = True
        elif line.startswith("/*", i):
            in_block_comment = True
            i += 2
            continue
        i += 1
    ends = not in_string and not in_block_comment and not in_line_comment and line.endswith(";")
    return ends, in_string, in_block_comment


def split_tree_text(text: str) -> list[tuple[str, str]]:
    """Split a joined tree text (the writer's `-- ===== path =====` form, e.g. the
    committed golden) into (path, body) pairs, in file order. Text before the
    first header, or no headers at all, raises."""
    parts = _TREE_HEADER_SPLIT.split(text)
    if parts[0].strip():
        raise ValueError(f"text before the first tree header: {parts[0][:60]!r}")
    if len(parts) == 1:
        raise ValueError("no `-- ===== path =====` headers found in tree text")
    pairs = list(zip(parts[1::2], parts[2::2]))
    if len(pairs) * 2 + 1 != len(parts):
        raise ValueError("odd tree text: a header without a body")
    return pairs


# ---------------------------------------------------------------- normalize

_QUOTED_IDENTIFIER = re.compile(r'"([^"]*)"')
_POSITION = re.compile(r"\bPOSITION \d+")
_START_WITH_ZERO = re.compile(r"\bSTART WITH 0\b")
# Everything between the trigger time (BEFORE/AFTER) and the next header word is
# the event list: DML events (INSERT/UPDATE/DELETE), DDL events ("CREATE TABLE" …)
# or ANY DDL STATEMENT, ` OR `-joined in either tool's order.
_EVENT_LIST = re.compile(r"\b(BEFORE|AFTER) (.+?)(?= (?:POSITION|ON|AS)\b|[;\n]|$)")

# The referential rules 2.0 spells where 1.x omits: 2.0 writes ON DELETE / ON UPDATE
# always, spelling the catalog's RESTRICT — what a declaration without a rule leaves —
# as NO ACTION (src/FirebirdDumpSchema/Ddl/Constraints.cs ForeignKey/Rule); 1.x writes a rule only
# when it is not RESTRICT (firebird-lib Constraint._get_create_sql). The NO ACTION
# spellings fold from BOTH sides, which leaves every legitimate rule pair equal and
# makes a genuinely different action a loud diff (deltas.toml fk-referential-rules).
_NO_ACTION_RULES = (" ON DELETE NO ACTION", " ON UPDATE NO ACTION")

# The folds the first live differential run (2026-12-02) showed and this table of
# regexes carries out, each outside string literals. Grown from observed pairs — a
# fold for a diff nobody saw is not here.
#
# 1.x pads the inside of a routine signature's parens (`( A INTEGER, B INTEGER )`,
# firebird-lib's list rendering) and 2.0 does not (Routines.cs). Layout, not
# semantics — and symmetric: both sides' CREATE TABLE lists are padded and fold
# together.
_FOLD_PAREN_SPACING = re.compile(r"\(\s+|\s+\)")


def _paren_unpad(match: "re.Match[str]") -> str:
    """The fold's replacement: `(` keeps its paren and drops the padding; so does
    `)` — one regex, two branches, one callback."""
    return "(" if match.group(0).startswith("(") else ")"
# 1.x spells a routine parameter's default `= v` (firebird-lib, RDB$DEFAULT_SOURCE's
# `=` form), 2.0 `DEFAULT v` (Routines.cs:330). The fold spells both `DEFAULT v`;
# `= :var` is spared — a default can never reference a variable, so the `= :`
# comparisons of a body are left exactly as both tools wrote them. The pattern has
# no head/body boundary: every ` = ` outside literals folds, a body's `B = 'X'`
# comparison included. Bodies spell `=` in both tools, so pairing is unaffected —
# but a reported line's `DEFAULT` may be either tool's `=` or its `DEFAULT`: the
# normalized spelling is the parity spelling, neither tool's.
_FOLD_PARAM_DEFAULT = re.compile(r" = (?!:)")
# 1.x omits an array dimension's lower bound when it is the engine's default 1 —
# on every dimension (`INTEGER[3, 4]`) — and puts no blank before the bracket; 2.0
# spells both bounds of every dimension always (`INTEGER [1:3, 1:4]`,
# TypeSpeller.cs:245) after a blank. The bounds fold carries a bare number at the
# opening bracket or directly after the `, ` separator to the spelled `1:N` form;
# a spelled bound has `:` where the bare digits end and never matches, so `[0:4]`
# keeps its 0. Brackets are array syntax alone in these statements — the only
# digits the fold can touch sit in a dimension list.
_FOLD_ARRAY_SPACE = re.compile(r"(?<=\S) (?=\[)")
_FOLD_ARRAY_BOUNDS = re.compile(r"\[(\d+)(?=[,\]])|(?<=, )(\d+)(?=[,\]])")
# BLOB spellings: 1.x writes the text subtype as the keyword (`SUB_TYPE TEXT`,
# firebird-lib) where 2.0 writes the number (`SUB_TYPE 1`, TypeSpeller.cs); 1.x names
# the binary subtype explicitly and spells the default segment size (`SUB_TYPE BINARY
# SEGMENT SIZE 80`) where 2.0 omits both defaults (TypeSpeller.cs:37 — written when
# the catalog says otherwise). The value that remains is pinned: SUB_TYPE 1 vs -5
# still disagrees loudly, SEGMENT SIZE 100 survives both sides.
_FOLD_SUBTYPE_TEXT = re.compile(r"\bSUB_TYPE TEXT\b")
_FOLD_SUBTYPE_BINARY = re.compile(r" SUB_TYPE BINARY\b")
_FOLD_SEGMENT_DEFAULT = re.compile(r" SEGMENT SIZE 80\b")
# The database's default character set: 1.x spells `CHARACTER SET UTF8` on a column
# or domain whenever it spells a COLLATE (firebird-lib), 2.0 writes a type of the
# database's default character set without its CHARACTER SET clause
# (DdlContext.cs:113). The fold drops the default-set clause only where a COLLATE
# follows — `COMMENT ON CHARACTER SET UTF8` and the charset note keep their words,
# and a genuinely differing set (WIN1251) is never touched.
_FOLD_CHARSET_DEFAULT = re.compile(r"CHARACTER SET UTF8 (?=(?:NOT NULL )?COLLATE )")
# The identity column's start and its NOT NULL: 1.x spells `(START WITH 1)` (the
# engine's default start, under truthiness) and never spells the implicit NOT NULL;
# 2.0 omits the default start (Tables.cs:23 — "(START WITH n)" when the engine kept
# a start that is not its default) and spells the NOT NULL every identity column
# carries. The start fold is anchored to AS IDENTITY — a sequence's RESTART
# (START WITH 1) is not an identity clause and keeps its words — and each side's
# extra clause folds away; a start that is not 1 or 100-scale games —
# `(START WITH 100)` — is untouched, and START WITH 0 keeps the sequence fold's
# handling.
_FOLD_IDENTITY_START_ONE = re.compile(r"(?<=AS IDENTITY) \(START WITH 1\)")
_FOLD_IDENTITY_NOT_NULL = re.compile(r"( AS IDENTITY(?: \(START WITH \d+\))?) NOT NULL")


def _array_bounds(match: "re.Match[str]") -> str:
    """The array bounds fold's replacement: the matched bare number — first or
    later dimension — gains the spelled `1:` lower bound. The first alternative
    consumed the opening bracket, so it comes back."""
    return f"[1:{match.group(1)}" if match.group(1) is not None else f"1:{match.group(2)}"


# The live-run folds as one table — (id, pattern, replacement) in normalize()'s
# application order, each id the report's name for the fold and each pattern
# carrying its citations in the comments above. The report pass re-runs the
# normalization with this table disabled and names, per pair, the ids that fired:
# a pair equal only under these folds stands in the report as FOLDED(<ids>)
# instead of escaping it without a trace.
_FOLD_TABLE: tuple[tuple[str, "re.Pattern[str]", object], ...] = (
    ("paren-padding", _FOLD_PAREN_SPACING, _paren_unpad),
    ("param-default", _FOLD_PARAM_DEFAULT, " DEFAULT "),
    ("array-space", _FOLD_ARRAY_SPACE, ""),
    ("array-bounds", _FOLD_ARRAY_BOUNDS, _array_bounds),
    ("blob-subtype-text", _FOLD_SUBTYPE_TEXT, "SUB_TYPE 1"),
    ("blob-subtype-binary", _FOLD_SUBTYPE_BINARY, ""),
    ("segment-size-default", _FOLD_SEGMENT_DEFAULT, ""),
    ("charset-default-clause", _FOLD_CHARSET_DEFAULT, ""),
    ("identity-start-one", _FOLD_IDENTITY_START_ONE, ""),
    ("identity-not-null", _FOLD_IDENTITY_NOT_NULL, r"\1"),
)


def base_normalize(statement: str) -> str:
    """normalize() without the live-run folds: identifiers unquoted and uppercased,
    whitespace collapsed, comma spacing canonicalized outside literals, trigger
    events sorted and deduped, POSITION and START WITH 0 dropped, the referential
    NO ACTION folded from both sides — the harness's core understanding, each rule
    cited in deltas.toml's rows or the default rules and all of it pre-dating the
    first live run. Two statements equal here are equal whatever the folds do;
    two equal only after normalize()'s fold table are the report's FOLDED pairs.
    The rule drops above leave their spaces behind (POSITION n becomes one blank);
    like normalize(), base_normalize ends by collapsing whitespace — a pair the
    core mask equalizes is equal HERE, not only after the folds.
    """
    text = " ".join(statement.split())
    text = _QUOTED_IDENTIFIER.sub(r"\1", text).upper()
    text = _EVENT_LIST.sub(_canon_events, text)
    text = _POSITION.sub(" ", text)
    text = _START_WITH_ZERO.sub(" ", text)
    text = _fold_commas_outside_literals(text)
    text = _drop_rules_outside_literals(text, _NO_ACTION_RULES)
    return " ".join(text.split())


def _canon_events(match: re.Match[str]) -> str:
    events = sorted(set(match.group(2).split(" OR ")))
    return f"{match.group(1)} {' '.join(events)}"


def _fold_commas_outside_literals(text: str) -> str:
    """`A,B` → `A, B` outside string literals: 1.x joins segment lists with `,`
    (firebird-lib's ','.join), 2.0 with `, ` (Ddl/Constraints.cs Columns) —
    spelling, not semantics. A literal's contents are values, never re-spaced;
    the doubled-quote escape keeps the string state honest."""
    parts: list[str] = []
    in_string = False
    i, n = 0, len(text)
    while i < n:
        ch = text[i]
        parts.append(ch)
        if in_string:
            if ch == "'":
                if i + 1 < n and text[i + 1] == "'":  # the doubled-quote escape
                    parts.append("'")
                    i += 2
                    continue
                in_string = False
        elif ch == "'":
            in_string = True
        elif ch == ",":
            j = i + 1
            while j < n and text[j] == " ":
                j += 1
            parts.append(" ")
            i = j
            continue
        i += 1
    return "".join(parts)


def _drop_rules_outside_literals(text: str, rules: tuple[str, ...]) -> str:
    """Each rule sequence dropped where it sits OUTSIDE string literals — the
    same string-state walk the comma fold uses (quote state, the doubled-quote
    escape). A literal's contents are values: the plain str.replace this walk
    replaces would empty a comment whose text merely carries the words — not a
    spelling fold, so the fold stops at the quote."""
    parts: list[str] = []
    in_string = False
    i, n = 0, len(text)
    while i < n:
        if not in_string:
            matched = next((r for r in rules if text.startswith(r, i)), None)
            if matched is not None:
                i += len(matched)
                continue
        ch = text[i]
        parts.append(ch)
        if in_string:
            if ch == "'":
                if i + 1 < n and text[i + 1] == "'":  # the doubled-quote escape
                    parts.append("'")
                    i += 2
                    continue
                in_string = False
        elif ch == "'":
            in_string = True
        i += 1
    return "".join(parts)


def _sub_outside_literals(text: str, pattern: "re.Pattern[str]", replacement) -> str:
    """pattern.sub(replacement) applied to the text OUTSIDE string literals — the
    same string-state walk the comma fold uses (quote state, the doubled-quote
    escape). A literal's contents are values, never rewritten: the walk emits every
    literal untouched and the fold stops at the quote, so a comment whose text
    merely carries the words keeps them."""
    parts: list[str] = []
    in_string = False
    segment_start = 0
    i, n = 0, len(text)
    while i < n:
        ch = text[i]
        if in_string:
            if ch == "'":
                if i + 1 < n and text[i + 1] == "'":  # the doubled-quote escape
                    i += 2
                    continue
                parts.append(text[segment_start:i + 1])  # the literal, verbatim
                segment_start = i + 1
                in_string = False
            i += 1
            continue
        if ch == "'":
            parts.append(pattern.sub(replacement, text[segment_start:i]))
            segment_start = i
            in_string = True
        i += 1
    parts.append(pattern.sub(replacement, text[segment_start:]))
    return "".join(parts)


def normalize(statement: str) -> str:
    """The parity spelling of a statement, identical for both tools: identifiers
    unquoted and uppercased (firebird-lib quotes everything, the C# side quotes
    only when needed); whitespace collapsed (1.x breaks constraint clauses across
    lines); comma spacing canonicalized outside string literals (1.x joins segment
    lists with `,`, 2.0 with `, ` — spelling, not semantics); trigger event lists
    sorted and deduped (ADR-0002's declared order vs
    firebird-lib's bit order — ViewsPackagesTriggers.cs,
    categories.py:_ddl_trigger_event); `POSITION n` dropped (1.x always spells
    `POSITION {n or 0}`, categories.py:352, 2.0 only when nonzero); `START WITH 0`
    dropped (1.x emits it under `if start:` truthiness, 2.0 under != 0); a
    referential rule NO ACTION folded from both sides, outside string literals
    (Constraints.cs writes the rules always, RESTRICT spelled NO ACTION,
    firebird-lib omits RESTRICT-equal ones — see _NO_ACTION_RULES; the fold is
    the same string-state walk the comma fold uses, so a literal carrying the
    words is not emptied).

    The folds the first live run (2026-12-02) added — each outside string literals,
    sources cited at the regexes above: a routine signature's paren padding (1.x
    pads `( A, B )`, 2.0 does not); a parameter default's `=` spelling (1.x) folded
    to `DEFAULT` (2.0), sparing `= :var` — and, having no head/body boundary, folding
    a body's `B = 'x'` too: bodies spell `=` in both tools, so pairing is unaffected,
    but a reported line's DEFAULT may be either tool's spelling; an array dimension's
    omitted lower bound 1 on every dimension and the missing pre-bracket blank (1.x)
    folded to 2.0's always-spelled `[1:N` bounds; the BLOB subtype keyword TEXT (1.x)
    folded to the number 1 (2.0), the explicit binary subtype and the default
    SEGMENT SIZE 80 (1.x) folded to 2.0's omission of the defaults; the database
    default character set's clause (`CHARACTER SET UTF8` before a COLLATE, 1.x)
    folded to 2.0's omission; an identity column's default start `(START WITH 1)`
    (1.x) folded to 2.0's omission and the implicit identity NOT NULL (2.0) folded
    to 1.x's omission.

    Deliberately lossy: string-literal contents may be uppercased, and a literal
    containing double quotes or the words POSITION/BEFORE/AFTER could be touched —
    kinds do not read literals, and neither do the documented deltas.

    The body is base_normalize() plus _FOLD_TABLE: the fold table's entries carry
    the ids the report names, and a pair equal only under them is a FOLDED pair
    (see folded_diffs), never a silent one.
    """
    text = base_normalize(statement)
    for _fold_id, pattern, replacement in _FOLD_TABLE:
        text = _sub_outside_literals(text, pattern, replacement)
    return " ".join(text.split())


# ---------------------------------------------------------------- classifier

# The default rule list, in order. Each entry (regex on the normalized statement,
# kind). The rules classify BOTH tools' real output on the fixture without any
# delta row — the spelling deltas normalize away inside normalize(); deltas.toml
# (Task 36) records the citations, not the mappings.
_DEFAULT_RULES = [
    # DATABASE.sql first: its statement shapes are unique.
    (re.compile(r"^-- DEFAULT CHARACTER SET: "), "charset-note"),
    (re.compile(r"^SET SQL DIALECT \d+$"), "set-dialect"),
    (re.compile(r"^ALTER CHARACTER SET .+ SET DEFAULT COLLATION "), "alter-charset-default"),
    (re.compile(r"^COMMENT ON DATABASE "), "comment-database"),
    (re.compile(r"^COMMENT ON CHARACTER SET "), "comment-charset"),
    (re.compile(r"^COMMENT ON "), "comment"),
    (re.compile(r"^GRANT "), "grant"),
    # Legacy UDFs declare with ENTRY_POINT/MODULE_NAME; UDR routines of any kind
    # (procedure, function, trigger) carry `EXTERNAL NAME` — the stub-external kind.
    # A stub has no body, so its clause is the statement's end: `... ENGINE <engine>`
    # closes the statement. A PSQL routine whose body merely mentions the clause (a
    # comment among it) does not end that way and stays create-function/create-procedure.
    (re.compile(r"^DECLARE EXTERNAL FUNCTION "), "declare-udf"),
    (re.compile(r" EXTERNAL NAME \S+ ENGINE \S+$"), "stub-external"),
    (re.compile(r"^CREATE (?:OR ALTER )?COLLATION "), "create-collation"),
    (re.compile(r"^CREATE (?:OR ALTER )?ROLE "), "create-role"),
    (re.compile(r"^CREATE (?:OR ALTER )?SEQUENCE "), "create-sequence"),
    (re.compile(r"^CREATE (?:OR ALTER )?EXCEPTION "), "create-exception"),
    (re.compile(r"^CREATE (?:OR ALTER )?DOMAIN "), "create-domain"),
    (re.compile(r"^CREATE (?:GLOBAL TEMPORARY )?TABLE "), "create-table"),
    (re.compile(r"^ALTER INDEX .+ INACTIVE$"), "alter-index-inactive"),
    (re.compile(r"^CREATE (?:UNIQUE |ASCENDING |DESCENDING )*INDEX "), "create-index"),
    (re.compile(r"^ALTER TABLE .+ ALTER COLUMN .+ SET GENERATED ALWAYS"), "alter-identity"),
    (re.compile(r"^ALTER TABLE .+ ALTER COLUMN .+ SET INCREMENT BY "), "alter-increment"),
    (re.compile(r"^ALTER TABLE .+ ALTER SQL SECURITY "), "alter-sql-security"),
    # Constraints: a constraint the declaration named is written `ADD CONSTRAINT name`
    # by both tools; one the engine named itself (INTEG_<n>) is written unnamed by
    # BOTH — firebird-lib omits any INTEG_-prefixed name (schema.py
    # Constraint._get_create_sql), 2.0 only for INTEG_<digits> (Constraints.cs
    # IsEngineNamed) — one rule per constraint kind covers all the spellings.
    (re.compile(r"^ALTER TABLE .+ ADD (?:CONSTRAINT .+ )?PRIMARY KEY"), "constraint-pk"),
    (re.compile(r"^ALTER TABLE .+ ADD (?:CONSTRAINT .+ )?UNIQUE"), "constraint-unique"),
    (re.compile(r"^ALTER TABLE .+ ADD (?:CONSTRAINT .+ )?CHECK"), "constraint-check"),
    (re.compile(r"^ALTER TABLE .+ ADD (?:CONSTRAINT .+ )?FOREIGN KEY"), "constraint-fk"),
    (re.compile(r"^CREATE (?:OR ALTER )?FUNCTION "), "create-function"),
    (re.compile(r"^CREATE (?:OR ALTER )?PROCEDURE "), "create-procedure"),
    (re.compile(r"^CREATE (?:OR ALTER )?VIEW "), "create-view"),
    # `BODY` is not a header: neither tool spells a body CREATE PACKAGE BODY (both
    # use RECREATE), so that spelling must not classify create-package — the closed
    # table refuses it loudly instead.
    (re.compile(r"^CREATE (?:OR ALTER )?PACKAGE (?!BODY )"), "create-package"),
    (re.compile(r"^RECREATE PACKAGE BODY "), "recreate-package-body"),
    (re.compile(r"^CREATE (?:OR ALTER )?TRIGGER "), "create-trigger"),
]


def classify(category: str, statement: str) -> str:
    """The kind token for one statement of one object, e.g. 'create-table',
    'constraint-pk', 'grant', 'comment', 'recreate-package-body'. `statement` is
    a terminator-free splitter output. The default rule list classifies BOTH
    tools' real output on the fixture without any delta row — the spelling deltas
    normalize away inside normalize(); deltas.toml records the citations and pins
    the pair shapes for the differ, it is not a classification input. `category`
    is carried for future category-specific rules; every statement shape is
    unique today, the rules need no category.

    The kind table is closed: a statement no rule classifies raises ValueError.
    """
    normalized = normalize(statement)
    for pattern, kind in _DEFAULT_RULES:
        if pattern.search(normalized):
            return kind
    raise ValueError(f"unclassifiable statement ({category}): {statement[:120]!r}")


# ------------------------------------------------------------------ records


@dataclass
class ObjectRecord:
    """What the differ (Task 36) consumes: one dumped object's statements and
    their kinds. `statements` holds the normalized spellings (normalize()), in
    file order — the differ pairs same-kind statements from it; `kinds` is the
    multiset derived from them (the multiset the snapshot pins). `raws` holds
    the splitter's statements before normalize(), parallel to `statements` —
    the report pass (folded_diffs) reads them to name the pairs the fold
    table, not the core rules, makes equal."""

    category: str          # "table", "procedure", ... — from the numbered dir name
    name: str              # file stem, uppercased
    kinds: dict[str, int]  # kind -> count (a multiset)
    statements: list[str] = field(default_factory=list)  # normalized, in file order
    raws: list[str] = field(default_factory=list)        # pre-normalize, parallel


def parse_tree(tree_dir: str) -> dict[tuple[str, str], ObjectRecord]:
    """Walk a dumped tree (numbered layout): every *.sql file becomes one
    ObjectRecord keyed (category, name); DATABASE.sql becomes ("database", "DATABASE").
    Non-SQL files (the .fb-dump.toml manifest) are skipped.

    The numbered layout is pinned: a *.sql file at the root (the flat preset's
    shape) or an unrecognized category directory raises — a tree the harness
    cannot vouch for is refused loudly, never half-parsed.
    """
    root = Path(tree_dir)
    if not root.is_dir():
        raise ValueError(f"tree directory {tree_dir!r} is not a directory")
    records: dict[tuple[str, str], ObjectRecord] = {}
    for entry in sorted(root.iterdir(), key=lambda p: p.name):
        if entry.is_file() and entry.name.endswith(".sql"):
            if entry.name != DATABASE_FILE:
                raise ValueError(
                    f"refusing a flat tree (the harness pins --layout numbered): "
                    f"stray root file {entry.name!r}"
                )
            records[DATABASE_KEY] = _record(entry, "database", "DATABASE")
            continue
        if not entry.is_dir():
            continue  # .fb-dump.toml and friends
        category = CATEGORY_DIRS.get(entry.name)
        if category is None:
            raise ValueError(
                f"unrecognized category directory {entry.name!r} "
                f"(the harness pins --layout numbered)"
            )
        for file in sorted(entry.iterdir(), key=lambda p: p.name):
            if not file.is_file() or not file.name.endswith(".sql"):
                raise ValueError(f"unexpected entry in {entry.name}/: {file.name!r}")
            name = file.name[: -len(".sql")].upper()
            records[(category, name)] = _record(file, category, name)
    return records


def _record(path: Path, category: str, name: str) -> ObjectRecord:
    text = path.read_text(encoding="utf-8")
    raws = split_statements(text)
    statements = [normalize(s) for s in raws]
    kinds: Counter[str] = Counter(classify(category, s) for s in statements)
    return ObjectRecord(category, name, dict(kinds), statements, raws)


# --------------------------------------------------------------- deltas table

_DOC_TOKEN = re.compile(r"\b(?:docs|tools|src)/[A-Za-z0-9][A-Za-z0-9_./-]*")
REQUIRED_ROW_FIELDS = ("id", "python", "csharp", "kind", "reason")


@dataclass
class DeltaRow:
    """One loaded [[delta]] row of deltas.toml: a difference 1.x and 2.0 may
    show, with the document that decides it (R4). The regexes match a pair's
    NORMALIZED spellings (normalize()) and are anchored ^…$ on both ends; `kind`
    is the frozen token naming the bucket the row's pair must come from — the
    differ enforces it, a create-trigger row never excuses a stub-external pair.
    The compiled forms ride along for the differ; the raw fields stay for the
    tests."""

    id: str
    python: str
    csharp: str
    kind: str
    reason: str
    python_re: "re.Pattern[str]"
    csharp_re: "re.Pattern[str]"


def load_deltas(path: str | Path) -> list[DeltaRow]:
    """Load and validate deltas.toml. The citation rule is enforced here, not by
    hope (R4): a row without `reason`, without both patterns, with a pattern not
    anchored ^…$ at both ends (a free tail would let a row excuse text it never
    pins), with a `kind` outside the frozen table (a literal — a template is
    never half-validated), with no citation at all, or with a cited path that
    does not exist under the repo root — docs/, tools/ and src/ alike — raises:
    the table is data, and bad data stops the run.
    """
    toml_path = Path(path)
    data = tomllib.loads(toml_path.read_text(encoding="utf-8"))
    repo_root = _repo_root()
    rows: list[DeltaRow] = []
    seen: set[str] = set()
    for index, entry in enumerate(data.get("delta", ())):
        where = f"{toml_path.name} [[delta]] row {index}"
        for name in REQUIRED_ROW_FIELDS:
            value = entry.get(name)
            if not isinstance(value, str) or not value.strip():
                raise ValueError(f"{where}: missing or empty {name!r} — a row "
                                 f"without both patterns and a cited reason is refused (R4)")
        row_id = entry["id"].strip()
        if row_id in seen:
            raise ValueError(f"{where}: duplicate id {row_id!r}")
        seen.add(row_id)
        for side in ("python", "csharp"):
            pattern = entry[side]
            if not pattern.startswith("^") or not pattern.endswith("$"):
                raise ValueError(f"{where} ({row_id}): the {side} pattern must be anchored "
                                 f"^…$ — a free tail lets a row excuse text it never pins")
        try:
            python_re = re.compile(entry["python"])
            csharp_re = re.compile(entry["csharp"])
        except re.error as error:
            raise ValueError(f"{where} ({row_id}): pattern does not compile: {error}") from error
        kind = entry["kind"].strip()
        if kind not in FROZEN_KINDS:
            raise ValueError(f"{where} ({row_id}): kind {kind!r} is not a frozen kind — "
                             f"the table takes a literal kind, no templates")
        cited = [token.rstrip(".") for token in _DOC_TOKEN.findall(entry["reason"])]
        if not cited:
            raise ValueError(f"{where} ({row_id}): reason names no existing document "
                             f"under the repo root (R4: every row cites)")
        missing = [token for token in cited if not (repo_root / token).is_file()]
        if missing:
            raise ValueError(f"{where} ({row_id}): reason cites file(s) that do not exist "
                             f"under the repo root: {', '.join(missing)} "
                             f"(R4: every citation resolves)")
        rows.append(DeltaRow(id=row_id, python=entry["python"], csharp=entry["csharp"],
                             kind=kind, reason=entry["reason"],
                             python_re=python_re, csharp_re=csharp_re))
    return rows


# ------------------------------------------------------------------- the differ


@dataclass
class Diff:
    """One difference between two trees. `row` carries the excusing delta row's
    id and `reason` its document's words (None both when the diff is UNEXPECTED;
    R3: a row maps two present spellings, never an absence — presence and count
    diffs are always None).

    key     the object's (category, name)
    kind    the statement kind
    side    "python"/"csharp" when the kind is present on that side only
    detail  for a count diff, the counts and both sides' statements; for a
            one-sided kind, that side's statements; for a spelling pair, both
            statements
    row     the excusing delta row's id, None when UNEXPECTED
    reason  that row's citation, whitespace-collapsed for the report line
    folds   the live-run fold ids a FOLDED pair was made equal by (None when
            the pair is a row's or an UNEXPECTED one; a folded Diff's row is
            None and its detail carries the fold-free spellings)
    """

    key: tuple[str, str]
    kind: str
    side: str | None = None
    detail: str | None = None
    row: str | None = None
    reason: str | None = None
    folds: tuple[str, ...] | None = None

    @property
    def unexpected(self) -> bool:
        return self.row is None and self.folds is None

    def line(self) -> str:
        if self.folds is not None:
            tag = f"FOLDED({','.join(self.folds)})"
        else:
            tag = f"EXPECTED({self.row})" if self.row else "UNEXPECTED"
        where = f"[{self.key[0]} {self.key[1]} {self.kind}]"
        body = f"only in {self.side}" if self.side else self.detail
        line = f"{tag} {where} {body}".rstrip()
        if self.side and self.detail:
            line += f": {self.detail}"
        if self.row and self.reason:
            line += f" — {' '.join(self.reason.split())}"
        return line


def _captures_agree(match_py: "re.Match[str]", match_cs: "re.Match[str]") -> bool:
    """Whether EVERY capture group matched the same text on both sides — the
    guard that keeps a row excusing content it does not pin on both sides."""
    for i in range(1, max(match_py.re.groups, match_cs.re.groups) + 1):
        a = match_py.group(i) if i <= match_py.re.groups else None
        b = match_cs.group(i) if i <= match_cs.re.groups else None
        if a != b:
            return False
    return True


def delta_excuses(deltas, py_stmt: str, cs_stmt: str, kind: str) -> "DeltaRow | None":
    """The delta row excusing this PAIR of differing (normalized) spellings of
    one `kind`, or None. A row excuses when its own kind names that pair's
    bucket — a row cannot excuse a pair its kind does not name, whatever its
    regexes match — its python regex matches the python statement, its csharp
    regex the csharp statement, and every capture group agrees."""
    for row in deltas:
        if row.kind != kind:
            continue
        match_py = row.python_re.search(py_stmt)
        if match_py is None:
            continue
        match_cs = row.csharp_re.search(cs_stmt)
        if match_cs is None:
            continue
        if not _captures_agree(match_py, match_cs):
            continue
        return row
    return None


def _statements_by_kind(record: ObjectRecord) -> dict[str, list[str]]:
    buckets: dict[str, list[str]] = {}
    for statement in record.statements:
        buckets.setdefault(classify(record.category, statement), []).append(statement)
    return buckets


def _name_statements(statements: list[str]) -> str:
    return " | ".join(statements) if statements else "(no statements)"


def diff_trees(py: dict, cs: dict, deltas) -> list[Diff]:
    """Compare two parse_tree record dicts, per (category, name) in either tree.

    A kind present on one side only → Diff(kind, side) — UNEXPECTED always (R3:
    a delta row maps two present spellings, never an absence). Counts differing
    → a count Diff — UNEXPECTED. Equal counts pair the kind's statements: the
    spellings that normalize equal pair off first, wherever they sit in either
    order (no statement is dropped — what remains pairs in file order), and a
    remaining pair whose spellings differ is tried against the delta rows and
    becomes EXPECTED(row-id) or UNEXPECTED. Spellings that normalize equal make
    no diff at all.
    """
    diffs: list[Diff] = []
    for key in sorted(set(py) | set(cs)):
        py_rec, cs_rec = py.get(key), cs.get(key)
        if py_rec is None or cs_rec is None:
            present = py_rec if py_rec is not None else cs_rec
            side = "python" if py_rec is not None else "csharp"
            for kind in sorted(present.kinds):
                diffs.append(Diff(key=key, kind=kind, side=side,
                                  detail=_name_statements(
                                      _statements_by_kind(present).get(kind, []))))
            continue
        py_buckets = _statements_by_kind(py_rec)
        cs_buckets = _statements_by_kind(cs_rec)
        for kind in sorted(set(py_buckets) | set(cs_buckets)):
            py_stmts = py_buckets.get(kind, [])
            cs_stmts = cs_buckets.get(kind, [])
            if not cs_stmts:
                diffs.append(Diff(key=key, kind=kind, side="python",
                                  detail=_name_statements(py_stmts)))
            elif not py_stmts:
                diffs.append(Diff(key=key, kind=kind, side="csharp",
                                  detail=_name_statements(cs_stmts)))
            elif len(py_stmts) != len(cs_stmts):
                diffs.append(Diff(key=key, kind=kind,
                                  detail=(f"count python={len(py_stmts)} csharp={len(cs_stmts)}"
                                          f" — python: {_name_statements(py_stmts)}"
                                          f" || csharp: {_name_statements(cs_stmts)}")))
            else:
                # Equal spellings pair off silently, wherever they sit; the rest
                # differs by construction and is tried against the rows in order.
                py_pool, cs_pool = list(py_stmts), list(cs_stmts)
                for stmt in list(py_pool):
                    if stmt in cs_pool:
                        py_pool.remove(stmt)
                        cs_pool.remove(stmt)
                for py_stmt, cs_stmt in zip(py_pool, cs_pool):
                    row = delta_excuses(deltas, py_stmt, cs_stmt, kind)
                    diffs.append(Diff(
                        key=key, kind=kind,
                        detail=f"python: {py_stmt} || csharp: {cs_stmt}",
                        row=row.id if row else None,
                        reason=row.reason if row else None,
                    ))
    return diffs


def _raws_by_kind(record: ObjectRecord) -> dict[str, list[str]]:
    """The record's raw (pre-normalize) statements bucketed by kind — the same
    classification the differ pairs by, classify() normalizing internally."""
    buckets: dict[str, list[str]] = {}
    for raw in record.raws:
        buckets.setdefault(classify(record.category, raw), []).append(raw)
    return buckets


def _folds_fired(*statements: str) -> tuple[str, ...]:
    """The live-run fold ids that changed any statement's base spelling — the
    ids a FOLDED line names, ordinal-sorted."""
    fired: set[str] = set()
    for raw in statements:
        base = base_normalize(raw)
        for fold_id, pattern, replacement in _FOLD_TABLE:
            if _sub_outside_literals(base, pattern, replacement) != base:
                fired.add(fold_id)
    return tuple(sorted(fired))


def folded_diffs(py: dict, cs: dict) -> list[Diff]:
    """The report pass over pairs normalize()'s fold table made equal: for every
    object both trees hold, same-kind raw statements whose FULL spellings are
    equal but whose fold-free spellings differ become one FOLDED Diff each, with
    the ids of the folds that fired on either side and the fold-free spellings
    in the detail (they differ — that is the point; the full spellings are equal).
    Counts and one-sided kinds stay the differ's UNEXPECTED business and are not
    repeated here; pairs equal without the folds make no line — they are the
    core rules' work, cited in deltas.toml's rows.

    This is what keeps the folds from escaping the report: every raw pair the
    trees hold is accounted the way delta rows are — EXPECTED by a row, FOLDED
    by fold ids, UNEXPECTED loudly.
    """
    diffs: list[Diff] = []
    for key in sorted(set(py) & set(cs)):
        py_rec, cs_rec = py[key], cs[key]
        py_buckets = _raws_by_kind(py_rec)
        cs_buckets = _raws_by_kind(cs_rec)
        for kind in sorted(set(py_buckets) & set(cs_buckets)):
            py_stmts, cs_stmts = py_buckets[kind], cs_buckets[kind]
            if len(py_stmts) != len(cs_stmts):
                continue  # a count diff — the differ already reports it loudly
            used: set[int] = set()
            for py_raw in py_stmts:
                for j, cs_raw in enumerate(cs_stmts):
                    if j in used or normalize(py_raw) != normalize(cs_raw):
                        continue
                    used.add(j)
                    py_base, cs_base = base_normalize(py_raw), base_normalize(cs_raw)
                    folds = _folds_fired(py_raw, cs_raw)
                    # base-differ and full-equal together imply a fold closed the
                    # gap; the `folds` guard keeps an empty-id FOLDED impossible
                    # even if that invariant ever breaks.
                    if py_base != cs_base and folds:
                        diffs.append(Diff(
                            key=key, kind=kind, folds=folds,
                            detail=f"python: {py_base} || csharp: {cs_base}",
                        ))
                    break
    return diffs


# ----------------------------------------------------- the runner and the CLI

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_BIN = REPO_ROOT / "src" / "FirebirdDumpSchema" / "bin" / "Release" / "net10.0" / "osx-arm64" / "publish" / "fb-dump"
DEFAULT_ORACLE = REPO_ROOT.parent / "firebird-dump-schema-deprecated"


def _repo_root() -> Path:
    """The root every citation resolves against: PARITY_REPO_ROOT when set (the
    tests' fake roots), else this repo's root — so `--deltas FILE` takes any
    path, and a table copied elsewhere still resolves its citations here, not
    against the copy's own `parents[2]`.
    """
    env = os.environ.get("PARITY_REPO_ROOT")
    return Path(env).resolve() if env else REPO_ROOT

Runner = Callable[[list[str], "str | None", Path], "RunResult"]


@dataclass
class RunResult:
    returncode: int
    stdout: str = ""
    stderr: str = ""


@dataclass
class CaseResult:
    """One fixture case's outcome: the tools' exit codes resolved, both trees
    parsed (or not), the file-set diff, the per-object diffs, and the FOLDED
    pairs — the pairs only the fold table makes equal (folded_diffs), reported
    so no fold escapes the report silently."""

    name: str
    comparable: bool
    note: str | None
    py_objects: int | None
    cs_objects: int | None
    only_python: list[tuple[str, str]]
    only_csharp: list[tuple[str, str]]
    diffs: list[Diff]
    folded: list[Diff] = field(default_factory=list)

    def unexpected(self) -> list[Diff]:
        return [d for d in self.diffs if d.unexpected]


def unexpected_count(cases: list[CaseResult]) -> int:
    return sum(len(case.unexpected()) for case in cases)


def harness_exit(cases: list[CaseResult]) -> int:
    """0 = every case ran both tools (exit 0 each), the file sets are equal and
    zero diffs are UNEXPECTED; 1 otherwise. A one-sided file fails here too —
    even a statement-less one, which no per-kind diff could carry (R3: an
    absence is never excused)."""
    for case in cases:
        if (not case.comparable or case.only_python or case.only_csharp
                or case.unexpected()):
            return 1
    return 0


def _format_keys(keys: list[tuple[str, str]]) -> str:
    return " ".join(f"{category}/{name}" for category, name in keys) if keys else "none"


def write_report(
    cases: list[CaseResult], *, date: str, cs_commit: str, bin_path: str,
    bin_version: str, oracle_dir: str, oracle_commit: str, oracle_version: str,
    dirty: bool,
) -> str:
    """The evidence file's text: the header (date, the C# commit, $BIN
    --version, the oracle's HEAD and fb-dump --version, whether the C# worktree
    was dirty when the facts were gathered), then per case the object counts,
    the file-set diff, every Diff line and every FOLDED pair (pairs only the
    fold table makes equal — the folds stand in the report, cited by their ids
    at parity_check.py's fold table), then the summary `unexpected: N`.
    LF, UTF-8, no BOM — like everything the harness writes."""
    lines = [
        f"fb-dump parity report — {date}",
        f"csharp commit: {cs_commit}",
        f"bin: {bin_path} ({bin_version})",
        f"oracle: {oracle_dir} ({oracle_commit}, {oracle_version})",
        f"worktree: {'dirty' if dirty else 'clean'}",
        "",
    ]
    for case in cases:
        if not case.comparable:
            lines.append(f"case {case.name}: not comparable ({case.note})")
            continue
        lines.append(f"case {case.name}: python {case.py_objects} objects, "
                     f"csharp {case.cs_objects} objects")
        lines.append(f"files only in python: {_format_keys(case.only_python)}")
        lines.append(f"files only in csharp: {_format_keys(case.only_csharp)}")
        lines.extend(diff.line() for diff in case.diffs)
        lines.extend(diff.line() for diff in case.folded)
    lines.append(f"unexpected: {unexpected_count(cases)}")
    return "\n".join(lines) + "\n"


def _default_runner(command: list[str], cwd: str | None, out_dir: Path) -> RunResult:
    proc = subprocess.run(command, cwd=cwd, capture_output=True, text=True)
    return RunResult(proc.returncode, proc.stdout, proc.stderr)


def _gather_facts(bin_path: str, oracle_dir: str, runner: Runner) -> dict:
    """The report header's facts: the C# commit, whether the C# worktree is
    dirty, $BIN --version, the oracle's HEAD and its fb-dump --version (the
    oracle answers for itself, R5)."""
    cs_commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=REPO_ROOT,
                               capture_output=True, text=True, check=True).stdout.strip()
    dirty = subprocess.run(["git", "status", "--porcelain"], cwd=REPO_ROOT,
                           capture_output=True, text=True, check=True).stdout.strip() != ""
    oracle_commit = subprocess.run(["git", "rev-parse", "HEAD"], cwd=oracle_dir,
                                   capture_output=True, text=True, check=True).stdout.strip()
    bin_version = runner([str(bin_path), "--version"], None, Path()).stdout.strip()
    oracle_version = runner(["uv", "run", "fb-dump", "--version"], oracle_dir, Path()).stdout.strip()
    return {
        "date": date.today().isoformat(),
        "cs_commit": cs_commit,
        "dirty": dirty,
        "bin_path": str(bin_path),
        "bin_version": bin_version,
        "oracle_dir": str(oracle_dir),
        "oracle_commit": oracle_commit,
        "oracle_version": oracle_version,
    }


def _run_case(name: str, dsn: str, args: "argparse.Namespace", workdir: Path,
              deltas: list[DeltaRow], runner: Runner) -> CaseResult:
    """One fixture case, per the runbook: `uv run fb-dump -d <dsn> -u <user>
    --layout numbered -o <tree>` from --oracle, `$BIN -d <dsn> -u <user>
    --layout numbered -o <tree>` from here — the numbered preset is pinned
    explicitly on both sides, for the tree parser refuses anything else. The
    password is ISC_PASSWORD env only — both tools read it themselves. A tool
    exiting 3 (a partial dump) stops the case before any diffing: a partial
    tree is not comparable."""
    py_dir, cs_dir = workdir / "py", workdir / "cs"
    py_cmd = ["uv", "run", "fb-dump", "-d", dsn, "-u", args.user,
              "--layout", "numbered", "-o", str(py_dir)]
    cs_cmd = [args.bin, "-d", dsn, "-u", args.user,
              "--layout", "numbered", "-o", str(cs_dir)]
    results = (("python", runner(py_cmd, args.oracle, py_dir)),
               ("csharp", runner(cs_cmd, None, cs_dir)))
    for side, result in results:
        if result.returncode == 3:
            return CaseResult(name=name, comparable=False,
                              note=f"{side} exited 3: a partial dump is not compared",
                              py_objects=None, cs_objects=None,
                              only_python=[], only_csharp=[], diffs=[])
        if result.returncode != 0:
            return CaseResult(name=name, comparable=False,
                              note=f"{side} exited {result.returncode}: {result.stderr.strip()[-200:]}",
                              py_objects=None, cs_objects=None,
                              only_python=[], only_csharp=[], diffs=[])
    try:
        py_records = parse_tree(str(py_dir))
        cs_records = parse_tree(str(cs_dir))
    except (ValueError, OSError) as error:
        # A ValueError is a mis-shaped tree; an OSError is a missing one (or a
        # file that vanished mid-read). Either way: the case is not comparable,
        # one [PARITY] line on stderr — never a traceback.
        return CaseResult(name=name, comparable=False, note=f"unparsable tree: {error}",
                          py_objects=None, cs_objects=None,
                          only_python=[], only_csharp=[], diffs=[])
    return CaseResult(
        name=name,
        comparable=True,
        note=None,
        py_objects=len(py_records),
        cs_objects=len(cs_records),
        only_python=sorted(set(py_records) - set(cs_records)),
        only_csharp=sorted(set(cs_records) - set(py_records)),
        diffs=diff_trees(py_records, cs_records, deltas),
        folded=folded_diffs(py_records, cs_records),
    )


def main(argv: list[str] | None = None, runner: Runner | None = None,
         facts: dict | None = None, deltas_path: str | Path | None = None) -> int:
    """The parity_check CLI. Exit 0 = every case ran both tools (exit 0 each),
    the file sets are equal, zero UNEXPECTED diffs; exit 1 otherwise, with the
    case and the diff on stderr. `deltas_path` injects the deltas table (the
    default is this directory's deltas.toml) so the bite proof can run the
    whole CLI chain against a table of its own."""
    parser = argparse.ArgumentParser(
        prog="parity_check",
        description="The differential parity harness: the Python 1.x oracle and the "
                    "C# 2.0 product against the same fixture databases.",
    )
    parser.add_argument("--bin", default=str(DEFAULT_BIN), help="the fb-dump 2.0 binary")
    parser.add_argument("--oracle", default=str(DEFAULT_ORACLE),
                        help="the 1.x oracle clone (uv project; fb-dump runs from it)")
    parser.add_argument("--deltas", default=None,
                        help="the deltas table (default tools/parity/deltas.toml)")
    parser.add_argument("--dsn-livecheck", default="localhost/30550:livecheck")
    parser.add_argument("--dsn-d1", default="localhost/30550:livecheck_d1")
    parser.add_argument("--skip-d1", action="store_true", help="run the livecheck case only")
    parser.add_argument("--user", default="SYSDBA")
    parser.add_argument("--report", default=None,
                        help="report file (default stdout; the runbook passes "
                             "tools/parity/parity-<date>.txt)")
    args = parser.parse_args(argv)

    path = deltas_path if deltas_path is not None else args.deltas
    deltas = load_deltas(path or Path(__file__).resolve().parent / "deltas.toml")
    runner = runner or _default_runner
    facts = facts or _gather_facts(args.bin, args.oracle, runner)

    names = ["livecheck"] if args.skip_d1 else ["livecheck", "livecheck_d1"]
    dsns = {"livecheck": args.dsn_livecheck, "livecheck_d1": args.dsn_d1}
    cases: list[CaseResult] = []
    with tempfile.TemporaryDirectory(prefix="parity-") as workroot:
        for name in names:
            cases.append(_run_case(name, dsns[name], args, Path(workroot) / name,
                                   deltas, runner))

    report = write_report(cases, **facts)
    if args.report:
        Path(args.report).write_text(report, encoding="utf-8", newline="\n")
    else:
        sys.stdout.write(report)

    code = harness_exit(cases)
    if code != 0:
        for case in cases:
            if not case.comparable:
                print(f"[PARITY] case {case.name}: not comparable ({case.note})",
                      file=sys.stderr)
            elif bad := case.unexpected():
                print(f"[PARITY] case {case.name}: {len(bad)} unexpected diff(s)",
                      file=sys.stderr)
                for diff in bad:
                    print(f"[PARITY] {diff.line()}", file=sys.stderr)
    return code


if __name__ == "__main__":
    sys.exit(main())
