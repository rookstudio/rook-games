# Hytale local-test module (unofficial)

This directory is **not** part of the official game catalogue and is not published to the Rook
registry. It exists to launch a locally installed Hytale client without an official account while
developing or testing the client, the module surface or world content.

It is intentionally separate from `games/hytale`:

- the official module keeps the account-only path, official OAuth and game sessions;
- this module owns a distinct subject kind `eco:hytale-offline/instance`;
- it patches the stock client's authentication hosts and runs a loopback HTTPS identity provider;
- it mints ephemeral Ed25519 identity/session tokens, never an official token.

Rook ships no Hytale game files, no client binary, no keys and no mirrors here. Use only files you
are allowed to run, and keep the module out of registry releases.

## What it does

1. Finds the client from the same Hytale instance records as the official module.
2. Copies `HytaleClient` to `HytaleClient.hytale-offline.original` on the first patch.
3. Rewrites the client's `hytale.com` and service-host strings to `127.0.0.1:<port>`
   (default `8443`).
4. Generates a local CA and a loopback TLS certificate under the module data folder.
5. Starts a loopback HTTPS server with JWKS, game-session, grant, exchange and telemetry routes.
6. Starts the stock client with `--auth-mode authenticated`, the local UUID/name and two local
   tokens. Tokens are projected through the platform's secret placeholders.
7. Restores the original client on request.

The client is not patched for official servers. LAN and official services are not supported by this
path.

## Build and install

```bash
bash rook-games/unofficial/hytale-offline/scripts/package-module.sh
mkdir -p ~/.local/share/rook/user-modules
tar -xzf rook-games/unofficial/hytale-offline/artifacts/modules/hytale-offline-0.1.0.tar.gz \
  -C ~/.local/share/rook/user-modules
```

For a development tree, `RL_MODULES` may point at the published `stage/modules` directory instead.

## Commands

```bash
rl hytale status                     # the official install/profile surface
rl hytale-offline status
rl hytale-offline node start
rl hytale-offline node status
rl hytale-offline node stop
rl hytale-offline trust status
rl hytale-offline trust install --yes
rl hytale-offline trust remove --yes
rl hytale-offline patch --accept-client-patch
rl hytale-offline play --allow-launch --accept-client-patch
rl hytale-offline play --profile Player --args "-windowed" --allow-launch --accept-client-patch
rl hytale-offline play --allow-launch --accept-client-patch --agent /path/to/dualauth-agent.jar
rl hytale-offline restore --accept-client-restore
```

The preview (`play` without `--allow-launch`) is read-only and shows the exact client invocation,
including the secret placeholders. `--accept-client-patch` is required before the first start; it is
separate from `--allow-launch` because it changes the executable.

`node start` asks the daemon to host the loopback identity provider, so the node outlives the CLI
that started it. When a node is answering, `play` attaches to it and does not bind a second listener;
without one, `play` keeps the in-process fallback. `node stop` uses the per-run control secret from
the module data root; it never kills a pid and refuses a foreign listener or a rotated secret.
`trust install --yes` adds the local CA to the current user's Root store on Windows or the login
keychain on macOS. Linux launches already set `SSL_CERT_FILE`, so no store change is made there;
`trust remove --yes` removes the entry again. On macOS the patch and restore paths re-apply an
ad-hoc code signature to the client bundle (or executable) after rewriting it.

## Data

Optional settings:

```text
RL_HYTALE_OFFLINE_DATA   certificate and patch data root
RL_HYTALE_OFFLINE_AGENT  compatible server-auth agent JAR
RL_HYTALE_OFFLINE_PORT   loopback HTTPS port, 1024-65535 (default 8443)
```

The client patch marker records the port. Changing the port after patching requires
`hytale-offline restore` first; the module refuses a mismatched marker instead of launching a
client that points at another endpoint. Certificate files are written with user-only permissions
on Unix.

The module writes certificates, its patch flag, the persisted token signing key and node control
files under:

```text
<data>/hytale-offline/
  local-ca.pem
  local-ca.cer
  loopback-server.pfx
  java-truststore.p12
  token-key.json
  node.json
  node.secret
  node.lock
```

On Unix the token key, node secret and node state are owner-only; the node secret is rotated for
every node start.

The original client stays beside the executable. Removing the module does not remove either the
backup or the patch marker; run `hytale-offline restore` first.

## Limitations

- The client build must expose the length-prefixed NativeAOT strings this patcher recognizes.
- The loopback server listens only on `127.0.0.1`; the port is configurable and must be free.
  Requests with a foreign `Host` header and bodies over 2 MiB are rejected.
- Linux is the tested host. Windows and macOS trust installation is implemented with the
  user-level `certutil`/`security` tools, but those paths have not been verified against a live
  native client in this workspace.
- `node start` requires a running daemon. Without one, `play` uses the in-process server, which
  stops when the launch command or launcher exits.
- The node control endpoint is loopback-only and authenticated with a per-run secret. The token
  signing key is persisted in the module data root so a node and the launching CLI mint and verify
  the same tokens; protect that directory like the rest of the user data.
- Singleplayer is still server auth. A compatible DualAuth agent JAR is required for the local
  server JVM; this module never downloads or bundles one. Pass `--agent PATH` or set
  `RL_HYTALE_OFFLINE_AGENT`. Without it the client can reach the menu, but a world join may fail
  its token validation.
- The client requires the two tokens as command-line arguments, so they are visible to local process
  inspection for the lifetime of the launch. They are ephemeral and local-test only.
- The loopback server validates its own minted bearer signatures but has no client authentication;
  any local process that can reach the port can request a test token. Run this module only on a
  machine you trust.
- No guarantee that a future client build keeps the same authentication handshake.
