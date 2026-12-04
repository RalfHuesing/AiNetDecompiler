# Build and tests

Windows only, .NET 10 (`global.json`: SDK 10.0.203, `latestFeature`), PowerShell 7 for scripts. Run scripts from the repo root.

## Solution layout

`AiNetDecompiler.slnx`; one namespace per folder, test projects mirror the source folders.

| Path | Namespace | Responsibility |
| --- | --- | --- |
| `src/AiNetDecompiler/` | `AiNetDecompiler` | `Program` entry point; exe `AiNetDecompiler.exe`. |
| `src/AiNetDecompiler/CommandLine/` | `.CommandLine` | System.CommandLine parsing, `--help`, `--version`, `--doc`; `ExportCommand` (preflight, dry-run report, exit code mapping; `Program` only wires Ctrl+C). |
| `src/AiNetDecompiler/Planning/` | `.Planning` | Arguments, source discovery, filename patterns, automatic filter, plan models, layout planner. |
| `src/AiNetDecompiler/References/` | `.References` | Assembly identity/fingerprints, reference resolver (depth 128, 4096 nodes), GAC and .NET Framework candidate sources. `AssemblyReferenceClosure` and `AssemblyDiagnostic` are the single closure and diagnostic types (JSON: `code`, `message`, `isError`). |
| `src/AiNetDecompiler/Decompilation/` | `.Decompilation` | `AssemblyDecompiler` (timeout from `--timeout`, default 180 s, injectable `IProjectDecompiler`), ICSharpCode.Decompiler project decompiler (`FaultIsolatingProjectDecompiler` writes code files itself with one isolated attempt per file so a failing file is omitted and reported instead of leaving an error-comment file, decompiles referenced hidden Visual Basic anonymous delegate types explicitly (the decompiler's type filter would yield an empty file), and reports the base class's resource, AssemblyInfo and icon/manifest/config failures), `PortablePdbDebugInfoProvider` (local names from an embedded or id-matching sidecar portable PDB; corrupt or unreadable PDBs are ignored), `HintPathReferenceClassifier` (no `HintPath` for runtime references and references on another root than the child), proven-reference resolver, project exporter and output validation. The decompiler version in manifests is the ICSharpCode.Decompiler assembly version. A failed export carries the decompiler diagnostics (timeout, missing project, native image) into the run log. |
| `src/AiNetDecompiler/Output/` | `.Output` | `DumpOwnership` (marker, reset), `RunLock`, `StagingPublisher` (temporary root, stages, publication), `ExportRunner` (`RunState` / `AssemblyState` enums serialize to the catalog and manifest state strings), `ChildArtifactWriter` (solution, manifest, detail files), catalog, README, type maps (`DumpTypeMaps`). |
| `src/AiNetDecompiler/FileSystem/` | `.FileSystem` | `PathSafety` (containment, reparse points), `OwnedTree` (checked deletion), `TransientIo` (bounded retry of rename/delete on sharing violations). |
| `src/AiNetDecompiler/Diagnostics/` | `.Diagnostics` | `DiagnosticCodes` (code strings written to `diagnostics.json`); `FailurePolicy` (`IsExpected` input/IO failures, `IsRecoverable` per-assembly failures; the only exception filters). |
| `tests/AiNetDecompiler.Tests/` | `.Tests.<Folder>` | Fast tests (categories `Component`, `Unit`). |
| `tests/AiNetDecompiler.IntegrationTests/` | `.IntegrationTests` | Tests against the built exe (category `Integration`); parallelization disabled. |
| `tests/AiNetDecompiler.TestKit/` | `.TestKit` | Shared helpers: `TestTempDirectory`, `SolutionRootLocator`, `AssemblyTestHelper` (Roslyn-emitted C# and Visual Basic probe assemblies). |

`docs/usage.md` is embedded into the exe as resource `AiNetDecompiler.Documentation.usage.md` (`--doc guide`). `--doc topics` lists only `guide`.

Repo-wide settings: `Directory.Build.props` (warnings as errors, analyzers), `Directory.Packages.props` (central package versions), `.editorconfig` (LF, analyzer severities).

## Scripts and gates

All scripts log the full console output to `temp/<name>.log` and append a row to `temp/gate-timing.csv` (`Branch,Role,Start,End,Seconds,Result`).

| Script | Runs | Log | TRX |
| --- | --- | --- | --- |
| `scripts/build.ps1 [-TimeoutMinutes 10] [dotnet args]` | `dotnet build AiNetDecompiler.slnx` | `temp/build.log` | - |
| `scripts/test-fast.ps1 [-Filter <expr>] [-TimeoutMinutes 30]` | `tests/AiNetDecompiler.Tests` | `temp/test-fast.log` | `temp/TestResults/FastTests.trx` |
| `scripts/test-integration.ps1 [-Filter <expr>] [-TimeoutMinutes 30]` | `tests/AiNetDecompiler.IntegrationTests` | `temp/test-integration.log` | `temp/TestResults/IntegrationTests.trx` |
| `scripts/test.ps1 [-Filter <expr>] [-TimeoutMinutes 30]` | whole solution, `-m:1` | `temp/test.log` | `temp/TestResults/*.trx` |
| `scripts/smoke.ps1 [-Configuration Debug\|Release] [-SkipBuild] [-ExporterTimeoutSeconds 120]` | build, export a generated probe DLL, check dump artifacts and dry-run | `temp/smoke.log` | - |

- `deploy.ps1` and `release.ps1` (not gates) are documented in [release.md](release.md).
- Extra arguments pass through to `dotnet`. The test scripts add `--blame-hang --blame-hang-dump-type none --blame-hang-timeout 5m`; a hang fails the gate and lists the active tests in the log.
- A `dotnet` run that exceeds `-TimeoutMinutes` is killed with its process tree and fails the gate.
- A test gate that executed zero tests (for example a filter matching nothing) fails.
- `-Filter` is a `dotnet test --filter` expression, e.g. `-Filter "Category=Unit"`.
- Test projects reference `xunit.v3.core.mtp-off` (not `xunit.v3.core`): the default xunit v3 4.x package uses Microsoft.Testing.Platform v2, which the .NET 10 SDK refuses to run through the VSTest-based `dotnet test` mode the gates use. Assembly-wide parallelization is disabled in the integration tests via `[assembly: Parallelization(Mode = ParallelMode.None)]`.
- `smoke.ps1` uses `temp/smoke-probe` (probe DLLs, recreated every run) and `temp/smoke-dump` (marked dump, replaced every run). It checks the marker, README, catalog, manifest schema 2, type maps, a `complete` dependency-free probe export with no diagnostics, the run log summary and that `--dry-run` leaves the dump unchanged. Each exporter run is killed and the gate fails after `-ExporterTimeoutSeconds`.

## Test categories

- `Unit`: pure rule checks (`RepositoryRulesTests`).
- `Component`: in-process tests of exporter parts with generated assemblies.
- `Integration`: start `src/AiNetDecompiler/bin/<config>/net10.0/AiNetDecompiler.exe` as a process (`--help`, `--version`, `--doc topics|guide` with empty working directory and exit 0, argument and preflight errors with exit 2, export, a failed export with exit 1, a held run lock with exit 1, dry-run including a plan issue with exit 2). Ctrl+C is not tested.

`RepositoryRulesTests` enforces: at most 800 lines per `.cs` file; no empty or non-rethrowing catches, test hooks, `null!`/`default!`, or numbered step comments in `src/`; no mixed line endings; no system temp use in `src/`, `tests/`, `scripts/`.

## Temporary files

Tests, scripts and tooling write only under the gitignored `temp/` (`TestTempDirectory` creates `temp/<prefix><guid>` and deletes it on dispose). Never use the system temp directory. `temp/` is not committed.
