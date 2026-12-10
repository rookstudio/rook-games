#!/usr/bin/env bash
# Build the standalone Honkai: Star Rail module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" hsr \
  games/hsr/modules/Re.Module.Hsr/Re.Module.Hsr.csproj
