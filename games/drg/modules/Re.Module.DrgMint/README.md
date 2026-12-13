# DRG Mint integration

Status: optional, separately installed. Not part of the `drg` game package or child registry.
Owner: Deep Rock Galactic game corner.
Read next: `../../README.md` for the official DRG module, `THIRD-PARTY-MINT.txt` for the bundled
third-party notice.

`drg-mint` contributes the Mint cooked-asset plan, integration assets and `x3daudio1_7.dll` runtime
file to the official DRG module through the `drg/integration@1` extension point. It is deliberately
a separate module: installing it is the user's choice, and the official `drg` module does not
depend on it or mention it.

## Build and install

```bash
bash games/drg/scripts/package-mint-module.sh
rl module install games/drg/artifacts/mint/drg-mint-0.1.0-pre.tar.gz
```

The module orders after `drg` when both are installed. Without it, the official module still
builds and installs ordinary `.pak` mod profiles; with it, the same `rl drg mods apply` path also
applies the Mint asset patches, integration assets, runtime file and launch arguments.

The archive is unsigned unless `RL_MODULE_SIGNING_KEY` is set. It is not added to
`games/drg/registries/drg/`; do not publish it as part of the official game package.
