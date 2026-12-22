#!/usr/bin/env bash
# Build the standalone DRG module package through the shared game package pipeline, then build
# the separate Mint integration package. Mint is an independent optional package, not a
# component of drg.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
"$repo/scripts/package-game-module.sh" drg \
  games/drg/modules/Re.Module.Drg/Re.Module.Drg.csproj
exec "$repo/games/drg/scripts/package-mint-module.sh"
