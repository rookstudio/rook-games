#!/usr/bin/env bash
# Build the standalone Minecraft module package. The base launcher is a sibling checkout and is
# never copied into the release archive intentionally: host assemblies are stripped by the launcher.
set -euo pipefail
cd "$(dirname "$0")/.."
out="artifacts/modules"
rm -rf "$out"
mkdir -p "$out"
dotnet publish modules/Re.Module.Minecraft/Re.Module.Minecraft.csproj \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  --output "$out/minecraft" \
  --nologo
find "$out" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$out" -czf "$out/minecraft-1.0.0.tar.gz" minecraft
mkdir -p registries/minecraft/packages
cp "$out/minecraft-1.0.0.tar.gz" registries/minecraft/packages/
printf 'package: %s\n' "$out/minecraft-1.0.0.tar.gz"
