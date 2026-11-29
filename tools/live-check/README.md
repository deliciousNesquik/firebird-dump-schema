# Live-check: private Firebird server (Task 17)

The Phase 0 spike runs against a private, user-level Firebird 5.0.3 instance —
nothing in `/Library` is written, port 3050 stays untouched, port **30550** is
used. Root (config, security DB, aliases, log) lives under the session temp
dir, which macOS may clear; recreate it from scratch if needed.

## Root layout (from the Phase 0 setup script)

- Root: `<tmp>/opencode/spike-fb/root` — own `firebird.conf`
  (`RemotePort = 30550`, own `SecurityDatabase`, lock/temp dirs), own
  `databases.conf` with aliases, `security5.fdb`, `db/employee.fdb`
  (copied from the framework examples).
- Binaries come from the system framework:
  `/Library/Frameworks/firebird.framework/Versions/A/Resources`.

## Recreate the root

```bash
bash /private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/spike-fb/setup-private-server.sh
```

(Or re-run the script body by hand: it copies `firebird.msg`, `plugins`,
`intl`, `tzdata`, `lib` from the framework into the root and writes the two
config files. Aliases: `employee` → `root/db/employee.fdb`,
`spike_charset` → `<tmp>/opencode/spike-charset.fdb`.)

## Start / stop the server

```bash
FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
ROOT=/private/var/folders/2p/wvdqvhpx0gl_qb66452q7q8m0000gn/T/opencode/spike-fb/root

FIREBIRD=$ROOT $FB/bin/firebird -p 30550 &      # start; runs in the foreground
kill %1                                          # or: kill the pid recorded at start
```

DSNs from the client: `localhost:employee`, `localhost:spike_charset`, or a
direct path `localhost:/full/path/to/db.fdb`. SYSDBA/masterkey.

## Credentials note

The security DB was initialized by the spike scripts; SYSDBA/masterkey was the
Phase 0 credential (same as the system default).
