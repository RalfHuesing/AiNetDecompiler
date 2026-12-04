# Deploy and release

Scripts share `Invoke-PublishDecompiler` (`scripts/gate-common.ps1`): `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false`. Self-contained, multi-file: no .NET install needed on the target; no single-file/trim because the decompiler and Roslyn load many assemblies.

## `scripts/deploy.ps1`

`[-OutputDir <path>] [-Configuration Release|Debug] [-Clean] [-TimeoutMinutes 10]`

- Publishes to `temp/deploy-staging`, then copies over the target (default `deploy/`, gitignored). Log: `temp/deploy.log`.
- Fails when the deployed `AiNetDecompiler.exe` is running or a target file is locked.
- Drive-root targets are always refused.
- `-Clean` empties the target first. Refused for the repo root, its ancestors, git work trees, any repo path other than `deploy/`, and non-empty folders without `AiNetDecompiler.exe`.

## `scripts/release.ps1`

`[-Branch main] [-Version X.Y.Z] [-PackageOnly] [-DryRun]`

- Version source: `<Version>` in `src/AiNetDecompiler/AiNetDecompiler.csproj`. Default target is that version when its tag is free, else patch + 1; `-Version` overrides.
- Gates: `build.ps1`, `test.ps1`, `smoke.ps1 -Configuration Release`.
- Default run: clean tree on `-Branch`, push pending commits, gates, bump csproj, commit `chore(release): version X.Y.Z`, push branch and tag `vX.Y.Z`, wait for the workflow when `gh` is authenticated. Pushes and tags: run only when releasing.
- `-PackageOnly`: gates, publish, verify the exe reports the csproj version and `--help` exits 0, write `artifacts/AiNetDecompiler-<version>-win-x64.zip` (exe, runtime files, `README.md`, `LICENSE`). No git changes. `artifacts/` is gitignored.
- `-DryRun`: plan only; no gates, file changes, commit, push or tag (it may still `git fetch`).

## `.github/workflows/release.yml`

Trigger: tag `v*`. On `windows-latest`: checks the tag equals the csproj version, runs `release.ps1 -PackageOnly`, uploads logs on failure, attaches the zip to a GitHub release.
