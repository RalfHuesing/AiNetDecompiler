# AiNetDecompiler

Offline Windows CLI that decompiles selected managed DLLs/EXEs into searchable C# project trees inside a marked, disposable output dump. Analyzed assemblies are never executed. Built for AI agents and humans who need to read .NET code without the sources.

## Usage

```powershell
AiNetDecompiler.exe --output C:\asm-dump --source C:\path\to\Assembly.dll
```

- `AiNetDecompiler.exe --help`: options.
- `AiNetDecompiler.exe --doc guide`: full contract (ownership rule, exit codes, dump layout); same text as [docs/usage.md](docs/usage.md).

## Build and test

Requires Windows, the .NET 10 SDK and PowerShell 7. From the repo root:

```powershell
pwsh -File ./scripts/build.ps1
pwsh -File ./scripts/test.ps1
pwsh -File ./scripts/deploy.ps1   # publishes to ./deploy
```

Gates, logs, test categories and the release process: [docs/development/build-and-tests.md](docs/development/build-and-tests.md), [docs/development/release.md](docs/development/release.md). Agent entry point: [AGENTS.md](AGENTS.md).

## License

[MIT](LICENSE)
