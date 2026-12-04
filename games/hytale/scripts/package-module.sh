#!/usr/bin/env bash
# Build the standalone Hytale module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" hytale \
  games/hytale/modules/Re.Module.Hytale/Re.Module.Hytale.csproj
