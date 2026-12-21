#!/usr/bin/env bash
# Build one game module, strip host-owned assemblies, and stage its archive and child registry entry.
# Game-local scripts call this with their repository-relative project path; the game name never
# enters the launcher source or this helper.
set -euo pipefail
cd "$(dirname "$0")/.."

rid=${RID:-linux-x64}
portable=false
if [ "${RL_MODULE_PORTABLE:-0}" = 1 ]; then
  portable=true
fi

id=
project=
while [ $# -gt 0 ]; do
  case "$1" in
    --portable)
      portable=true
      shift
      ;;
    --rid)
      [ $# -ge 2 ] || { printf 'package-game-module: --rid needs a value\n' >&2; exit 2; }
      rid=$2
      shift 2
      ;;
    --rid=*)
      rid=${1#*=}
      shift
      ;;
    --*)
      printf 'package-game-module: unknown option %s\n' "$1" >&2
      exit 2
      ;;
    *)
      if [ -z "$id" ]; then
        id=$1
      elif [ -z "$project" ]; then
        project=$1
      else
        printf 'package-game-module: unexpected argument %s\n' "$1" >&2
        exit 2
      fi
      shift
      ;;
  esac
done
[ -n "$rid" ] || { printf 'package-game-module: RID cannot be empty\n' >&2; exit 2; }
[ -n "$id" ] && [ -n "$project" ] || {
  printf 'Usage: %s [--portable] [--rid RID] <module-id> <project-path>\n' "$0" >&2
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
registry="$game_root/registries/$id"
entry="$registry/modules/$id.json"
[ -f "$entry" ] || {
  printf 'package-game-module: %s has no registry source entry at %s\n' "$id" "$entry" >&2
  exit 1
}
entry_version=$(jq -r '.version // empty' "$entry")
entry_url=$(jq -r '.package.url // empty' "$entry")
[ "$entry_version" = "$version" ] || {
  printf 'package-game-module: registry %s declares version %s but module.json is %s\n' \
    "$entry" "$entry_version" "$version" >&2
  exit 1
}
expected_archive="$id-$version.tar.gz"
case "$entry_url" in
  *"$expected_archive") ;;
  *)
    printf 'package-game-module: registry %s package url %s does not point at %s\n' \
      "$entry" "$entry_url" "$expected_archive" >&2
    exit 1
    ;;
esac

rm -rf "$out"
mkdir -p "$stage/modules" "$registry/packages"

rook_root=${RookRoot:-$(pwd)/../rook}
[ -x "$rook_root/scripts/check-module-provenance.sh" ] || {
  printf 'package-game-module: provenance helper not found under %s\n' "$rook_root" >&2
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
if [ -f "$module_dir/sandbox.grants.json" ]; then
  packaged_grants="$stage/modules/$id/sandbox.grants.json"
  [ -f "$packaged_grants" ] || {
    printf 'package-game-module: %s declares sandbox.grants.json but it was not copied into the package\n' "$id" >&2
    exit 1
  }
  jq -e 'type == "object" and .schemaVersion == 1' "$packaged_grants" >/dev/null || {
    printf 'package-game-module: %s includes an invalid sandbox.grants.json\n' "$id" >&2
    exit 1
  }
fi
"$rook_root/scripts/check-module-provenance.sh" --strip "$stage"
if [ -n "${RL_MODULE_SIGNING_KEY:-}" ]; then
  "$rook_root/scripts/sign-module.sh" "$stage/modules/$id" "$RL_MODULE_SIGNING_KEY"
else
  printf 'package-game-module: %s is unsigned (set RL_MODULE_SIGNING_KEY to sign)\n' "$id" >&2
fi

archive="$out/$expected_archive"
tar --sort=name --mtime='@0' --owner=0 --group=0 --numeric-owner \
  -C "$stage/modules" -czf "$archive" "$id"
[ -s "$archive" ] || {
  printf 'package-game-module: archive %s is empty\n' "$archive" >&2
  exit 1
}
cp "$archive" "$registry/packages/"
[ -s "$registry/packages/$expected_archive" ] || {
  printf 'package-game-module: copy of %s is missing\n' "$expected_archive" >&2
  exit 1
}
if [ -f "$module_dir/sandbox.grants.json" ]; then
  tar -tzf "$archive" | grep -qx "$id/sandbox.grants.json" || {
    printf 'package-game-module: archive %s is missing %s/sandbox.grants.json\n' \
      "$expected_archive" "$id" >&2
    exit 1
  }
fi
rm -rf "$stage"
printf 'package: %s\n' "$archive"
