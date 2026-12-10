# Licensing

`rook-games` is MPL-2.0. Each game directory is an official module for the Rook platform; the
compiled modules and their registries are distributed under MPL-2.0.

Third-party components keep their own licenses; their notices travel with the package. See
[`games/drg/THIRD-PARTY.md`](games/drg/THIRD-PARTY.md) for the bundled DRG work, and the package
provenance for the SS14 runtime dependencies.

Documentation (`docs/`, `README.md`, `*.md`) is CC-BY-4.0.

The full texts are in [`LICENSE`](LICENSE) (MPL-2.0) and
[`LICENSES/CC-BY-4.0.txt`](LICENSES/CC-BY-4.0.txt).

Registry entries carrying `"license": "MPL-2.0"` are source metadata. A published child
`registry.json` is a signed release artifact; it is rebuilt and re-signed by the release process,
not edited by hand.
