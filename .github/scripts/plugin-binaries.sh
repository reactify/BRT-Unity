#!/usr/bin/env bash
# Records and verifies which CI build produced the native plugin binaries
# committed in brt-unity-package/Runtime/Plugins.
#
#   plugin-binaries.sh write <run-id>   Record the binaries in the working tree as built
#                                       by workflow run <run-id> from the current commit.
#   plugin-binaries.sh check [--warn]   Fail unless the committed binaries are the recorded
#                                       CI build and native/ has not changed since.
#                                       With --warn, report problems but exit 0.
#
# The record lives in Runtime/Plugins/.build-info (a dotfile, so Unity ignores it
# and it needs no .meta). Override the location with BUILD_INFO_FILE.
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

PLUGINS=brt-unity-package/Runtime/Plugins
INFO=${BUILD_INFO_FILE:-$PLUGINS/.build-info}
BINARIES=(
  osx/AudioPluginBRTUnity.bundle/Contents/Info.plist
  osx/AudioPluginBRTUnity.bundle/Contents/MacOS/AudioPluginBRTUnity
  osx/AudioPluginBRTUnity.bundle/Contents/_CodeSignature/CodeResources
  x86_64/AudioPluginBRTUnity.dll
  Android/arm64-v8a/libAudioPluginBRTUnity.so
  iOS/libAudioPluginBRTUnity.a
)

sha256() {
  if command -v sha256sum > /dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1
}

# Git object id of the native/ tree: changes whenever any native source,
# build script or submodule pointer changes, and nothing else.
native_tree() { git rev-parse HEAD:native; }

write() {
  local run_id=${1:?usage: $0 write <run-id>}
  {
    echo "# Written by CI (.github/scripts/plugin-binaries.sh). Do not edit."
    echo "native-tree $(native_tree)"
    echo "commit $(git rev-parse HEAD)"
    echo "run $run_id"
    for f in "${BINARIES[@]}"; do
      echo "sha256 $(sha256 "$PLUGINS/$f") $f"
    done
  } > "$INFO"
  cat "$INFO"
}

check() {
  local level=error
  [[ ${1:-} == --warn ]] && level=warning
  local fix="Run the 'Build native plugin' workflow on this branch and merge its binaries PR."
  local problems=()

  if [[ ! -f $INFO ]]; then
    problems+=("No $INFO: the plugin binaries were not recorded as built by CI. $fix")
  else
    local recorded built_from
    recorded=$(awk '$1 == "native-tree" { print $2 }' "$INFO")
    built_from=$(awk '$1 == "commit" { print $2 }' "$INFO")
    if [[ $recorded != "$(native_tree)" ]]; then
      problems+=("Plugin binaries were built from ${built_from:0:7}, but native/ has changed since. $fix")
    fi
    for f in "${BINARIES[@]}"; do
      local expected actual
      expected=$(awk -v f="$f" '$1 == "sha256" && $3 == f { print $2 }' "$INFO")
      if [[ ! -f $PLUGINS/$f ]]; then
        problems+=("$PLUGINS/$f is missing.")
      elif [[ -z $expected ]]; then
        problems+=("$PLUGINS/$f is not recorded in $INFO. $fix")
      else
        actual=$(sha256 "$PLUGINS/$f")
        if [[ $actual != "$expected" ]]; then
          problems+=("$PLUGINS/$f differs from the CI build (was a local build committed?). $fix")
        fi
      fi
    done
  fi

  if (( ${#problems[@]} == 0 )); then
    echo "Plugin binaries match CI build $(awk '$1 == "run" { print $2 }' "$INFO") of native/ $(native_tree)."
    return 0
  fi
  for p in "${problems[@]}"; do
    if [[ -n ${GITHUB_ACTIONS:-} ]]; then echo "::$level::$p"; else echo "$level: $p" >&2; fi
  done
  [[ $level == warning ]]
}

case ${1:-} in
  write) shift; write "$@" ;;
  check) shift; check "$@" ;;
  *) echo "usage: $0 write <run-id> | check [--warn]" >&2; exit 2 ;;
esac
