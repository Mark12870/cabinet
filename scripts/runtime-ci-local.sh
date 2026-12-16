#!/usr/bin/env bash
# Runs plugin scenarios the way .github/workflows/runtime.yml runs one shard: CI's fixture image,
# its hostname and MAC, a GitHub runner's 4 CPUs and 16 GB, and scripts/runtime-ci.sh's steps,
# against the Cabinet built into ./repo.
#
#   scripts/runtime-ci-local.sh <Scenario> [<Scenario>...]
#
# It sees what a CI checkout would: a shallow clone of HEAD with the working changes laid over it,
# so no secrets.env or build output. A credential reaches it only from this environment, as the
# workflow passes its secrets. The captures, logs and results land in
# tests/Cabinet.Runtime.Tests/ci-local/.
set -euo pipefail

IMAGE=ghcr.io/mark12870/cabinet-runtime:latest
CONTAINER=cabinet-ci-local
CI=/src/scripts/runtime-ci.sh
CREDENTIALS=(EMAIL PASSWORD DROPBOX USERNAME NATIVE_ACCESS PLUGIN_BOUTIQUE COMPLETE_ACCESS WAVES EMAIL_IMAP_HOST EMAIL_IMAP_PASSWORD)

cd "$(dirname "$0")/.."
OUT=tests/Cabinet.Runtime.Tests/ci-local
CHECKOUT="${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-ci-local/checkout"

[ $# -gt 0 ] || { echo 'usage: scripts/runtime-ci-local.sh <Scenario> [<Scenario>...]' >&2; exit 2; }
[ -d repo/refs ] || { echo 'no ./repo: build the Flatpak first' >&2; exit 1; }

classes=()
for class in "$@"; do
    classes+=("Cabinet.Runtime.Tests.Scenarios.${class#Cabinet.Runtime.Tests.Scenarios.}")
done

rm -rf "$CHECKOUT"
git clone --quiet --depth 1 "file://$PWD" "$CHECKOUT"
comm -z -23 <(git ls-files -z --cached --others --exclude-standard | sort -zu) <(git ls-files -z --deleted | sort -zu) |
    tar --create --null --files-from - | tar --extract --directory "$CHECKOUT"
git ls-files -z --deleted | (cd "$CHECKOUT" && xargs -0r rm -f --)
mkdir -p "$CHECKOUT/repo"

podman rm --force --time 0 "$CONTAINER" >/dev/null 2>&1 || true
trap 'podman rm --force --time 0 "$CONTAINER" >/dev/null 2>&1 || true' EXIT

podman run --detach --pull newer --name "$CONTAINER" --hostname ci --network bridge --mac-address 02:00:00:ca:b1:01 \
    --cpus 4 --memory 16g --privileged --device /dev/fuse --security-opt label=disable --userns keep-id:uid=1000,gid=1000 \
    --user root --volume "$CHECKOUT:/src" --volume "$PWD/repo:/src/repo" "$IMAGE" sleep infinity >/dev/null

status=0
podman exec "$CONTAINER" "$CI" prepare &&
    podman exec "$CONTAINER" "$CI" sync &&
    podman exec --env CABINET_RUNTIME_SUITE=scenarios "$CONTAINER" "$CI" setup &&
    podman exec --env CABINET_RUNTIME_SUITE=scenarios --env CABINET_RUNTIME_CLASSES="${classes[*]}" \
        "${CREDENTIALS[@]/#/--env=}" "$CONTAINER" "$CI" test || status=$?

podman exec "$CONTAINER" "$CI" collect /tmp/runtime
rm -rf "$OUT"
podman cp "$CONTAINER:/tmp/runtime" "$OUT"
exit "$status"
