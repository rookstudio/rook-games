#!/usr/bin/env bash
# Build one game module, strip host-owned assemblies, and stage its archive and child registry entry.
# Game-local scripts call this with their repository-relative project path; the game name never
# enters the launcher source or this helper.
set -euo pipefail
cd "$(dirname "$0")/.."

id=${1:-}
project=${2:-}
[ -n "$id" ] && [ -n "$project" ] || {
  printf 'Usage: %s <module-id> <project-path>\n' "$0" >&2
  exit 1
}

manifest="$(dirname "$project")/module.json"
[ -f "$manifest" ] || {
  printf 'package-game-module: missing %s\n' "$manifest" >&2
  exit 1
}
command -v jq >/dev/null || {
  printf 'package-game-module: jq is required\n' >&2
  exit 1
}
version=$(jq -r '.version // empty' "$manifest")
[ -n "$version" ] || {
  printf 'package-game-module: %s has no version\n' "$manifest" >&2
  exit 1
}

module_dir=$(dirname "$project")
game_root=$(dirname "$(dirname "$module_dir")")
out="$game_root/artifacts/modules"
stage="$(pwd)/$out/publish"
rm -rf "$out"
mkdir -p "$stage/modules" "$game_root/registries/$id/packages"

rook_root=${RookRoot:-$(pwd)/../rook}
[ -x "$rook_root/scripts/check-module-provenance.sh" ] || {
  printf 'package-game-module: provenance helper not found under %s\n' "$rook_root" >&2
  exit 1
}

dotnet publish "$project" \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained false \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  --output "$stage/modules/$id" \
  --nologo
find "$stage/modules/$id" -type f \( -name '*.pdb' -o -name '*.xml' \) -delete
"$rook_root/scripts/check-module-provenance.sh" --strip "$stage"
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
  "$rook_root/scripts/sign-module.sh" "$stage/modules/$id" "$RL_MODULE_SIGNING_KEY"
else
  printf 'package-game-module: %s is unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' "$id" >&2
fi

archive="$out/$id-$version.tar.gz"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$stage/modules" -czf "$archive" "$id"
cp "$archive" "$game_root/registries/$id/packages/"
rm -rf "$stage"
printf 'package: %s\n' "$archive"
