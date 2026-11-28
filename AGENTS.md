# Agent notes

- This repository holds official game modules only. The launcher core must not gain game names,
  game command groups or game-specific branches; add a `games/<id>` directory instead.
- Keep every game self-contained: its ecosystem, startup module, tests, registry source and
  packaging script live under `games/<id>`.
- Public SDK/launcher contracts live in the `launcher-core` and `launcher` repositories. Do not
  copy host assemblies into game packages; the launcher strips them at install/publish time.
- `gate.sh` is the authority on green for this repository. Do not report a game as working unless
  its build, tests and package/registry generation pass.
- Generated `registry.json` and `packages/` are release artifacts; never commit them.
