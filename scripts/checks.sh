#!/usr/bin/env bash
# Everything .github/workflows/ci.yml's checks job runs, so the hook and the human run one
# list. The runtime suite is the job beside it, and docs/TESTS.md owns that.
#
#   scripts/checks.sh            verify all of it, tests included
#   scripts/checks.sh --staged   what .githooks/pre-commit runs: reformat the staged code
#                                and stage the fix, skip what nothing is staged for, and run
#                                only the tests that read the tree, unless only code is staged
#   scripts/checks.sh --format-json   rewrite every tracked JSON file with jq
#
# Neither toolchain is on a Silverblue host, so this re-execs itself inside
# org.gnome.Sdk//50, which carries the same org.freedesktop.Sdk.Extension branch (25.08).
# It re-execs unconditionally: a dotnet elsewhere on PATH is a different version from the
# one CI uses, and a hook that disagrees with CI is worse than no hook.
# --no-restore is not a micro-optimisation: the implicit restore turns a 6 second format
# into a 19 second one, and a hook that slow is one nobody keeps.
# dotnet's two background servers have to be off, or the run hangs rather than ends: both
# outlive the command that started them, both keep the sandbox they were started in open,
# and a second run reaches the first one's compiler over a /tmp socket it cannot serve.
set -euo pipefail
shopt -s inherit_errexit

root=$(realpath "$(dirname "$0")/..")

if [ -z "${CABINET_CHECKS_IN_SDK:-}" ]; then
  exec flatpak run --share=network --filesystem="$root" --filesystem=xdg-cache/cabinet-checks:create --command=sh org.gnome.Sdk//50 -c '
    . /usr/lib/sdk/dotnet10/enable.sh
    export PATH=/usr/lib/sdk/rust-stable/bin:/usr/lib/sdk/llvm20/bin:$PATH
    export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK=1
    CABINET_CHECKS_IN_SDK=1 exec "$0" "$@"' "$(realpath "$0")" "$@"
fi

cd "$root"

if [ "${1:-}" = --staged ]; then
  git config --global --add safe.directory "$root"
fi

step() { printf '  %s\n' "$*" >&2; }

# Microsoft.Testing.Platform writes its results under the working directory unless told
# otherwise, and on CI the checkout's root belongs to the runner, not to the sandbox's user.
unit_tests() { dotnet test --project "tests/$1" --no-progress --results-directory "tests/$1/TestResults" --timeout 10m "${@:2}"; }

guards() {
  local project=$1 class
  shift
  local -a filters=()
  for class in "$@"; do filters+=(--filter-class "*.$class"); done
  unit_tests "$project" "${filters[@]}"
}

shell_files() { git -c safe.directory="$root" ls-files '*.sh' .githooks; }

shellcheck_binary() {
  local version=v0.11.0
  local dir="$HOME/.cache/cabinet-checks/shellcheck-$version"
  if [ ! -x "$dir/shellcheck" ]; then
    mkdir -p "$dir"
    curl -sSfL -o "$dir/shellcheck.tar.xz" \
      "https://github.com/koalaman/shellcheck/releases/download/$version/shellcheck-$version.linux.x86_64.tar.xz"
    printf '%s  %s\n' 8c3be12b05d5c177a04c29e3c78ce89ac86f1595681cab149b65b97c4e227198 "$dir/shellcheck.tar.xz" |
      sha256sum -c --quiet
    tar -xJf "$dir/shellcheck.tar.xz" -C "$dir" --no-same-owner --strip-components=1 "shellcheck-$version/shellcheck"
    rm "$dir/shellcheck.tar.xz"
  fi
  printf '%s\n' "$dir/shellcheck"
}

