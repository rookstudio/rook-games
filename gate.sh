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

# The publisher and the release registry must sign the same canonical bytes. The workspace
# keeps one builder; compare it when the sibling registry checkout is present.
if [ -f ../rook-registry/scripts/build-registry.py ] && \
   ! cmp -s scripts/build-registry.py ../rook-registry/scripts/build-registry.py; then
    echo "registry builder differs from ../rook-registry/scripts/build-registry.py" >&2
    exit 1
fi

echo "GAMES GATE GREEN"
