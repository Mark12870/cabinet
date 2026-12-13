#!/usr/bin/env bash
set -euo pipefail

die() {
    printf 'rt: %s\n' "$*" >&2
    exit 1
}

[ $# -ge 1 ] || die "usage: scripts/rt.sh <cabinet arguments...>"

APP=io.github.mark12870.cabinet
ROOT=${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}
BOX=${CABINET_RUNTIME_TOOLBOX:-cabinet-runtime}
HOME_DIR="$ROOT/home"
FLATPAK_USER="$HOME_DIR/.local/share/flatpak"

[ -f "$ROOT/.cabinet-runtime-root" ] || die "$ROOT is not a runtime root; run scripts/setup-runtime-tests.sh first"

display=()
[ -n "${CABINET_RUNTIME_DISPLAY:-}" ] && display=("DISPLAY=$CABINET_RUNTIME_DISPLAY" "XAUTHORITY=${XAUTHORITY:-}")

exec toolbox run --container "$BOX" env -u DISPLAY -u WAYLAND_DISPLAY \
    HOME="$HOME_DIR" XDG_RUNTIME_DIR="$ROOT/runtime" \
    XDG_DATA_HOME="$HOME_DIR/.local/share" XDG_CONFIG_HOME="$HOME_DIR/.config" \
    XDG_CACHE_HOME="$HOME_DIR/.cache" \
    FLATPAK_USER_DIR="$FLATPAK_USER" FLATPAK_SYSTEM_DIRS=/var/lib/flatpak \
    "${display[@]}" \
    flatpak run --nofilesystem=home --filesystem="$ROOT":create \
    --env=HOME="$HOME_DIR" --env=XDG_RUNTIME_DIR="$ROOT/runtime" \
    --env=FLATPAK_USER_DIR="$FLATPAK_USER" --env=CABINET_RUNTIME_ROOT="$ROOT" \
    "$APP" "$@"
