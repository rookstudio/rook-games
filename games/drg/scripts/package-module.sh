#!/usr/bin/env bash
# Build the standalone DRG module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" drg \
  games/drg/modules/Re.Module.Drg/Re.Module.Drg.csproj
