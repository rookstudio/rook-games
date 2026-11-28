#!/usr/bin/env bash
# Build the standalone Sunrise module package. The base launcher is a sibling checkout and is never
# copied into the release archive intentionally: host assemblies are stripped by the launcher.
set -euo pipefail
cd "$(dirname "$0")/.."
out="artifacts/modules"
rm -rf "$out"
mkdir -p "$out"
dotnet publish modules/Re.Module.Sunrise/Re.Module.Sunrise.csproj \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  --output "$out/sunrise" \
  --nologo
find "$out" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$out" -czf "$out/sunrise-1.0.0.tar.gz" sunrise
mkdir -p registries/sunrise/packages
cp "$out/sunrise-1.0.0.tar.gz" registries/sunrise/packages/
printf 'package: %s\n' "$out/sunrise-1.0.0.tar.gz"
