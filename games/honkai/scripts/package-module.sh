#!/usr/bin/env bash
# Build the standalone Honkai Impact 3rd module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" honkai \
  games/honkai/modules/Re.Module.Honkai/Re.Module.Honkai.csproj
