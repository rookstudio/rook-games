#!/usr/bin/env bash
# Build the standalone Valheim module package. The base launcher is a sibling checkout and is never
# copied into the release archive intentionally: host assemblies are stripped by the launcher.
set -euo pipefail
cd "$(dirname "$0")/.."
out="artifacts/modules"
rm -rf "$out"
mkdir -p "$out"
dotnet publish modules/Re.Module.Valheim/Re.Module.Valheim.csproj \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  --output "$out/valheim" \
  --nologo
find "$out" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$out" -czf "$out/valheim-1.0.0.tar.gz" valheim
mkdir -p registries/valheim/packages
cp "$out/valheim-1.0.0.tar.gz" registries/valheim/packages/
printf 'package: %s\n' "$out/valheim-1.0.0.tar.gz"
