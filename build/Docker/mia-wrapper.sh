#!/bin/bash
# Installed as /usr/local/bin/mia, ahead of the agent's own /usr/bin/mia on PATH.
#
# Inside a container that uses the HOST's agent (MIA_MODE=host, or auto with the host's
# /run/ferrogate mounted on MIA_HOST_SOCKET_DIR) the helper socket is not at the CLI's default
# /run/ferrogate/mia.sock, so `docker exec <container> mia status` failed with "cannot reach the
# agent". start_mia_host exports the right path for the application only; a `docker exec` shell does
# not run the entrypoint, so this wrapper applies the same rule for the CLI.
#
# It never overrides FERROGATE_HELPER_SOCKET when one is set, and never touches an embedded agent
# (its socket is the default one), so `mia &` started by start_mia is unaffected.

MIA_BIN=${MIA_BIN:-/usr/bin/mia}
MIA_HOST_SOCKET_DIR=${MIA_HOST_SOCKET_DIR:-/run/ferrogate-host}

if [ -z "${FERROGATE_HELPER_SOCKET:-}" ]; then
	mode=${MIA_MODE:-}
	if [ -z "$mode" ]; then
		case "${MIA_ENABLE:-auto}" in
			0|false|no|off) mode=off ;;
			1|true|yes|on)  mode=embedded ;;
			*)              mode=auto ;;
		esac
	fi

	case "$mode" in
		host|auto)
			if [ -S "$MIA_HOST_SOCKET_DIR/mia.sock" ]; then
				export FERROGATE_HELPER_SOCKET="$MIA_HOST_SOCKET_DIR/mia.sock"
			fi
			;;
	esac
fi

exec "$MIA_BIN" "$@"
