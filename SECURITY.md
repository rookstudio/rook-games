# Security policy

Report vulnerabilities privately through GitHub's private vulnerability reporting rather than a
public issue. Include the module id/version, launcher version, platform and reproduction steps.

Official game modules admitted by the signed official add-on inventory without guest placement run
as trusted in-process startup code; that includes the not-yet-guest-migrated `minecraft`,
`terraria`, `rimworld`, `hytale`, `drg` and `drg-mint` modules. Registry game modules that ship
`sandbox.grants.json` (`sunrise`, `ss14` and the HoYo family) are placed in the Linux x86-64 guest
runtime when its controls and the profile's grant approval are available; on unqualified platforms
(such as Windows and macOS, where guest isolation is not qualified) or missing controls, guest
placement is refused (`sandbox.unavailable`) rather than falling back to in-process loading. Guest
limits (post-dispatch storage budget checks, restricted process syscall allowlist, 2 GiB guest
HTTP streaming cap, unsupported guest contributions and no legacy SQLite state migration) are documented in
[`rook/docs/known-gaps.md`](https://github.com/rookstudio/rook/blob/main/docs/known-gaps.md).
Manifest signatures and digests control admission, and the current signature version 6 descriptor
binds the package contents, but they are not isolation by themselves; there is no per-module hot
unload. The launcher's full trust and isolation model is documented in
[`rook/docs/security.md`](https://github.com/rookstudio/rook/blob/main/docs/security.md) and
[`rook/docs/module-sandbox.md`](https://github.com/rookstudio/rook/blob/main/docs/module-sandbox.md).

Packages built without `RL_MODULE_SIGNING_KEY` are unsigned and accepted under permissive trust,
the default. Do not treat an unsigned game package as an official release artifact.
