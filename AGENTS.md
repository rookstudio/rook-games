# Agent notes

- This repository holds official game modules only. The launcher core must not gain game names,
  game command groups or game-specific branches; add a `games/<id>` directory instead.
- Keep every game self-contained: its ecosystem, startup module, tests, registry source and
  packaging script live under `games/<id>`.
- Public SDK/launcher contracts live in the `rook-core` and `rook` repositories. Do not
  copy host assemblies into game packages; the shared packaging script strips them.
- `gate.sh` is the authority on green for this repository. Do not report a game as working unless
  its build, tests and package/registry generation pass.
- Generated `registry.json` and `packages/` are release artifacts; never commit them.
- Game READMEs describe install, commands, content and limits. The support matrix owns verification
  claims; link it instead of repeating counts or status blocks.
