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

- Version source: `<Version>` in `src/AiNetDecompiler/AiNetDecompiler.csproj`. Default target is that version when its tag is free, else patch + 1; `-Version` overrides and must not be lower than the current version. Tag checks fail if `git ls-remote` fails.
- Gates: `build.ps1`, `test.ps1`, `smoke.ps1 -Configuration Release`.
- Default run: clean tree on `-Branch` (not behind origin), gates, push pending commits, bump csproj, commit `chore(release): version X.Y.Z`, push branch and tag `vX.Y.Z`, wait for the workflow when `gh` is authenticated (bounded retry on `gh` errors). Pushes and tags: run only when releasing.
- Failure before the branch push: the script resets to the pre-bump `HEAD` and deletes the local tag. Branch pushed but tag missing: `git tag vX.Y.Z` (if missing), `git push origin vX.Y.Z`. Workflow failed: fix, then release the next patch version (never move a pushed tag).
- `-PackageOnly`: gates, publish, verify the exe reports the csproj version and `--help` exits 0, write `artifacts/AiNetDecompiler-<version>-win-x64.zip` (exe, runtime files, `packaging/README.md` as `README.md`, `LICENSE`). No git changes. `artifacts/` is gitignored.
- `-DryRun`: prints the plan; no gates, file changes, commit, push or tag (it may still `git fetch`).

## `.github/workflows/release.yml`

Trigger: tag `v*`. On `windows-latest` (timeout 60 min): checks the tagged commit is on `origin/main` and the tag equals the csproj version, runs `release.ps1 -PackageOnly`, uploads logs on failure, attaches the zip to a GitHub release. `softprops/action-gh-release` is pinned to a commit SHA; first-party `actions/*` use major tags.
