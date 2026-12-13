#!/usr/bin/env bash
set -euo pipefail

die() {
    printf 'scenario-drive: %s\n' "$*" >&2
    exit 1
}

usage() {
    die "usage: scripts/scenario-drive.sh <scenario home> start <entry id> | click <title> <x> <y> | type <title> <prefix> <x> <y> < text | key <title> <key> | shot <title> <name> [<x0,y0 x1,y1>] | stop"
}

[ $# -ge 2 ] || usage

ROOT=${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}
BOX=${CABINET_RUNTIME_TOOLBOX:-cabinet-runtime}
HERE=$(cd "$(dirname "$0")" && pwd)
SCENARIO=$1
VERB=$2
shift 2
SCENARIO_ROOT="$ROOT/tmp/scenarios/$SCENARIO"
STATE="$SCENARIO_ROOT/drive"
SHOTS="$SCENARIO_ROOT/artefacts/drive"
SOCKET="cabinet-drive-$SCENARIO"

[ -d "$SCENARIO_ROOT/home" ] || die "no scenario home at $SCENARIO_ROOT/home; keep one with CABINET_RUNTIME_KEEP_HOMES=1"

in_box() {
    toolbox run --container "$BOX" env XDG_RUNTIME_DIR="$ROOT/runtime" "$@"
}

on_display() {
    in_box DISPLAY="$(<"$STATE/display")" "$@"
}

driving() {
    [ -f "$STATE/display" ] || die "not driving $SCENARIO; start it first"
}

window() {
    local found
    for _ in $(seq 60); do
        found=$(on_display xdotool search --onlyvisible --name "^$1\$" 2>/dev/null | head -n 1 || true)
        [ -n "$found" ] && { printf '%s\n' "$found"; return; }
        sleep 1
    done
    die "no window titled '$1' appeared within 60 s"
}

start() {
    [ $# -eq 1 ] || usage
    [ ! -f "$STATE/display" ] || die "already driving $SCENARIO on $(<"$STATE/display"); stop it first"
    mkdir -p "$STATE" "$SHOTS"
    rm -f "$STATE/weston.log"
    printf '%s\n' "$1" > "$STATE/entry"
    printf '[shell]\nclose-animation=none\n' > "$STATE/weston.ini"
    setsid toolbox run --container "$BOX" env -u DISPLAY -u WAYLAND_DISPLAY XDG_RUNTIME_DIR="$ROOT/runtime" \
        weston --backend=headless --width=1920 --height=1080 --refresh-rate=60000 --idle-time=0 --fake-seat \
        --xwayland --socket="$SOCKET" --log="$STATE/weston.log" --config="$STATE/weston.ini" \
        > /dev/null 2>&1 < /dev/null &
    local name=""
    for _ in $(seq 60); do
        name=$(grep -o -m 1 -E 'xserver listening on display :[0-9]+' "$STATE/weston.log" 2>/dev/null | grep -o -E ':[0-9]+$' || true)
        [ -n "$name" ] && break
        sleep 1
    done
    if [ -z "$name" ]; then
        in_box pkill -TERM -f "[w]eston .*--socket=$SOCKET" || true
        die "weston announced no X display: $(tail -n 5 "$STATE/weston.log" 2>/dev/null)"
    fi
    printf '%s\n' "$name" > "$STATE/display"
    setsid env CABINET_RUNTIME_DISPLAY="$name" "$HERE/runtime-cabinet.sh" "$SCENARIO" library launch "$1" \
        > "$STATE/launch.log" 2>&1 < /dev/null &
    printf 'Driving %s on %s; the launch log is %s\n' "$1" "$name" "$STATE/launch.log"
}

click() {
    [ $# -eq 3 ] || usage
    driving
    local id
    id=$(window "$1")
    on_display xdotool mousemove --window "$id" "$2" "$3"
    sleep 1
    on_display xdotool windowfocus "$id" mousemove --window "$id" "$2" "$3" \
        mousedown 1 sleep 0.2 mouseup 1
}

type_text() {
    [ $# -eq 4 ] || usage
    driving
    window "$1" > /dev/null
    local probe input
    probe=$(find "$ROOT/tmp/wine-probes" -name send-input.exe -print -quit)
    [ -n "$probe" ] || die "no send-input.exe under $ROOT/tmp/wine-probes; run a scenario once to build the probes"
    cp "$probe" "$SCENARIO_ROOT/home/.send-input.exe"
    input="$SCENARIO_ROOT/home/.input-drive"
    trap 'rm -f "$SCENARIO_ROOT/home/.input-drive"' EXIT
    local text
    text=$(cat)
    printf '%s' "$text" | iconv -f UTF-8 -t UTF-16LE > "$input"
    CABINET_RUNTIME_DISPLAY="$(<"$STATE/display")" "$HERE/runtime-cabinet.sh" "$SCENARIO" run "$2" \
        "Z:${SCENARIO_ROOT//\//\\}\\home\\.send-input.exe" "Z:${input//\//\\}" "$1" "$3" "$4"
}

key() {
    [ $# -eq 2 ] || usage
    driving
    on_display xdotool key --window "$(window "$1")" "$2"
}

shot() {
    [ $# -ge 2 ] && [ $# -le 3 ] || usage
    driving
    local id raw png hide=()
    id=$(window "$1")
    raw="$SHOTS/$2.xwd"
    png="$SHOTS/$2.png"
    [ $# -eq 3 ] && hide=(-fill black -draw "rectangle $3")
    on_display xwd -id "$id" -silent -out "$raw"
    in_box magick "$raw" "${hide[@]}" "$png"
    rm -f "$raw"
    printf '%s\n' "$png"
}

stop() {
    [ $# -eq 0 ] || usage
    driving
    CABINET_RUNTIME_DISPLAY="$(<"$STATE/display")" "$HERE/runtime-cabinet.sh" "$SCENARIO" library stop "$(<"$STATE/entry")" \
        > /dev/null 2>&1 || true
    in_box pkill -TERM -f "[w]eston .*--socket=$SOCKET" || true
    rm -rf "$STATE"
    printf 'Stopped driving %s\n' "$SCENARIO"
}

case "$VERB" in
    start) start "$@" ;;
    click) click "$@" ;;
    type) type_text "$@" ;;
    key) key "$@" ;;
    shot) shot "$@" ;;
    stop) stop "$@" ;;
    *) usage ;;
esac
