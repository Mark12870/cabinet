#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -eq 0 ]; then
    echo "usage: scripts/run-scenarios.sh <ScenarioClass>..." >&2
    exit 2
fi

cd "$(realpath "$(dirname "$0")/..")"

ROOT="${CABINET_RUNTIME_ROOT:-${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-rt}"
least_free_kib=8000000
mkdir -p "$ROOT"
log="$ROOT/run-scenarios.log"

filters=()
for class in "$@"; do
    filters+=(--filter-class "*.$class")
done
mapfile -t forwarded < <(env | grep -E '^CABINET_(RUNTIME|TRY)_' || true)

toolbox run --container cabinet-runtime nice \
    dotnet build tests/Cabinet.Runtime.Tests --nologo -v q -m:1 -p:BuildInParallel=false > "$log" 2>&1 ||
    { tail -20 "$log"; exit 1; }

toolbox run --container cabinet-runtime env "${forwarded[@]}" nice \
    dotnet test --project tests/Cabinet.Runtime.Tests --no-build --parallel collections "${filters[@]}" > "$log" 2>&1 &
test=$!

while kill -0 "$test" 2> /dev/null; do
    free=$(df --output=avail -k "$ROOT" | tail -1)
    if [ "$free" -lt "$least_free_kib" ]; then
        echo "stopped: only ${free} KiB free under $ROOT"
        kill "$test" 2> /dev/null || true
        scripts/runtime-cleanup.sh > /dev/null 2>&1 || true
        break
    fi
    sleep 15
done

status=0
wait "$test" || status=$?
grep -E '^failed ' "$log" | cut -c1-200 || true
grep -E 'total:|failed:|succeeded:' "$log" || true
echo "log: $log"
exit "$status"
