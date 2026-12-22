#!/usr/bin/env bash
# Build the separately installable drg-mint module, stage its archive in its own registry, and
# keep it beside the drg game package rather than inside the drg archive.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../../.." && pwd)
cd "$repo"

rid=${RID:-linux-x64}
portable=false
if [ "${RL_MODULE_PORTABLE:-0}" = 1 ]; then
  portable=true
fi
if [ "$#" -gt 0 ]; then
  printf 'package-mint-module: unexpected argument %s\n' "$1" >&2
  exit 2
fi

project=games/drg/modules/Re.Module.DrgMint/Re.Module.DrgMint.csproj
manifest=games/drg/modules/Re.Module.DrgMint/module.json
id=$(jq -r '.id // empty' "$manifest")
version=$(jq -r '.version // empty' "$manifest")
[ -n "$id" ] && [ -n "$version" ] || {
  printf 'package-mint-module: %s has no id or version\n' "$manifest" >&2
  exit 1
}
out=games/drg/artifacts/modules
registry=games/drg/registries/drg-mint
entry="$registry/modules/$id.json"
[ -f "$entry" ] || {
  printf 'package-mint-module: %s has no registry entry at %s\n' "$id" "$entry" >&2
  exit 1
}
entry_version=$(jq -r '.version // empty' "$entry")
entry_url=$(jq -r '.package.url // empty' "$entry")
[ "$entry_version" = "$version" ] || {
  printf 'package-mint-module: registry %s declares version %s but module.json is %s\n' \
    "$entry" "$entry_version" "$version" >&2
  exit 1
}
expected_archive="$id-$version.tar.gz"
case "$entry_url" in
  *"$expected_archive") ;;
  *)
    printf 'package-mint-module: registry %s package url %s does not point at %s\n' \
      "$entry" "$entry_url" "$expected_archive" >&2
    exit 1
    ;;
esac

stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
mkdir -p "$out" "$stage/modules/$id" "$registry/packages"

rook_root=${RookRoot:-$repo/../rook}
[ -x "$rook_root/scripts/check-module-provenance.sh" ] || {
  printf 'package-mint-module: provenance helper not found under %s\n' "$rook_root" >&2
  exit 1
}

publish_args=(
  --configuration Release
  --self-contained false
  -p:DebugType=None
  -p:DebugSymbols=false
  -p:ModuleVersion="$version"
  --output "$stage/modules/$id"
  --nologo
)
if [ "$portable" = false ]; then
  publish_args+=(--runtime "$rid")
fi
dotnet publish "$project" "${publish_args[@]}"
find "$stage/modules/$id" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
"$rook_root/scripts/check-module-provenance.sh" --strip "$stage"
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
  "$rook_root/scripts/sign-module.sh" "$stage/modules/$id" "$RL_MODULE_SIGNING_KEY"
else
  printf 'package-mint-module: %s is unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' "$id" >&2
fi

archive="$out/$expected_archive"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$stage/modules" -czf "$archive" "$id"
[ -s "$archive" ] || {
  printf 'package-mint-module: archive %s is empty\n' "$archive" >&2
  exit 1
}
cp "$archive" "$registry/packages/"
[ -s "$registry/packages/$expected_archive" ] || {
  printf 'package-mint-module: copy of %s is missing\n' "$expected_archive" >&2
  exit 1
}
printf 'package: %s\n' "$archive"
