#!/usr/bin/env bash
# Build the standalone Genshin Impact module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" genshin \
  games/genshin/modules/Re.Module.Genshin/Re.Module.Genshin.csproj
