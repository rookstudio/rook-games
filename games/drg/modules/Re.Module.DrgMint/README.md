# DRG Mint integration

Status: optional, separately installed package. Not part of the `drg` game package or its child
registry.
Owner: independent Mint integration package (community-style; reaches DRG only through a public
contract and does not modify DRG sources).
Read next: `../../README.md` for the official DRG module, `THIRD-PARTY-MINT.txt` for the bundled
third-party notice.

`drg-mint` contributes the Mint cooked-asset plan, integration assets and `x3daudio1_7.dll` runtime
file through the public `drg/integration@2` extension point (`describe`, `export`, `apply-edit`;
contract `drg/integration-contract@1`). DRG declares and consumes that point without referring to
Mint in its source, package or registry; the provider is a separate module and can be installed,
updated, signed or removed independently. On-disk asset and export paths are resolved through
`ExtensionOperationScope` when a guest DRG module invokes the provider.

The package declares no `sandbox.grants.json`, so it has no guest capability declaration. A
publisher/third-party installation therefore needs a valid per-module unsandboxed grant under
current host policy; `force-guest` refuses it. The official DRG package works without Mint and
builds ordinary `.pak` mod profiles either way.

## Build and use

```bash
bash games/drg/scripts/package-mint-module.sh
rl module install games/drg/artifacts/modules/drg-mint-0.1.0-pre.tar.gz
```

The separate `drg-mint-0.1.0-pre.tar.gz` archive carries `module.json`, `Re.Module.DrgMint.dll`,
the embedded integration assets/runtime file and its dependencies. It is excluded from the
`drg-0.1.0-pre.tar.gz` archive and from `games/drg/registries/drg/`. Without it, the official
module still builds and installs ordinary `.pak` mod profiles; with it, the same
`rl drg mods apply` path also applies the Mint asset patches, integration assets, runtime file and
launch arguments.

The archive is unsigned unless `RL_MODULE_SIGNING_KEY` is set.
