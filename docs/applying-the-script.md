# Applying the script

fb-dump writes one of two artifacts, chosen by its command line:

- **The script** — the whole schema as one SQL document on stdout. This is the artifact that applies: run it against an empty Firebird database and the schema comes back.
- **The tree** (`--out DIR`) — one `.sql` file per object, plus a `.fb-dump.toml` manifest. The tree is a description: for reading, diffing, and keeping in git, and for targeted refreshes (`fb-dump NAME -o DIR`). It is not a migration and not executable as a whole — the files have no order among themselves; the script is the form with the apply order.

## What the script does

The statements are sorted so that everything a statement needs exists before it runs: roles come first (everything grants to them), tables before their keys, views and routine bodies before the triggers that call them. Every stored function and procedure is created **twice** — first as a header with an empty body, later with its real body (`CREATE OR ALTER`). That is by design: CHECK constraints, computed columns, view bodies and other routines reference each other in patterns no order could satisfy; the empty headers give every callee a name to resolve, and the real bodies follow once all of them exist. Comments (`COMMENT ON`) and grants (`GRANT`) close the script, since they only name things that exist by then.

The script is **written for an empty database**. Where Firebird has `CREATE OR ALTER` it is used, and comments and grants re-apply cleanly — but roughly a quarter of the statements refuse a second run against an already-restored database: the plain `CREATE`s (roles, tables, sequences, exceptions, domains, UDFs, indices, constraints) all reject an object that exists. Apply once, to an empty database.

## When fb-dump itself exits 3

Exit code 3 means the result is **incomplete**: an object fb-dump could not render was left out, or a privilege row it could not write was dropped. Every such case is named in a `[WARNING]` on stderr while the run works. Without `--allow-partial`, fb-dump writes nothing and says so on stderr; with `--allow-partial`, the incomplete script (or tree) is produced anyway, missing exactly the objects the warnings named. A partial script restores everything else — decide, before applying it, whether the missing objects matter to you.

## Known limits

These shapes cannot round-trip through the script. None is silent: fb-dump tells you on stderr when your database has one.

- **A computed column that calls a stored function cannot apply.** The table's `CREATE TABLE` names the function, and Firebird resolves it at `CREATE TABLE` time — the function does not exist yet, and the statement is refused. fb-dump cannot move the column later without losing its place in the table. After applying, add the column by hand once the function exists; it will not sit at its original position.
- **A computed column that reads another table cannot apply.** The same refusal: the partner table does not exist yet when the column's table is created. Add the column by hand after the apply; its position will differ.
- **A view over another view may re-dump unequal.** The script applies fine, but a dump of the restored database can spell the dependent view's column list differently from the first dump (the engine names the columns of a view defined without an explicit list itself). The two dumps differ with nothing wrong on either side; diff the trees, not the bytes, when your schema has such a view.
- **DDL and database triggers fire on each other, and on nothing else in the script.** They stand last among the definitions: a DDL trigger sees exactly the creation of the DDL and database triggers that follow it — an audit trigger's log after a restore holds one `CREATE TRIGGER` event per later peer, and nothing else. The comments and grants that close the script fire nothing, by the engine's own rule. A database trigger fires on its own event (connect, disconnect, transaction start) from the moment it exists — as it did in the original database. If you want the restore to fire nothing at all, apply with `isql -nodbtriggers`; the engine allows that switch to the database owner and SYSDBA only.
- **A package whose header was altered after its body was written is dumped as stored, with a warning** — `[WARNING] package PKG's header was altered after its body was written; the RECREATE PACKAGE BODY may be refused at apply`. The warning is exactly what it says: where the header changed a routine's signature or added one, the apply refuses that package's body — the header is restored, the body is not, and you re-create it from your own sources. A package with no body at all is dumped as its header only, and needs no warning.

Decided in [ADR-0003](adr/0003-ddl-trigger-phase-stays.md): the DDL-trigger phase stays where it is; the limits above are the complete list.
