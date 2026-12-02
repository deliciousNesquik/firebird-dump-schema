"""The parity harness's core: split dumped tree files into statements, classify
them into kinds, and reduce a dumped tree to one record per object.

Everything here mirrors the render rules both tools descend from
(fb_dump/render.py and its C# descendant src/FbDump/Render.cs) and the numbered
tree layout of src/FbDump/Layout.cs. The harness never imports the oracle:
the oracle runs as a subprocess (see README.md); this module is stdlib-only,
Python 3.11+, LF/UTF-8/no BOM in everything it reads or writes.

The snapshot against the committed tests/Fixtures/goldens/livecheck.tree.txt
(tools/parity/tests/test_split_classify.py) is the fidelity proof.
"""

from __future__ import annotations

import re
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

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


def _canon_events(match: re.Match[str]) -> str:
    events = sorted(set(match.group(2).split(" OR ")))
    return f"{match.group(1)} {' '.join(events)}"


def normalize(statement: str) -> str:
    """The parity spelling of a statement, identical for both tools: identifiers
    unquoted and uppercased (firebird-lib quotes everything, the C# side quotes
    only when needed); whitespace collapsed (1.x breaks constraint clauses across
    lines); trigger event lists sorted and deduped (ADR-0002's declared order vs
    firebird-lib's bit order — ViewsPackagesTriggers.cs,
    categories.py:_ddl_trigger_event); `POSITION n` dropped (1.x always spells
    `POSITION {n or 0}`, categories.py:352, 2.0 only when nonzero); `START WITH 0`
    dropped (1.x emits it under `if start:` truthiness, 2.0 under != 0).

    Deliberately lossy: string-literal contents may be uppercased, and a literal
    containing double quotes or the words POSITION/BEFORE/AFTER could be touched —
    kinds do not read literals, and neither do the documented deltas.
    """
    text = " ".join(statement.split())
    text = _QUOTED_IDENTIFIER.sub(r"\1", text).upper()
    text = _EVENT_LIST.sub(_canon_events, text)
    text = _POSITION.sub(" ", text)
    text = _START_WITH_ZERO.sub(" ", text)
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
    # Constraints: 1.x names engine constraints INTEG_<n>, 2.0 writes them unnamed —
    # one rule per constraint kind covers both spellings.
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

_KIND_CAPTURE = re.compile(r"\{(\d+)\}")


def classify(category: str, statement: str, rules=()) -> str:
    """The kind token for one statement of one object, e.g. 'create-table',
    'constraint-pk', 'grant', 'comment', 'recreate-package-body'. `statement` is
    a terminator-free splitter output. `rules` is the loaded deltas.toml (Task 36):
    rows with `python` and `csharp` regexes and a `kind` template whose `{n}`s
    fill from the matching pattern's capture groups; a matching row wins over the
    default rules. Task 35 ships an empty table — the default rule list classifies
    BOTH tools' real output on the fixture without any delta row (the spelling
    deltas normalize away). `category` is carried for future category-specific
    rules; the default rules need no it, every statement shape is unique.

    The kind table is closed: a statement no rule classifies raises ValueError.
    """
    normalized = normalize(statement)
    for rule in rules:
        for pattern in (getattr(rule, "python", None), getattr(rule, "csharp", None)):
            if not pattern:
                continue
            match = re.search(pattern, normalized)
            if match:
                return _KIND_CAPTURE.sub(
                    lambda m: match.group(int(m.group(1))) or "", rule.kind
                )
    for pattern, kind in _DEFAULT_RULES:
        if pattern.search(normalized):
            return kind
    raise ValueError(f"unclassifiable statement ({category}): {statement[:120]!r}")


# ------------------------------------------------------------------ records


@dataclass
class ObjectRecord:
    """What the differ (Task 36) consumes: one dumped object's statement kinds."""

    category: str          # "table", "procedure", ... — from the numbered dir name
    name: str              # file stem, uppercased
    kinds: dict[str, int]  # kind -> count (a multiset)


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
    kinds: Counter[str] = Counter()
    for statement in split_statements(text):
        kinds[classify(category, statement)] += 1
    return ObjectRecord(category, name, dict(kinds))
