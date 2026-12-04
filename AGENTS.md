# AiNetDecompiler agent map

Offline Windows CLI `AiNetDecompiler.exe`: decompiles selected managed DLLs/EXEs into searchable C# project trees inside a marked, disposable output dump. Never executes analyzed assemblies.

## Where to look

- [Docs index](docs/README.md): current state, agent-only.
- [Usage guide](docs/usage.md): CLI contract; embedded in the exe as `--doc guide`.
- [Build and tests](docs/development/build-and-tests.md): solution layout, gates, scripts.
- [Deploy and release](docs/development/release.md): `deploy.ps1`, `release.ps1`, release workflow.
- In-progress work: `tasks/<name>/Concept.md` and `tasks/<name>/Roadmap.json`.

## Rules (always apply)

- [Language and scope](.agents/rules/01-language-and-scope.mdc)
- [Documentation](.agents/rules/02-documentation.mdc)
- [Product boundaries](.agents/rules/03-product-boundaries.mdc)
- [Verification](.agents/rules/04-verification.mdc)
- [Git and automatic commits](.agents/rules/05-git.mdc)
- [Dependencies](.agents/rules/06-dependencies.mdc)
- [Code quality](.agents/rules/07-code-quality.mdc)
