#!/usr/bin/env bash
set -euo pipefail

die() {
    printf 'plugin-opens: %s\n' "$*" >&2
    exit 1
}

[ $# -eq 1 ] || die "usage: scripts/plugin-opens.sh <.vst3, .clap or VST2 .so plugin>"

ROOT=${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}
BOX=${CABINET_RUNTIME_TOOLBOX:-cabinet-runtime}
CARLA="$ROOT/home/.var/app/io.github.mark12870.cabinet/data/carla-tests/prefix"
DISCOVERY="$CARLA/lib/carla/carla-discovery-native"

plugin=$(realpath "$1")
case $plugin in
    *.vst3) format=vst3 ;;
    *.clap) format=clap ;;
    *.so) format=vst ;;
    *) die "$1 is not a .vst3, .clap or VST2 .so plugin" ;;
esac

[ -x "$DISCOVERY" ] || die "no Carla under $CARLA; run scripts/setup-runtime-tests.sh first"
toolbox run --container "$BOX" sh -c 'command -v gdb' > /dev/null || die "no gdb in $BOX; run scripts/setup-runtime-tests.sh"

home=$(mktemp -d "$ROOT/tmp/plugin-opens.XXXXXX")
trap 'rm -rf "$home"' EXIT

catch() {
    printf '%s\n' "catch syscall $1" 'commands' 'silent' "printf \"OPENED %s\\n\", (char *) $2" 'continue' 'end'
}

{
    printf '%s\n' 'set pagination off' 'set follow-fork-mode child' 'set detach-on-fork off'
    catch openat '$rsi'
    catch newfstatat '$rsi'
    catch statx '$rsi'
    catch faccessat '$rsi'
    catch faccessat2 '$rsi'
    catch access '$rdi'
    catch stat '$rdi'
    printf '%s\n' 'run'
} > "$home/.gdb"

toolbox run --container "$BOX" env -i PATH=/usr/bin:/bin HOME="$home" \
    XDG_CONFIG_HOME="$home/.config" XDG_DATA_HOME="$home/.local/share" XDG_CACHE_HOME="$home/.cache" \
    timeout 120 gdb -q -batch -x "$home/.gdb" --args "$DISCOVERY" "$format" "$plugin" 2> "$home/gdb.log" > "$home/opened" ||
    true

grep -q '^OPENED ' "$home/opened" || die "gdb saw nothing open: $(tail -n 5 "$home/gdb.log")"

sed -n 's/^OPENED //p' "$home/opened" |
    grep -v -e "^$plugin" -e "^$CARLA/" -e '^/proc/' -e '^/sys/' -e '^/dev/' -e '^/etc/ld\.so' \
        -e '^/\(usr/\)\?lib\(64\)\?/[^/]*$' -e '/glibc-hwcaps/' -e '^/etc/fonts/' -e '^/usr/\(local/\)\?share/fonts' \
        -e "^$home/\.fonts" -e "^$home/\.local/share/fonts" -e '^/etc/localtime' -e '^/usr/share/zoneinfo/' \
        -e '^/usr/share/locale/' -e '^/usr/lib/locale/' -e '^$' |
    sed "s#^$home#~#" |
    sort -u || true
