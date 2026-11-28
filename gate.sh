#!/usr/bin/env bash
# The games gate: compile the whole workspace with warnings as errors, run every unit suite, then
# package every game module and rebuild each child registry. The launcher has its own gate; this
# repository verifies the game side against the public SDK contracts.
set -euo pipefail
cd "$(dirname "$0")"

dotnet build rook-games.slnx --configuration Release --nologo
dotnet test rook-games.slnx --configuration Release --no-build --nologo -m:1

bash scripts/package-all.sh

for registry in games/*/registries/*/; do
  test -f "$registry/registry.json" || { echo "missing registry: $registry/registry.json" >&2; exit 1; }
  test -d "$registry/packages" || { echo "missing packages: $registry/packages" >&2; exit 1; }
done

echo "GAMES GATE GREEN"
