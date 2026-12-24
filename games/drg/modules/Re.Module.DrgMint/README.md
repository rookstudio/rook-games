# DRG Mint integration

Status: optional, separately installed package. Not part of the `drg` game package or its child registry.
Owner: independent Mint integration package (community-style; reaches DRG only through a public contract and does not modify DRG sources).
Read next: `../../README.md` for the official DRG module, `THIRD-PARTY-MINT.txt` for the bundled third-party notice.

`drg-mint` contributes the Mint cooked-asset plan, integration assets and `x3daudio1_7.dll` runtime file through public `drg/integration@2` extension point (`describe`, `export`, `apply-edit`; contract `drg/integration-contract@1`). DRG declares/consumes that point without referring to Mint in source, package or registry; provider is a separate module requiring `drg` (its manifest declares a required `after: drg` edge and its registry entry depends on `drg`, so a registry install pulls the base game and the loader skips it without DRG), while staying installable/updatable/signable/removable independently. On-disk asset/export paths resolve through `ExtensionOperationScope` when a guest DRG module invokes the provider.

The package declares no `sandbox.grants.json`, so it has no guest capability declaration. A publisher/third-party install needs a valid per-module unsandboxed grant under current host policy; `force-guest` refuses it. Official DRG works without Mint and builds ordinary `.pak` profiles either way.

```bash
bash games/drg/scripts/package-mint-module.sh
rl module install games/drg/artifacts/modules/drg-mint-0.1.0-pre.tar.gz
```

The separate archive carries `module.json`, `Re.Module.DrgMint.dll`, embedded integration assets/runtime and dependencies; excluded from `drg-0.1.0-pre.tar.gz` and `games/drg/registries/drg/`. With it, the same `rl drg mods apply` path also applies Mint asset patches, integration assets, runtime file and launch arguments. Unsigned unless `RL_MODULE_SIGNING_KEY` is set.
