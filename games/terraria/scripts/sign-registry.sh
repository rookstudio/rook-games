#!/usr/bin/env bash
# Sign the isolated Terraria registry. The private key never enters this repository.
set -euo pipefail
cd "$(dirname "$0")/.."
key=${1:-}
[ -n "$key" ] && [ -f "$key" ] && grep -q 'PRIVATE KEY' "$key" || {
  printf 'Usage: %s /secure/terraria-registry-private.pem\n' "$0" >&2
  exit 1
}
./scripts/build-registry.py --dir registries/terraria --name 'Terraria module registry' --key "$key"
