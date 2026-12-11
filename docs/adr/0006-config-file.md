# ADR-0006: The per-project config file, `fb-dump.toml`

## Status

Accepted (2026-12-11, controller).

## Context

Every invocation spelled its connection: the flags are long, and the environment variables that
carry the same values are session-global — two projects on one machine mean one project's
`FB_DATABASE` lies for the other. The users who keep schema trees in git are exactly the users who
work project-by-project, and a project can hold its own defaults in a file it commits.

## Decision

An optional config file, `fb-dump.toml`, supplies connection defaults: `database`, `user`, `role`,
`charset`, `isolation`, `fallback-charset`, `layout`. Every key optional, every value a string.

- **The name has no leading dot.** `.fb-dump.toml` is taken: it is the manifest inside every dump
  tree. Two same-named files with different meanings — one written by the tool into the tree, one
  written by the user beside it — would be found by the same walk and read by different code. The
  user's file is `fb-dump.toml`, the tree's manifest stays `.fb-dump.toml`.
- **The search walks up** from the current directory to the file system's root, the way git finds
  its repository: the file sits at the project's root and works from any directory below it. No
  file on the way means no config — the run behaves exactly as before. `--config PATH` names a file
  explicitly and skips the walk; a named file that does not exist is an error, never a silent
  fallback.
- **The precedence is the flag, the environment, the file, the built-in default** — every key the
  same way. The file fills the gaps; it never overrides what a flag or the environment said.
- **The password has no key, and the refusal says where it belongs.** The file is meant to be
  committed; a committed password is a leak. The `password` key earns its own refusal pointing at
  `ISC_PASSWORD` and the prompt, before the unknown-keys list would call it merely unknown.
- **Strictness is the kindness.** An unknown key, a non-string value, an unclosed TOML construct:
  each is a refusal naming the file and the key (and the parser's line and column for broken TOML),
  never a silent default. A typo like `isloation` would otherwise mean a full dump where a snapshot
  was wanted.
- **A relative `layout` resolves against the config file's own directory**, and only after the
  preset names are ruled out: the config travels with the project, and so does the layout file it
  names.
- The one-letter abbreviation `--c`, previously the unique prefix of `--charset`, now fits
  `--config` too and is refused as ambiguous; `--ch` and `--co` stay unique. The same story as
  `--i` with the filters (ADR-0004), and recorded in the CHANGELOG the same way.

The parsing rides the machinery the layout loader already uses: the same strict TOML reader, the
same refusal style, the same file reading (UTF-8, BOM dropped, line endings folded).

## Consequences

`fb-dump` with no flags at all works inside a project that carries the file — and the file is
committable, so the defaults are versioned with the schema they dump. The output is untouched: the
config chooses inputs, never bytes. The cost is one more surface — a parser, a walk, a precedence —
built on the layout loader's proven machinery, and two command-line abbreviations (`--i`, `--c`)
that died as ambiguous. The deferred-column restore stays the future restore tool's job (ADR-0005);
the config file has nothing to say about it.

## Related decisions

- ADR-0002 (canonical output): the config chooses inputs; it never chooses bytes.
- ADR-0004 (the filters): the same strictness story — unknown keys refuse, the manifest and the
  config file stay distinct files with distinct jobs.
- ADR-0005 (the computed columns): the restore tool owns the deferred-column restore; the config
  file carries no key that would pretend otherwise.
