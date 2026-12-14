#!/usr/bin/env bash
# Static release-custody policy for official games: the tag-triggered release job declares the
# protected production environment, checks the module signing key against the embedded module
# anchor before running the gate, and no other workflow carries the module signing key. The
# GitHub environment itself is repository configuration.
set -euo pipefail

cd "$(dirname "$0")/.."
release=.github/workflows/release.yml
[ -f "$release" ] || {
    printf 'check-release-custody: %s is missing\n' "$release" >&2
    exit 1
}

for needle in \
    "tags: ['games-v*']" \
    'environment: production' \
    'secrets.MODULE_SIGNING_KEY' \
    'openssl pkey -in "$RL_MODULE_SIGNING_KEY" -pubout' \
    '4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca' \
    './gate.sh'; do
    grep -qF -- "$needle" "$release" || {
        printf 'check-release-custody: release.yml does not contain %s\n' "$needle" >&2
        exit 1
    }
done

python3 - "$release" <<'PY'
import sys

path = sys.argv[1]
lines = open(path, encoding="utf-8").read().splitlines()
job = None
environment = None
for index, line in enumerate(lines):
    if line.startswith("  ") and not line.startswith("    ") and line.rstrip().endswith(":"):
        job = line.strip()[:-1]
    if job == "release" and line.strip() == "environment: production":
        environment = index
        break
if environment is None:
    sys.exit("check-release-custody: release job has no production environment")
PY

# The key fingerprint must be derived and compared before the gate can sign any game package.
python3 - "$release" <<'PY'
import sys

text = open(sys.argv[1], encoding="utf-8").read()
fingerprint = "4d441e2f5f99e67aac00bc0c2cc6d7c5573899c7ac80a1c6434cac9a93ee5dca"
check = text.find('module_sha=$(openssl pkey')
compare = text.find(f'[ "$module_sha" = "{fingerprint}" ]')
gate = text.find("./gate.sh")
if check < 0 or compare < 0:
    sys.exit("check-release-custody: release job has no module anchor fingerprint check")
if not (check < compare < gate):
    sys.exit("check-release-custody: module anchor fingerprint check must run before ./gate.sh")
PY

for workflow in .github/workflows/*.yml; do
    [ "$workflow" = "$release" ] && continue
    if grep -qE 'MODULE_SIGNING_KEY|RL_MODULE_SIGNING_KEY|sign-module\.sh' "$workflow"; then
        printf 'check-release-custody: %s signs modules outside release.yml\n' "$workflow" >&2
        exit 1
    fi
done

printf 'release custody OK\n'
