# AiNetDecompiler

Offline Windows CLI that decompiles selected managed DLLs/EXEs into searchable C# project trees inside a marked, disposable output dump. Analyzed assemblies are never executed. No .NET install needed.

```
AiNetDecompiler.exe --output C:\asm-dump --source C:\path\to\Assembly.dll
```

- `AiNetDecompiler.exe --help`: options.
- `AiNetDecompiler.exe --doc topics`: list the embedded documentation topics.
- `AiNetDecompiler.exe --doc guide`: the full offline guide (ownership rule, exit codes, dump layout).

Source and issues: https://github.com/RalfHuesing/AiNetDecompiler

License: see `LICENSE`.
