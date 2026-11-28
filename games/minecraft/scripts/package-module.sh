#!/usr/bin/env bash
# Build the standalone Minecraft module package through the shared game package pipeline.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
exec "$repo/scripts/package-game-module.sh" minecraft \
  games/minecraft/modules/Re.Module.Minecraft/Re.Module.Minecraft.csproj
