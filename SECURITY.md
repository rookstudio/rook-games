# Security policy

Report vulnerabilities privately through GitHub's private vulnerability reporting rather than a
public issue. Include the module id/version, launcher version, platform and reproduction steps.

Official game modules admitted by the signed official add-on inventory are placed by host policy
(`modules.placement`): grants-bearing modules run in the Linux x86-64 guest runtime when its
controls and the profile's grant approval are available (`sunrise`, `ss14`, the HoYo family,
`rimworld`, `terraria`, `minecraft`, `hytale`, `drg`). Official packages and helper add-ons without
grants stay trusted in-process under current policy, including the official Hytale and SS14
account-provider components carried inside the single signed `hytale` and `ss14` game packages
(`components.json`) and DRG's `drg-codec` component carried inside the single signed `drg` package
(`components.json`). `drg-mint` is a separate optional package and is not a component or
compile-time reference of `drg`. The game account-provider components and DRG's host-trusted
component are refused/skipped under `force-guest`; DRG pak operations then fail closed while the
main guest module still loads, and Hytale/SS14 account sign-in is absent while local play remains.
On platforms without a guest runtime (currently Windows and macOS), granted and ungranted modules
resolve in-process under the non-strict policies while `force-guest` refuses with no in-process
fallback. On Linux, missing controls or missing approval still refuse guest placement
(`sandbox.unavailable` / `sandbox.grant-consent-required`) rather than falling back to in-process
loading. Official and third-party registry modules follow the same grant/no-grant ladder:
ungranted third-party packages run in-process with the full `IModuleConfiguration` API, signed
grants opt them into guest placement, `modules.placement=in-process` disables the guest sandbox
for every admitted module, and an explicit per-module unsandboxed grant overrides guest placement
for a granted package outside `in-process`/`force-guest` (CLI/API/backend/desktop UI). Guest limits
(post-dispatch storage budget checks, restricted process
syscall allowlist, 2 GiB guest HTTP streaming cap, unsupported guest contributions, explicit guest
root settings, DRG guest fixed origins/local-source limits, and clean-slate pre-release state
without migration) are documented in
[`rook/docs/known-gaps.md`](https://github.com/rookstudio/rook/blob/main/docs/known-gaps.md).
Manifest signatures and digests control admission, and the current signature version 6 descriptor
binds the package contents, but they are not isolation by themselves; there is no per-module hot
unload. The launcher's full trust and isolation model is documented in
[`rook/docs/security.md`](https://github.com/rookstudio/rook/blob/main/docs/security.md) and
[`rook/docs/module-sandbox.md`](https://github.com/rookstudio/rook/blob/main/docs/module-sandbox.md).

Packages built without `RL_MODULE_SIGNING_KEY` are unsigned and accepted under permissive trust,
the default. Do not treat an unsigned game package as an official release artifact.
