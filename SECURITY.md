# Security policy

## Supported versions

| Version | Supported |
| :--- | :--- |
| 2.0.x | ✅ |
| 1.x (the Python line, retired) | ❌ — replaced outright by 2.0; upgrade |

## Reporting a vulnerability

Use GitHub's **private vulnerability reporting**: the repository's *Security*
tab → *Report a vulnerability*. Please do not open a public issue for
something you suspect is exploitable.

A useful report includes: the fb-dump version (`fb-dump --version`), the
Firebird server version, the OS, and a redacted reproduction — the catalog
shape that triggers the behavior, never your credentials or confidential
metadata values.

## Scope

**In scope** — fb-dump itself:

- generated SQL that malformed or attacker-influenced catalog content could
  break (identifiers and literals are escaped on purpose; a crafted identifier
  trying to escape the quoting is exactly this class);
- unexpected writes (there should be none — every transaction is read-only and
  NO WAIT), crashes with data loss in the output tree, silent corruption of the
  dump;
- credential exposure — the password is read from `ISC_PASSWORD` only and must
  never leak into logs, diagnostics or output;
- dependency versions the CI build flags.

**Out of scope** — report upstream:

- vulnerabilities of the Firebird server itself →
  [firebirdsql.org](https://www.firebirdsql.org/);
- vulnerabilities of [`FirebirdSql.Data.FirebirdClient`](https://www.nuget.org/packages/FirebirdSql.Data.FirebirdClient)
  → its own project;
- your database's access control and what a privileged user can do there.

## What fb-dump does with your data

The only network connection fb-dump makes is to the Firebird server you point
it at. There is no telemetry. The password is read from the `ISC_PASSWORD`
environment variable — never a command-line option, never logged, never
written into the dump.
