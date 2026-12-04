# Concept: decompiler port

## Goal

Successor of `C:\Daten\Entwicklung\Ralf\AiNetCodeNavigator` (read-only source for this task). Only the offline assembly export CLI (`AiNetCodeNavigator.AssemblyExport`) and the decompiler code it uses survive. MCP server, Roslyn workspace, index, SQLite and navigation tools are dropped.

## Decisions (user-approved 2026-12-04)

- CLI contract: 1:1 port of the old exporter. Same options, exit codes, dump layout, catalog/manifest schemas, class maps. Renamed only:
  - exe/assembly/namespace `AiNetDecompiler` (`AiNetDecompiler.exe`)
  - ownership marker file `.ainetdecompiler`, content `AiNetDecompiler:1` + LF, no BOM
  - tool name in messages, help, docs, embedded resource names
- Structure: `src/AiNetDecompiler` (single exe, includes extracted decompiler code), `tests/AiNetDecompiler.Tests` (fast), `tests/AiNetDecompiler.IntegrationTests` (runs the exe). No separate Core library.
- Tooling: build/test/smoke scripts, `deploy.ps1`, `release.ps1`, `.github/workflows/release.yml`, all adapted to the single exe.
- Embedded docs kept: `--doc topics`, `--doc guide`; guide embedded from canonical `docs/usage.md`.
- Repo language English. User communication German.
- Agent setup: `CLAUDE.md` -> `AGENTS.md` (map only) -> `.agents/rules/*.mdc`, `docs/` (agent-only, token-efficient). Comments only for non-obvious intent. Automatic commits.

## Source mapping (old -> new)

- `src/AiNetCodeNavigator.AssemblyExport/*` -> `src/AiNetDecompiler/` (CLI, planning, runner, ownership, layout, class maps)
- Transitive closure of `src/AiNetCodeNavigator.Core/Assemblies/*` actually used by the exporter (project exporter, export reference resolver, reference resolver, GAC/framework candidate sources, image reader, required models/common helpers) -> `src/AiNetDecompiler/Decompilation/` (or cohesive subfolders). Drop everything else.
- Tests: `tests/*/Assemblies/{AssemblyFrameworkReferenceTests,AssemblyGacReferenceTests,DumpClassMapsTests,ExportCommandLineTests,ExportDumpOwnershipTests,ExportPlanningTests,ExportRunnerTests}.cs` -> `tests/AiNetDecompiler.Tests`; `AssemblyExportExecutableTests.cs` -> `tests/AiNetDecompiler.IntegrationTests`; needed TestKit helpers inlined; `RepositoryRulesTests` adapted.
- Repo config: `Directory.Build.props` (drop MSBuild-locator refs if unused), `Directory.Packages.props` (only used packages), `global.json`, `.editorconfig`, `.gitattributes`, `.gitignore`, `.runsettings`, `AiNetDecompiler.slnx`.
- Scripts: `build.ps1`, `gate-common.ps1`, `test*.ps1`, `export-assembly-smoke.ps1` -> `smoke.ps1`, `deploy.ps1`, `release.ps1`; workflow `release.yml`.

## Review policy

- Review checkpoints: after P5 (code, tests, docs) and after P6 (tooling).
- Each checkpoint: one independent review subagent (fresh context, gets diff + concept, not the implementer's conclusions), then one fix pass for confirmed findings.
- Loop guard: at most 2 review/fix rounds per checkpoint. Remaining findings after round 2 go to the final report as open issues instead of another round.
- R1 round 2 is a full independent audit (fresh reviewer, focus: clarity of intent, design, coverage), because round 1 found substantial gaps. It also verifies the round-1 fixes.
- Internal 1:1 fidelity is not required (user, 2026-12-04): clear intent and improvements are welcome. Stable: external CLI contract (options, exit codes, stream semantics, dump layout, marker, JSON schemas and diagnostic code values, class map format).
- Namespaces: one per folder, folder = responsibility (CommandLine, Planning, References, Decompilation, Output).

## Non-goals

- No behavior changes or redesign beyond renaming and removing dead code.
- No MCP, Roslyn workspace navigation, index or cache features.
- No non-Windows support.

## Done when

- `scripts/build.ps1` and `scripts/test.ps1` pass; smoke script passes.
- Ported tests cover the same behavior as in the old repo.
- `docs/` describe current state; `AGENTS.md` map is accurate.
- All slices committed.
