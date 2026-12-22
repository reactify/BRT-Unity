#!/usr/bin/env bash
# Records and verifies which CI build produced the native plugin binaries
# committed in brt-unity-package/Runtime/Plugins.
#
#   plugin-binaries.sh write <run-id>   Record the binaries in the working tree as built
#                                       by workflow run <run-id> from the current commit.
#   plugin-binaries.sh check [--warn]   Fail unless the committed binaries are the recorded
#                                       CI build, native/ has not changed since, and every
#                                       binary exports each function the C# DllImports.
#                                       With --warn, report problems but exit 0.
#                                       Needs LLVM's nm and objdump (Xcode's will do).
#
# The record lives in Runtime/Plugins/.build-info (a dotfile, so Unity ignores it
# and it needs no .meta). Override the location with BUILD_INFO_FILE.
set -euo pipefail
export LC_ALL=C # consistent sort order for comm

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

# An LLVM tool: llvm-<name>, Ubuntu's versioned llvm-<name>-N, or Xcode's <name>.
llvm_tool() {
  local t
  for t in "llvm-$1" $(compgen -c "llvm-$1-" | sort -V | tail -n 1); do
    if command -v "$t" > /dev/null; then echo "$t"; return; fi
  done
  if "$1" --version 2> /dev/null | grep -q LLVM; then echo "$1"; return; fi
  echo "LLVM $1 not found" >&2
  return 1
}

# Functions the C# imports from the plugin (EntryPoint if given, else the method name).
csharp_imports() {
  grep -rl --include='*.cs' 'DllImport' brt-unity-package | xargs awk '
    /\[DllImport/ {
      pending = 1; entry = ""
      if (match($0, /EntryPoint *= *"[^"]+"/)) { entry = substr($0, RSTART, RLENGTH); sub(/.*= *"/, "", entry); sub(/"$/, "", entry) }
    }
    pending && /extern/ && match($0, /[A-Za-z_][A-Za-z0-9_]* *\(/) {
      name = substr($0, RSTART, RLENGTH); sub(/ *\($/, "", name)
      print (entry != "" ? entry : name); pending = 0
    }' | sort -u
}

# Functions a plugin binary exports.
exports() {
  local nm objdump
  nm=$(llvm_tool nm) && objdump=$(llvm_tool objdump) || return 1
  case $1 in
    *.so)  "$nm" -D --defined-only "$1" | awk 'NF == 3 { print $3 }' ;;
    *.dll) "$objdump" -p "$1" | awk '/^Export Table/ { t = 1 } t && $1 ~ /^[0-9]+$/ && NF == 3 { print $3 }' ;;
    # Mach-O (static library or universal bundle binary): drop the C symbol prefix.
    *)     "$nm" -gU "$1" | awk 'NF == 3 && $2 == "T" { sub(/^_/, "", $3); print $3 }' ;;
  esac | sort -u
}

# The plugin binary for each platform, and so which ones must export the C# imports.
PLUGIN_LIBRARIES=(
  osx/AudioPluginBRTUnity.bundle/Contents/MacOS/AudioPluginBRTUnity
  x86_64/AudioPluginBRTUnity.dll
  Android/arm64-v8a/libAudioPluginBRTUnity.so
  iOS/libAudioPluginBRTUnity.a
)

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

  # Every C# DllImport must resolve, or Unity throws EntryPointNotFoundException.
  # Except BRTHotReload*: only the hot reload loader exports them, and the C# expects
  # them to be missing from the plugin as it's shipped.
  local imports lib exported missing
  imports=$(csharp_imports | grep -v '^BRTHotReload' || true)
  for lib in "${PLUGIN_LIBRARIES[@]}"; do
    [[ -f $PLUGINS/$lib ]] || continue # already reported above
    exported=$(exports "$PLUGINS/$lib")
    missing=$(comm -23 <(echo "$imports") <(echo "$exported") | paste -sd ' ' -)
    if [[ -n $missing ]]; then
      problems+=("$PLUGINS/$lib does not export $missing, which the C# calls. $fix")
    fi
  done

  if (( ${#problems[@]} == 0 )); then
    echo "Plugin binaries match CI build $(awk '$1 == "run" { print $2 }' "$INFO") of native/ $(native_tree)" \
      "and export all $(echo "$imports" | wc -l | tr -d ' ') functions the C# imports."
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
