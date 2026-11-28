#!/usr/bin/env bash
# Build the standalone Sunrise module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" sunrise \
  games/sunrise/modules/Re.Module.Sunrise/Re.Module.Sunrise.csproj
