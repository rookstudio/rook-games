# Live Minecraft journey

This is the opt-in, non-hermetic proof that the shipping paths fetch a real vendor JVM,
project it into the instance, assemble the Minecraft command and run it. It is deliberately
outside `gate.sh`: it needs network access, about 900 MiB, an X11 display and `xdotool`.

## Command

```bash
cd rook
./scripts/check-minecraft-live.sh artifacts/rl-publish/rl
```

The script creates a throwaway XDG home, logs in an offline account, creates a 1.20.1
instance, runs `minecraft java install 17 --allow-sources all`, then launches with
`--allow-launch`. It waits for the real game window, sends `WM_DELETE_WINDOW`, and requires
the launcher to report exit code 0.

## Observed evidence (2026-11-27)

```text
Java installed
  Instance:        live
  Mode:            Managed
  Required major:  17
  Applied:         3766

openjdk version "17.0.15" 2025-04-15 LTS
OpenJDK Runtime Environment Microsoft-11369869 (build 17.0.15+6-LTS)

Minecraft window:  Minecraft 1.20.1
Setting user: LiveUser
Backend library: LWJGL version 3.3.1 build 7
Status: Succeeded
Process: completed successfully
Exit code: 0
```

The client still logs the expected offline-auth 401 from Mojang's session service and the
missing `flite` narrator/OpenAL devices on this headless host. Those are environment warnings,
not launch failures: the render thread reached the menu and the window closed cleanly.

## Boundaries

- This proves the real JVM fetch/projection/launch path and the assembled client command.
- It does not prove a Microsoft online session, a server join, or a modded loader launch.
- It is not part of `gate.sh`; the hermetic fake-client journey remains the gate's authority.
