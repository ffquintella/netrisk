#!/bin/bash
# Register a containerised NetRisk executable with the HOST's FerroGate agent (mia).
#
# Why this exists: `mia app register --exe` makes the agent open the file itself, and the agent
# refuses a path inside another mount namespace (`path_unresolved`, FerroGate docs/mia.md: containers
# cannot register). The allowlist, however, matches on the executable's SHA-384 and the uid, not on
# the path. So this copies the container's executable to a host path the agent can open, proves the
# copy is byte-identical to the one running, and registers the copy. The administrator then approves
# the request in CMIS with an any-path scope.
#
# Run it ON THE HOST, as root, after every image upgrade whose executable hash changed (the copy's
# file name carries the hash, so each upgrade is a separate, auditable registration).
#
#   mia-register-container.sh <container> [--exe /netrisk/API] [--user <uid|name>] [--dir <host dir>] [--dry-run]
#
# Exit status: 0 registered / already approved, 3 pending approval (mia's own code, treated as
# success here), anything else is a failure. Nothing is approved by this script.

set -euo pipefail

usage() {
	echo "usage: $0 <container> [--exe <path in the container>] [--user <uid|name>] [--dir <host dir>] [--dry-run]" >&2
	exit 2
}

CONTAINER=${1:-}
[ -n "$CONTAINER" ] && [ "${CONTAINER#-}" = "$CONTAINER" ] || usage
shift

EXE=/netrisk/API
RUN_USER=
DIR=/var/lib/ferrogate-registration
DRY_RUN=0
while [ $# -gt 0 ]; do
	case "$1" in
		--exe) EXE=${2:?}; shift 2 ;;
		--user) RUN_USER=${2:?}; shift 2 ;;
		--dir) DIR=${2:?}; shift 2 ;;
		--dry-run) DRY_RUN=1; shift ;;
		*) usage ;;
	esac
done

sha384() {
	if command -v sha384sum > /dev/null 2>&1; then sha384sum "$1" | cut -d' ' -f1
	else shasum -a 384 "$1" | cut -d' ' -f1
	fi
}

docker inspect "$CONTAINER" > /dev/null 2>&1 || { echo "error: no container named $CONTAINER" >&2; exit 1; }
[ "$(docker inspect -f '{{.State.Running}}' "$CONTAINER")" = true ] || { echo "error: $CONTAINER is not running" >&2; exit 1; }

# The uid the executable runs as: the account the container's entrypoint drops to.
if [ -z "$RUN_USER" ]; then
	RUN_USER=$(docker exec "$CONTAINER" id -u netrisk 2> /dev/null || true)
	[ -n "$RUN_USER" ] || { echo "error: could not determine the application uid; pass --user" >&2; exit 1; }
fi

LIVE=$(docker exec "$CONTAINER" sha384sum "$EXE" | cut -d' ' -f1)
[ -n "$LIVE" ] || { echo "error: could not hash $EXE inside $CONTAINER" >&2; exit 1; }

DEST="$DIR/$(basename "$EXE")-${LIVE:0:12}"
echo "container : $CONTAINER"
echo "executable: $EXE"
echo "uid       : $RUN_USER"
echo "sha384    : $LIVE"
echo "host copy : $DEST"

if [ "$DRY_RUN" = 1 ]; then
	echo "dry run: nothing copied, nothing registered"
	exit 0
fi

mkdir -p "$DIR"
chmod 755 "$DIR"
if [ ! -f "$DEST" ] || [ "$(sha384 "$DEST")" != "$LIVE" ]; then
	docker cp "$CONTAINER:$EXE" "$DEST"
	[ "$(id -u)" != 0 ] || chown root:root "$DEST"
	chmod 755 "$DEST"
fi

COPY_HASH=$(sha384 "$DEST")
if [ "$COPY_HASH" != "$LIVE" ]; then
	echo "error: the host copy ($COPY_HASH) does not match the running executable ($LIVE); not registering" >&2
	rm -f "$DEST"
	exit 1
fi

set +e
mia app register --exe "$DEST" --for-user "$RUN_USER" \
	--reason "NetRisk container $CONTAINER (uid $RUN_USER): host copy of $EXE, sha384 ${LIVE:0:16}. Approve with an any-path scope."
rc=$?
set -e

case "$rc" in
	0|3) ;;
	*) echo "error: mia app register failed with status $rc" >&2; exit "$rc" ;;
esac

cat <<NEXT

Next:
  1. An administrator approves the request in CMIS: scope = any path, uid $RUN_USER, sha384 ${LIVE:0:16}...
  2. mia resync-allowlist --reload
  3. mia allowlist-diagnose --exe $DEST --uid $RUN_USER
  4. Test the vault connection in NetRisk.
NEXT
exit 0
