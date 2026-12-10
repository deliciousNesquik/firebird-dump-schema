# ADR-0001: Rewrite fb-dump in C# as a clean break with byte-identical output

## Status

Accepted (2026-12-02, controller — the rewrite shipped through the phase gates; the license is MIT
since 2026-12-10, see the amendments below)

Amended 2026-12-02, controller: the project ships under PolyForm Noncommercial
1.0.0 (the firebird-trace-analyzer sibling's license), superseding this ADR's
MIT mention — a user decision made when the repository went public-ready.

Amended 2026-12-10, controller: the project returns to MIT (© deliciousNesquik),
superseding the PolyForm amendment — the Firebird audience is overwhelmingly
commercial, and a noncommercial gate on the tool itself contradicted its purpose.
The change takes effect from this commit forward; the released v2.0.0 keeps the
license it shipped under. The IDPL note for `FirebirdSql.Data.FirebirdClient` is
unaffected — the provider stays separately licensed by its project.

## Context

`fb-dump` 1.2.2 is a Python CLI (package `fb_dump`, Python 3.11+, uv-managed, deps `firebird-driver` + `firebird-lib` 2.x) that reads a Firebird 3/4/5 catalog and writes one-object-per-file SQL trees or a single ordered apply script. Public MIT repository; ~97% offline test coverage; phase order frozen by a golden test.

Forces in play:

1. **Team language.** Maintainers are C#-first; the Python codebase is outside their daily comfort zone.
2. **Distribution pain.** PyInstaller `--onefile` binaries need `libfbclient` at runtime (users must have a Firebird client installed), are unsigned on macOS, and the build needs `--collect-all` for three `firebird.*` packages.
3. **Performance** (secondary, and largely a non-factor): the tool is network-bound — ~2 minutes for 13,000 objects, dominated by catalog round-trips. A language swap does not change server latency.

Decisive technical facts:

- `firebird-lib` (Python-only) provides the catalog→DDL engine (`Schema`, `get_sql_for`); `fb_dump` owns glue, patch layers, and the grants renderer. **.NET has no equivalent** — `FirebirdSql.Data.FirebirdClient` speaks the wire protocol in managed code but offers no DDL generation (`GetSchema()` is too shallow for FB4/5 details). The rewrite therefore owns the *entire* rendering engine.
- Byte-identical output is a stated guarantee ("one schema → the same bytes"). Users keep schema trees in git; any byte change surfaces as spurious deletions/additions.
- The Python version will be kept locally as an **executable oracle** and removed from the shipped artifact chain.

## Decision

Rewrite `fb-dump` in C# on the .NET LTS (10), as a clean replacement in a new repository; version **2.0.0** (new implementation, unchanged output format).

- **Data access:** `FirebirdSql.Data.FirebirdClient` (ADO.NET). Query `RDB$` catalog tables directly; do not build on `GetSchema()`.
- **Distribution:** NativeAOT single-file publish per RID; fallback to self-contained single-file if AOT proves incompatible (same deployment story, larger binary).
- **Parity:** byte-identical output vs the Python tool. Record golden dumps from the Python version once; CI diffs C# output against them byte-for-byte. Locally, the Python oracle serves for ad-hoc differential dumps on any database.
- **Port spec:** CLAUDE.md's "what fb-dump adds on top of firebird-lib" patch inventory (domain types, GTT, identity columns, `SQL SECURITY`, partial indices, UDR routines, DDL-trigger bitmask, clause-default quirks, grant rendering rules) becomes the requirements checklist; every item re-validated against live FB4/5 via differential dumps.

Parity traps to encode as tests from day one:

- LF line endings everywhere (C# defaults to platform newlines); UTF-8 without BOM.
- `InvariantCulture` for every number (`START WITH`, `INCREMENT BY`) — no locale formatting.
- PSQL `SET TERM` terminator selection (first unused of `^ ~ @ # ! %`, scanning bodies) must match exactly.
- Statement ordering and phases, grantee qualification (`TO USER/ROLE/PROCEDURE…`), `GRANTED BY` rules, identifier quoting (`^[A-Z][A-Z0-9_$]*$` + keyword list).
- Path-collision detection (casefold) and the deterministic `.fb-dump.toml` manifest byte format.

## Consequences

### Positive

- Self-contained cross-platform binary **without `libfbclient`** — removes the single biggest user-facing caveat (and the macOS unsigned-PyInstaller experience).
- No PyInstaller: release pipeline becomes `dotnet publish` per RID.
- Maintenance moves to the team's primary language; static typing now covers the rendering engine, previously split between typed glue and untyped library objects.
- Faster startup benefits targeted exports and scripted use (modest — full dumps stay network-bound; expected total runtime improvement ~10–25% at best, explicitly not the driver).

### Negative

- The entire catalog→DDL engine becomes owned code: every `firebird-lib` behavior plus every patch must be reimplemented and re-proven against live databases.
- Test infrastructure rebuilt from scratch; the local Python oracle replaces an in-repo reference implementation.
- Upstream `firebird-lib` fixes no longer flow in automatically; new Firebird quirks must be caught here.
- One-time cost: weeks of focused porting plus a long tail of quirk validation (the 1,014-table and 13,000-object schemas serve as parity fixtures).
- `FirebirdSql.Data.FirebirdClient` is IDPL-licensed (Mozilla family) — redistributable within an MIT project, but note it in the new repo's README/NOTICE.

### Risks and mitigations

| Risk | Mitigation |
| --- | --- |
| Provider incompatible with NativeAOT/trimming (reflection somewhere in the stack) | Spike 1 before any porting; fallback = self-contained single-file deploy |
| Charset handling differs from fbclient (mixed WIN1251/UTF8 metadata) | Spike 2: two connections with different `Charset` against a legacy DB; differential dump vs Python `--fallback-charset` |
| Silent byte drift (culture, newlines, terminator edge cases) | Golden-dump differential suite in CI from day one — a diff is a failing test, never a review finding |
| Long-tail quirks appear only on production schemas | Run both implementations side-by-side on real databases before publishing 2.0.0; keep the Python oracle until parity is proven everywhere |

## Related decisions

- New repository location and name — **decided 2026-11-27**: local repo `~/Projects/firebird-dump-schema` (C#); Python oracle renamed `~/Projects/firebird-dump-schema-deprecated`. Binary name unchanged (`fb-dump`; the product took the repo's name, `firebird-dump-schema`, decided 2026-12-02); public GitHub repo name decided at cutover.
- Porting the knowledge base (CLAUDE.md / AGENTS.md) into the new repo, translated to the C# architecture — recommended.

## Spikes required before implementation

Both spikes ran on 2026-11-27 against a local Firebird 5.0.3 with `FirebirdSql.Data.FirebirdClient` 10.3.4 on .NET SDK 10.0.301 (macOS arm64). Evidence: `.superpowers/sdd/2026-11-27-fb-dump-csharp-rewrite/task-0-report.md`.

1. **NativeAOT × FirebirdSql.Data.FirebirdClient — PASS.** The `dotnet publish -r osx-arm64` binary connects (Srp256), reads the catalog (the `rows 5` query, CHAR/VARCHAR, text BLOBs, NUMERIC, TIMESTAMP) and runs clean, with the same output as the CoreCLR run. Size: 13.4 MB (6.2 MB without the ADO.NET `GetSchema()` path) versus 81.4 MB for the self-contained single-file fallback. ICU is active under AOT through the system `libicucore` (culture-aware casing and collation identical to CoreCLR); `InvariantGlobalization` stays `false`. The provider is not marked AOT-compatible (IL2104/IL3053), but nothing on fb-dump's path is flagged.
   - Caveats: `GetSchema()` throws under AOT (unusable, as planned; `GetSchemaTable()` works). ARRAY columns are not AOT-safe in the managed path (IL3050; irrelevant for the catalog). `MON$REMOTE_PROCESS` is empty (`Assembly.Location`). With `FbTransactionOptions` the TPB defaults to WAIT unless `NoWait` is passed explicitly — always send `Read | ReadCommitted | RecVersion | NoWait`. Sizes are macOS-only (Linux links ICU statically). SDK 10.0.301's ILC 10.0.9 carries GHSA-p3jp-9v83-76w9 — release from a runtime ≥ 10.0.14.
2. **Charsets — PASS.** `Charset=` (canonical keyword `character set`) is honored per connection: WIN1251 and UTF8 attachments coexist on one database. Text outside WIN1251 read through the WIN1251 connection fails server-side at fetch with `FbException` ("Cannot transliterate character between character sets", SQLSTATE 22000); re-reading the collection through a lazily opened UTF8 connection returns exactly what a pure-UTF8 read returns, and the oracle's own `--fallback-charset` run is byte-identical to its UTF8 run, taking the fallback for the same collections. Phase 2 must encode four provider differences:
   - `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` must run before the provider is first touched — its charset table is built once and silently drops WIN1251 otherwise.
   - The provider never throws on undecodable bytes (UTF-8 → U+FFFD, cp1251 byte 0x98 → U+0098), so the Python `UnicodeDecodeError` trigger of legacy `NONE`-charset catalogs has to be re-created by strict decoding of raw bytes (`GetFieldValue<byte[]>` for text BLOBs; a pass-through session such as ISO8859_1 for VARCHAR). Not reproducible locally — Firebird 5 stores catalog text as UTF8 regardless of the database default — so only the server-side mode was exercised; validate on a real legacy database.
   - `Charset=NONE` decodes with the current culture's ANSI code page, and charset names match with `CurrentCultureIgnoreCase` — normalise `--charset` to upper-invariant as the Python tool does.
   - After a fetch error the reader is dead ("request synchronization error"): no partial reads.
