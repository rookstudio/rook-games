#!/usr/bin/env bash
# Build the standalone Zenless Zone Zero module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" zzz \
  games/zzz/modules/Re.Module.Zzz/Re.Module.Zzz.csproj
