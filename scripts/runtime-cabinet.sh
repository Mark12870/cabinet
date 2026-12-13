#!/usr/bin/env bash
set -euo pipefail

die() {
    printf 'runtime-cabinet: %s\n' "$*" >&2
    exit 1
}

[ $# -ge 1 ] || die "usage: scripts/runtime-cabinet.sh <scenario home> [cabinet arguments...]"

APP=io.github.mark12870.cabinet
ROOT=${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}
BOX=${CABINET_RUNTIME_TOOLBOX:-cabinet-runtime}
SCENARIO_HOME="$ROOT/tmp/scenarios/$1/home"
FLATPAK_USER="$ROOT/home/.local/share/flatpak"
shift

[ -d "$SCENARIO_HOME" ] || die "no scenario home at $SCENARIO_HOME; keep one with CABINET_RUNTIME_KEEP_HOMES=1"

display=()
[ -n "${CABINET_RUNTIME_DISPLAY:-}" ] && display=("DISPLAY=$CABINET_RUNTIME_DISPLAY" "XAUTHORITY=${XAUTHORITY:-}")

inside=(toolbox run --container "$BOX")
grep -qx 'backend=direct' "$ROOT/config" 2>/dev/null && inside=()

exec "${inside[@]}" env \
    HOME="$SCENARIO_HOME" XDG_RUNTIME_DIR="$ROOT/runtime" \
    XDG_DATA_HOME="$SCENARIO_HOME/.local/share" XDG_CONFIG_HOME="$SCENARIO_HOME/.config" \
    XDG_CACHE_HOME="$SCENARIO_HOME/.cache" \
    FLATPAK_USER_DIR="$FLATPAK_USER" FLATPAK_SYSTEM_DIRS=/var/lib/flatpak \
    "${display[@]}" \
    flatpak run --nofilesystem=home \
    --filesystem="$SCENARIO_HOME:create" --filesystem="$FLATPAK_USER/app/$APP:ro" \
    --env=HOME="$SCENARIO_HOME" --env=XDG_RUNTIME_DIR="$ROOT/runtime" --env=FLATPAK_USER_DIR="$FLATPAK_USER" \
    "$APP" "$@"