lint_shell() {
  local shellcheck f library=() others=()
  shellcheck=$(shellcheck_binary)
  for f in "$@"; do
    case $f in
      data/library/*) library+=("$f") ;;
      *) others+=("$f") ;;
    esac
  done
  if [ ${#others[@]} -gt 0 ]; then "$shellcheck" --severity=warning "${others[@]}"; fi
  if [ ${#library[@]} -gt 0 ]; then "$shellcheck" --severity=warning --shell=bash "${library[@]}"; fi
}

json_files() { git -c safe.directory="$root" ls-files '*.json' ':!flatpak/nuget-sources.json'; }

format_json() {
  local f formatted
  for f in "$@"; do
    formatted=$(jq --indent 2 . "$f")
    printf '%s\n' "$formatted" > "$f"
  done
}

verify_json() {
  local f unformatted=()
  while read -r f; do
    jq --indent 2 . "$f" | cmp -s - "$f" || unformatted+=("$f")
  done < <(json_files)
  if [ ${#unformatted[@]} -gt 0 ]; then
    printf 'not formatted with jq --indent 2: %s\n' "${unformatted[*]}" >&2
    printf 'run scripts/checks.sh --format-json\n' >&2
    return 1
  fi
}

runtime_pin() {
  local sdk props pinned bundled
  sdk=$(dotnet --list-sdks | tail -1)
  props="${sdk#* [}"
  props="${props%]}/${sdk%% *}/Microsoft.NETCoreSdk.BundledVersions.props"
  pinned=$(sed -n 's:.*<RuntimeFrameworkVersion>\(.*\)</RuntimeFrameworkVersion>.*:\1:p' src/Directory.Build.props)
  bundled=$(sed -n 's:.*<BundledNETCoreAppPackageVersion>\(.*\)</BundledNETCoreAppPackageVersion>.*:\1:p' "$props")
  if [ "$bundled" != "$pinned" ]; then
    printf '::warning::the SDK bundles .NET runtime %s but src/Directory.Build.props pins %s; ' "$bundled" "$pinned" >&2
    printf 'move the pin and regenerate flatpak/nuget-sources.json deliberately\n' >&2
  fi
}

if [ "${1:-}" = --format-json ]; then
  mapfile -t json < <(json_files)
  format_json "${json[@]}"
  exit 0
fi

if [ "${1:-}" != --staged ]; then
  step 'jq';              verify_json
  step 'shellcheck';      mapfile -t shell < <(shell_files); lint_shell "${shell[@]}"
  step 'runtime pin';     runtime_pin
  step 'dotnet format';   dotnet format --verify-no-changes
  step 'dotnet build';    dotnet build src/Cabinet.Cli --nologo -v q
  step 'dotnet build';    dotnet build src/Cabinet.Gui --nologo -v q \
                            -p:UseSharedCompilation=false
  step 'dotnet build';    dotnet build tests/Cabinet.Runtime.Tests --nologo -v q
  step 'dotnet build';    dotnet build tools/Tools.slnx --nologo -v q
  step 'dotnet format';   dotnet format tools/Tools.slnx --verify-no-changes
  step 'dotnet test';     unit_tests Cabinet.Core.Tests
  step 'dotnet test';     unit_tests Cabinet.Library.Tests
  step 'dotnet test';     unit_tests Cabinet.Doctor.Tests
  step 'dotnet test';     unit_tests Cabinet.Cli.Tests
  step 'cargo build';     (cd shim && cargo build)
  step 'dotnet test';     unit_tests Cabinet.Contract.Tests
  step 'appstreamcli';    appstreamcli validate --no-net flatpak/io.github.mark12870.cabinet.metainfo.xml
  step 'cargo fmt';       (cd shim && cargo fmt --check)
  step 'cargo fmt';       (cd tools/wine-probes && cargo fmt --check)
  step 'cargo clippy';    (cd shim && cargo clippy --all-targets -- -D warnings)
  step 'cargo test';      (cd shim && cargo test)
  exit 0
fi

mapfile -t staged < <(git diff --cached --name-only --diff-filter=ACMR)

declare -A is_staged=() is_dirty=()
for f in "${staged[@]}"; do is_staged[$f]=1; done
while read -r f; do [ -n "$f" ] && is_dirty[$f]=1; done < <(git diff --name-only)

cs=(); json=(); shell=(); rust=no; metainfo=no; tree=no
for f in "${staged[@]}"; do
  case $f in
    *.cs) cs+=("$f") ;;
    flatpak/nuget-sources.json) ;;
    *.json) json+=("$f") ;;
    *.sh|.githooks/*) shell+=("$f") ;;
    shim/*) rust=yes ;;
    flatpak/io.github.mark12870.cabinet.metainfo.xml) metainfo=yes ;;
  esac
  case $f in
    tests/Cabinet.Runtime.Tests/*|src/Cabinet.Core/Layout.cs) tree=yes ;;
    src/*.cs|tests/*.cs|tools/*.cs) ;;
    *) tree=yes ;;
  esac
done

watched=("${cs[@]}" "${json[@]}")
if [ "$rust" = yes ]; then watched+=(shim/src/main.rs); fi

declare -A before=()
for f in "${watched[@]}"; do
  [ -e "$f" ] && before[$f]=$(git hash-object -- "$f")
done

if [ ${#cs[@]} -gt 0 ]; then
  step 'dotnet format'
  dotnet format --no-restore --include "${cs[@]}"
fi

if [ ${#json[@]} -gt 0 ]; then
  step 'jq'
  format_json "${json[@]}"
fi

if [ ${#shell[@]} -gt 0 ]; then
  step 'shellcheck'
  lint_shell "${shell[@]}"
fi

if [ "$rust" = yes ]; then
  step 'cargo fmt';    (cd shim && cargo fmt)
  step 'cargo clippy'; (cd shim && cargo clippy --all-targets -- -D warnings)
  step 'cargo test';   (cd shim && cargo test)
fi

if [ "$tree" = yes ]; then
  step 'dotnet test'; guards Cabinet.Core.Tests ManifestTests WorkflowTests ShimParityTests DocumentationTests \
                        RuntimeSuiteTests CatalogueUpdateCoverageTests CatalogueUpdateTests
  step 'dotnet test'; guards Cabinet.Library.Tests CatalogueTests InstallScriptTests
  step 'dotnet test'; guards Cabinet.Cli.Tests GrammarTests
fi

if [ "$metainfo" = yes ]; then
  step 'appstreamcli'
  appstreamcli validate --no-net flatpak/io.github.mark12870.cabinet.metainfo.xml
fi

formatted=(); blocked=()
for f in "${watched[@]}"; do
  [ -e "$f" ] || continue
  [ "$(git hash-object -- "$f")" = "${before[$f]:-}" ] && continue
  if [ -n "${is_staged[$f]:-}" ] && [ -z "${is_dirty[$f]:-}" ]; then
    git add -- "$f"
    formatted+=("$f")
  else
    blocked+=("$f")
  fi
done

if [ ${#formatted[@]} -gt 0 ]; then
  printf 'reformatted and staged: %s\n' "${formatted[*]}" >&2
fi

if [ ${#blocked[@]} -gt 0 ]; then
  printf 'reformatted, but NOT staged because the file had unstaged changes too:\n' >&2
  printf '  %s\n' "${blocked[@]}" >&2
  printf 'review the diff and stage it yourself, or commit with --no-verify\n' >&2
  exit 1
fi

exit 0
