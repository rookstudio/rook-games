#!/usr/bin/env bash
# Build every official game module, stage its archive, then regenerate that game's child registry.
# Games are independent: one broken game must not silently take the others down, so the loop stops
# on the first failure and that game is fixed before the release is published.
set -euo pipefail
cd "$(dirname "$0")/.."

if [ $# -gt 0 ]; then
  games=("$@")
else
  games=()
  for dir in games/*/; do
    games+=("$(basename "$dir")")
  done
fi

for game in "${games[@]}"; do
  test -d "games/$game" || { echo "unknown game: $game" >&2; exit 1; }
  echo "» packaging $game"
  bash "games/$game/scripts/package-module.sh"
  python3 "games/$game/scripts/build-registry.py" --dir "games/$game/registries/$game"
done
