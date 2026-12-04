#!/usr/bin/env bash
# Build the standalone Space Station 14 module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" ss14 \
  games/ss14/modules/Re.Module.SS14/Re.Module.SS14.csproj
