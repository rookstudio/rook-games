#!/usr/bin/env bash
# The games gate: compile the whole workspace with warnings as errors, run every unit suite, then
# package every game module and rebuild each child registry. The launcher has its own gate; this
# repository verifies the game side against the public SDK contracts.
#
# `--game <id>` is the scoped form used while one corner is changing: it builds and tests that
# game's projects and packages only that game, then checks the same child-registry invariants.
# The full form is still the release gate.
set -euo pipefail
cd "$(dirname "$0")"

# Shared project references write into sibling repositories. One workspace-wide lock makes a gate
# invocation atomic with respect to another agent's build; a standalone checkout has no peer.
if [ -z "${ROOK_BUILD_LOCK_HELD:-}" ] && [ -x ../rook/workspace/with-build-lock.sh ]; then
    exec ../rook/workspace/with-build-lock.sh "$0" "$@"
fi

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export MSBUILDDISABLENODEREUSE=1

game=""
while [ $# -gt 0 ]; do
  case "$1" in
    --game)
      [ $# -ge 2 ] || { echo "gate.sh: --game needs a game id" >&2; exit 2; }
      game=$2
      shift 2
      ;;
    --help|-h)
      cat <<'EOF'
usage: gate.sh [--game <id>]

Without --game, builds the whole solution, runs every game suite, packages every game and
rebuilds every child registry. With --game, builds and tests that game's projects and packages
only that game.
EOF
      exit 0
      ;;
    *)
      echo "gate.sh: unknown option: $1" >&2
      exit 2
      ;;
  esac
done

echo "» release custody"
./scripts/check-release-custody.sh

check_registry_builder() {
  # The publisher and the release registry must sign the same canonical bytes. The workspace
  # keeps one builder; compare it when the sibling registry checkout is present.
  if [ -f ../rook-registry/scripts/build-registry.py ] && \
     ! cmp -s scripts/build-registry.py ../rook-registry/scripts/build-registry.py; then
    echo "registry builder differs from ../rook-registry/scripts/build-registry.py" >&2
    exit 1
  fi
}

check_registries() {
  local pattern=$1
  local registry
  for registry in $pattern; do
    test -f "$registry/registry.json" || {
      echo "missing registry: $registry/registry.json" >&2
      exit 1
    }
    test -d "$registry/packages" || {
      echo "missing packages: $registry/packages" >&2
      exit 1
    }
  done
}

if [ -n "$game" ]; then
  test -d "games/$game" || { echo "unknown game: $game" >&2; exit 1; }
  mapfile -t test_projects < <(find "games/$game/tests" -name '*.csproj' -print | sort)
  test "${#test_projects[@]}" -gt 0 || {
    echo "game '$game' has no test project under games/$game/tests" >&2
    exit 1
  }

  echo "» scoped gate: $game (${#test_projects[@]} test project(s))"
  for test_project in "${test_projects[@]}"; do
    echo "» test: $test_project"
    dotnet test "$test_project" --configuration Release --nologo -m:1
  done
  bash scripts/package-all.sh "$game"
  check_registries "games/$game/registries/*/"
  check_registry_builder
  echo "GAMES GATE GREEN ($game)"
  exit 0
fi

dotnet build rook-games.slnx --configuration Release --nologo
dotnet test rook-games.slnx --configuration Release --no-build --nologo -m:1

bash scripts/package-all.sh

check_registries "games/*/registries/*/"
check_registry_builder

echo "GAMES GATE GREEN"
