# Security policy

Report vulnerabilities privately through GitHub's private vulnerability reporting rather than a
public issue. Include the module id/version, launcher version, platform and reproduction steps.

Game modules are trusted in-process startup code. Manifest signatures and digests control admission,
but they are not a sandbox and there is no per-module hot unload. The launcher's full trust model is
documented in [`rook/docs/security.md`](https://github.com/rookstudio/rook/blob/main/docs/security.md).

Packages built without `RL_MODULE_SIGNING_KEY` are unsigned and accepted under permissive trust,
the default. Do not treat an unsigned game package as an official release artifact.
