#!/usr/bin/env bash
# Lists every scenario attempt that did not pass in a Plugins run, with the last lines of its
# message, from the runtime-N artifacts of the shards that have finished without passing. It
# works while the run is still going, before its logs and diagnosis exist.
#
#   scripts/plugins-failures.sh [<run id>]    the newest Plugins run by default
#
# The artifacts stay in ~/.cache/cabinet-plugins/<run>/ for reading their captures and logs.
set -euo pipefail

cd "$(dirname "$0")/.."

repository=$(gh repo view --json nameWithOwner --jq .nameWithOwner)
run=${1:-$(gh run list --workflow plugins.yml --limit 1 --json databaseId --jq '.[0].databaseId')}
store="${XDG_CACHE_HOME:-$HOME/.cache}/cabinet-plugins/$run"
tools="$store/ci"

gh run view "$run" --json status,conclusion --jq '"run \(.status) \(.conclusion // "")"'
mapfile -t shards < <(gh run view "$run" --json jobs --jq '.jobs[]
    | select(.conclusion == "failure" or .conclusion == "timed_out" or .conclusion == "cancelled")
    | .name | capture("^runtime (?<n>[0-9]+) /") | .n')

if [ ${#shards[@]} -eq 0 ]; then
    echo 'no shard has failed'
    exit 0
fi

mkdir -p "$store"
dotnet build tools/Cabinet.Ci --nologo -v q -o "$tools" >/dev/null

for shard in "${shards[@]}"; do
    echo "== runtime $shard"
    artifact="$store/runtime-$shard"

    if [ ! -d "$artifact" ]; then
        id=$(gh api "repos/$repository/actions/runs/$run/artifacts" \
            --jq "[.artifacts[] | select(.name == \"runtime-$shard\") | .id] | last // empty")
        if [ -z "$id" ]; then
            echo '    uploaded no artifact'
            continue
        fi
        rm -rf "$artifact.part"
        gh api "repos/$repository/actions/artifacts/$id/zip" > "$artifact.zip"
        unzip -q "$artifact.zip" -d "$artifact.part"
        rm "$artifact.zip"
        mv "$artifact.part" "$artifact"
    fi

    if [ ! -f "$artifact/TestResults/runtime.trx" ]; then
        echo '    no test results: the shard stopped before its tests ran'
        continue
    fi

    dotnet "$tools/Cabinet.Ci.dll" scenario-failures "$artifact/TestResults/runtime.trx"
done
