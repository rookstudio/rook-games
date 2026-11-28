#!/usr/bin/env bash
# Sign one game's child registry. The private key never enters this repository.
set -euo pipefail
id=${1:-}
key=${2:-}
[ -n "$id" ] && [ -n "$key" ] && [ -f "$key" ] && grep -q 'PRIVATE KEY' "$key" || {
  printf 'Usage: %s <game-id> /secure/registry-private.pem\n' "$0" >&2
  exit 1
}
cd "$(dirname "$0")/.."
source="games/$id/registries/$id/source.json"
[ -f "$source" ] || {
  printf 'sign-registry: no source for %s\n' "$id" >&2
  exit 1
}
name=$(jq -r '.displayName // empty' "$source")
[ -n "$name" ] || name="$id"
python3 scripts/build-registry.py \
  --dir "games/$id/registries/$id" \
  --name "$name module registry" \
  --key "$key"
