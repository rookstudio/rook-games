#!/usr/bin/env bash
# Packages the unofficial Hytale local-test module. No registry entry, no signing, no publication.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
root="$repo/unofficial/hytale-offline"
project="$root/modules/Re.Module.HytaleOffline/Re.Module.HytaleOffline.csproj"
manifest="$root/modules/Re.Module.HytaleOffline/module.json"
version=$(jq -r '.version // empty' "$manifest")
[ -n "$version" ] || { echo "package-module: no version in $manifest" >&2; exit 1; }

out="$root/artifacts/modules"
stage="$root/artifacts/stage/modules/hytale-offline"
rid=${RID:-linux-x64}
rm -rf "$root/artifacts"
mkdir -p "$stage" "$out"

dotnet publish "$project" \
  --configuration Release \
  --self-contained false \
  --runtime "$rid" \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -p:ModuleVersion="$version" \
  --output "$stage" \
  --nologo

find "$stage" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
if [ -x "$repo/../rook/scripts/check-module-provenance.sh" ]; then
  "$repo/../rook/scripts/check-module-provenance.sh" --strip "$root/artifacts/stage"
fi

archive="$out/hytale-offline-$version.tar.gz"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$root/artifacts/stage/modules" -czf "$archive" hytale-offline
rm -rf "$root/artifacts/stage"
printf 'package: %s\n' "$archive"
