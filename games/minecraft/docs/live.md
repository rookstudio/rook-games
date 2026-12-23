# Live Minecraft journey

Opt-in, non-hermetic proof that shipping paths fetch a real vendor JVM, project it into the instance, assemble the Minecraft command and run it. Outside `gate.sh`; needs network, ~1.2 GiB, X11 display and `xdotool`.

```bash
(cd rook-games/games/minecraft && ./scripts/package-module.sh)
cd rook
./scripts/check-minecraft-live.sh artifacts/rl-publish/rl \
  ../rook-games/games/minecraft/artifacts/modules/minecraft-0.1.0-pre.tar.gz
```

The script creates a throwaway XDG home, installs the supplied package, creates a 1.20.1 instance, runs `minecraft instance install live --demo --allow-sources all`, `minecraft java install 17 --allow-sources all`, then launches the official demo with `--demo --allow-launch`. Demo path needs no Microsoft account and exercises the same game-file/metadata/launch assembly; licensed account is required only for normal install/offline launch, while online launch consumes session material from any provider advertising the generic Minecraft game-session capability. Passing the local package proves this checkout rather than the last published registry release; omitting the second argument installs the signed registry module. The script waits for the real game window, sends `WM_DELETE_WINDOW`, and requires exit code 0.

Observed evidence (2026-12-06): packaged module + published launcher installed package, fetched 1.20.1 files and managed Temurin 17, reached real client window, sent `WM_DELETE_WINDOW`, exited 0. Output included `minecraft live OK: real JVM openjdk version "17.0.21.1" 2026-11-17 LTS; client reached LWJGL and closed with exit 0`; client log contained `Setting user: Player` and `Backend library: LWJGL`, launcher reported exit 0. This proves real metadata, asset, native-projection and launch paths, not only hermetic fakes.

Boundaries: proves real JVM fetch/projection/launch and assembled client command; does not prove Microsoft online session, server join or modded loader launch; not part of `gate.sh`—hermetic fake-client journey remains gate authority.
