#!/usr/bin/env bash
# Build the unified HoYo family module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" hoyo \
  games/hoyo/modules/Re.Module.HoYo/Re.Module.HoYo.csproj
