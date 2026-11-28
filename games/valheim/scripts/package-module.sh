#!/usr/bin/env bash
# Build the standalone Valheim module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" valheim \
  games/valheim/modules/Re.Module.Valheim/Re.Module.Valheim.csproj
