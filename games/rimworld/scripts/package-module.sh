#!/usr/bin/env bash
# Build the standalone RimWorld module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" rimworld \
  games/rimworld/modules/Re.Module.RimWorld/Re.Module.RimWorld.csproj
