#!/usr/bin/env bash
# Build the standalone Terraria module package. The base launcher is a sibling checkout and is never
# copied into the release archive intentionally: host assemblies are stripped by the launcher.
set -euo pipefail
cd "$(dirname "$0")/.."
out="artifacts/modules"
rm -rf "$out"
mkdir -p "$out"
dotnet publish modules/Re.Module.Terraria/Re.Module.Terraria.csproj \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  --output "$out/terraria" \
  --nologo
find "$out" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$out" -czf "$out/terraria-1.0.0.tar.gz" terraria
mkdir -p registries/terraria/packages
cp "$out/terraria-1.0.0.tar.gz" registries/terraria/packages/
printf 'package: %s\n' "$out/terraria-1.0.0.tar.gz"
