# Live Minecraft journey

This is the opt-in, non-hermetic proof that the shipping paths fetch a real vendor JVM,
project it into the instance, assemble the Minecraft command and run it. It is deliberately
outside `gate.sh`: it needs network access, about 1.2 GiB, an X11 display and `xdotool`.

## Command

```bash
# Package the module from the checkout under test first.
(cd rook-games/games/minecraft && ./scripts/package-module.sh)

cd rook
./scripts/check-minecraft-live.sh artifacts/rl-publish/rl \
  ../rook-games/games/minecraft/artifacts/modules/minecraft-0.1.0-pre.tar.gz
```

The script creates a throwaway XDG home, installs the supplied module package, creates a 1.20.1
instance, runs `minecraft instance install live --demo --allow-sources all`, then
`minecraft java install 17 --allow-sources all`, and finally launches the official demo with
`--demo --allow-launch`. The demo path needs no Microsoft account and exercises the same game-file,
metadata and launch assembly; a licensed account is required only for a normal install or offline
launch, while an online launch consumes the session material any provider that advertises the
generic Minecraft game session capability supplies. Passing the local package is what proves this
checkout rather than the last published registry release; omitting the second argument installs
the signed registry module. The script waits for the real game window, sends `WM_DELETE_WINDOW`,
and requires the launcher to report exit code 0.

## Observed evidence (2026-12-06)

The script was run against the module packaged from this checkout and the launcher published from
the workspace. It installed the module, fetched the 1.20.1 game files, fetched a managed Temurin 17
runtime, reached the real client window, sent `WM_DELETE_WINDOW`, and required exit code 0:

```text
✓ Done  100%  Finalize reconciliation  3632/3632 files
✓ Done  100%  Finalize reconciliation  3767/3767 files
minecraft live OK: real JVM openjdk version "17.0.21.1" 2026-11-17 LTS;
client reached LWJGL and closed with exit 0
```

The script also asserted the client's own log contained `Setting user: Player` and
`Backend library: LWJGL`, and that the launcher reported exit code 0. That proves the current
module's real metadata, asset, native-projection and launch paths, not only the hermetic fakes.

## Boundaries

- This proves the real JVM fetch/projection/launch path and the assembled client command.
- It does not prove a Microsoft online session, a server join, or a modded loader launch.
- It is not part of `gate.sh`; the hermetic fake-client journey remains the gate's authority.
