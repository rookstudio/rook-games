#!/usr/bin/env bash
# Build the standalone Terraria module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" terraria \
  games/terraria/modules/Re.Module.Terraria/Re.Module.Terraria.csproj
