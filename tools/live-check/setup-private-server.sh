#!/usr/bin/env bash
#
# Rebuild the private Firebird root and start the server on port 30550.
#
# The root lives in a temp directory and macOS clears it out roughly once a
# month; this script reruns the whole recipe in about a minute. The recipe
# itself is tools/live-check/README.md; the two steps the README no longer
# covers (the security database's sequence) were rediscovered the hard way and
# are recorded in firebird-restore-schema's docs/adr/0000-phase-r0-spikes.md.
#
# Usage: setup-private-server.sh <root-dir>
#
set -euo pipefail

FB=/Library/Frameworks/firebird.framework/Versions/A/Resources
ROOT="${1:?usage: setup-private-server.sh <root-dir>}"

[ -d "$FB/bin" ] || { echo "Firebird framework not found at $FB" >&2; exit 1; }

# A server still running from an earlier root holds the port: stop it first.
if [ -f "$ROOT/server.pid" ] && kill -0 "$(cat "$ROOT/server.pid")" 2>/dev/null; then
    kill "$(cat "$ROOT/server.pid")"; sleep 1
fi

rm -rf "$ROOT"
mkdir -p "$ROOT/db" "$ROOT/tmp"

# The engine's runtime pieces, copied whole from the framework.
cp -R "$FB/plugins" "$FB/intl" "$FB/lib" "$ROOT/"
[ -d "$FB/tzdata" ] && cp -R "$FB/tzdata" "$ROOT/"
cp "$FB/firebird.msg" "$FB/plugins.conf" "$FB/fbtrace.conf" "$ROOT/"

# The configs: the framework's own, with the private-server overrides appended.
cp "$FB/firebird.conf" "$ROOT/firebird.conf"
cat >> "$ROOT/firebird.conf" <<'EOF'

# --- the private-server overrides (tools/live-check/README.md) ---
RemotePort = 30550
SecurityDatabase = $(this)/security5.fdb
DatabaseAccess = Full
ExternalFileAccess = Full
ExternalFunctionAccess = Full
UdfAccess = Full
TempDirectories = $(this)/tmp
EOF

# The aliases the seeds and gates reach the databases through.
cp "$FB/databases.conf" "$ROOT/databases.conf"
cat >> "$ROOT/databases.conf" <<EOF
livecheck = $ROOT/db/livecheck.fdb
livecheck_d1 = $ROOT/db/livecheck-dialect1.fdb
livecheck_xcheck = $ROOT/db/livecheck-xcheck.fdb
spike_charset = $ROOT/db/spike-charset.fdb
EOF

# The security database is NOT copied (the framework's own is root-group-only)
# and NOT auto-created (logins fail with an I/O error). Embedded, no auth:
#   1. create a plain empty database as the security database;
#   2. still embedded, with FIREBIRD pointed at the root (else the engine reads
#      the framework's conf and the wrong security db), create SYSDBA in it.
$FB/bin/isql -user sysdba -q <<SEC
CREATE DATABASE '$ROOT/security5.fdb';
quit;
SEC
cat > "$ROOT/mksec.sql" <<'EOF'
CREATE USER SYSDBA PASSWORD 'masterkey';
quit;
EOF
FIREBIRD="$ROOT" $FB/bin/isql -user sysdba "$ROOT/security5.fdb" -i "$ROOT/mksec.sql"
rm "$ROOT/mksec.sql"

# The server reads the confs and the aliases only at start.
FIREBIRD="$ROOT" "$FB/bin/firebird" -p 30550 >> "$ROOT/server.log" 2>&1 &
PID=$!
echo "$PID" > "$ROOT/server.pid"

UP=no
for _ in $(seq 1 50); do
    if nc -z localhost 30550 2>/dev/null; then UP=yes; break; fi
    sleep 0.2
done
if [ "$UP" = yes ]; then
    echo "server up: pid $PID, port 30550, root $ROOT"
else
    echo "server did not come up; see $ROOT/server.log" >&2
    exit 1
fi
