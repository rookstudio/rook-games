#!/usr/bin/env bash
# Build every official game module, stage its archive, then regenerate that game's child registry.
# Games are independent: one broken game must not silently take the others down, so the loop stops
# on the first failure and that game is fixed before the release is published.
set -euo pipefail
cd "$(dirname "$0")/.."

rid=${RID:-}
portable=${RL_MODULE_PORTABLE:-0}
games=()
while [ $# -gt 0 ]; do
  case "$1" in
    --portable)
      portable=1
      shift
      ;;
    --rid)
      [ $# -ge 2 ] || { printf 'package-all: --rid needs a value\n' >&2; exit 2; }
      rid=$2
      shift 2
      ;;
    --rid=*)
      rid=${1#*=}
      shift
      ;;
    --*)
      printf 'package-all: unknown option %s\n' "$1" >&2
      exit 2
      ;;
    *)
      games+=("$1")
      shift
      ;;
  esac
done
if [ -n "$rid" ]; then
  export RID=$rid
fi
export RL_MODULE_PORTABLE=$portable

if [ ${#games[@]} -eq 0 ]; then
  for dir in games/*/; do
    # A shared ecosystem library (games/hoyo) has no module of its own; only directories that
    # carry modules/ are games the packager builds and publishes.
    [ -d "$dir/modules" ] || continue
    games+=("$(basename "$dir")")
  done
fi

for game in "${games[@]}"; do
  test -d "games/$game" || { echo "unknown game: $game" >&2; exit 1; }
  echo "» packaging $game"
  bash "games/$game/scripts/package-module.sh"
  name=$(jq -r '.displayName // empty' "games/$game/registries/$game/source.json")
  [ -n "$name" ] || name="$game"
  python3 "scripts/build-registry.py" --dir "games/$game/registries/$game" \
    --name "$name module registry"
done
