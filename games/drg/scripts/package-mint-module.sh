#!/usr/bin/env bash
# Build the separately installed drg-mint module. It is not part of the drg game package and is
# never written into the drg child registry; install the resulting archive explicitly.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
cd "$repo"

project=games/drg/modules/Re.Module.DrgMint/Re.Module.DrgMint.csproj
manifest=games/drg/modules/Re.Module.DrgMint/module.json
id=$(jq -r '.id' "$manifest")
version=$(jq -r '.version' "$manifest")
rid=${RID:-linux-x64}
out=games/drg/artifacts/mint
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT

mkdir -p "$out" "$stage/modules/$id"
publish_args=(
  --configuration Release
  --self-contained false
  -p:DebugType=None
  -p:DebugSymbols=false
  -p:ModuleVersion="$version"
  --output "$stage/modules/$id"
  --nologo
)
if [ "${RL_MODULE_PORTABLE:-0}" != 1 ]; then
  publish_args+=(--runtime "$rid")
fi
dotnet publish "$project" "${publish_args[@]}"
find "$stage/modules/$id" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
"$repo/../rook/scripts/check-module-provenance.sh" --strip "$stage"
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
  "$repo/../rook/scripts/sign-module.sh" "$stage/modules/$id" "$RL_MODULE_SIGNING_KEY"
else
  printf 'package-mint-module: %s is unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' "$id" >&2
fi
archive="$out/$id-$version.tar.gz"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$stage/modules" -czf "$archive" "$id"
[ -s "$archive" ] || { printf 'package-mint-module: %s is empty\n' "$archive" >&2; exit 1; }
printf 'package: %s\n' "$archive"
