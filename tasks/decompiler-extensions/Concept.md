# Concept: decompiler extensions

## Goal

Harden the exporter with findings from a real-world export and add small, approved features.

## Scope (approved 2026-12-04)

- E1 real-export fixes: deterministic partial output, HintPaths relative to the final child, CRLF `.sln`, no tool-install paths/hashes for runtime-provenance references, regression test for per-file content hashes.
- E2 PDB support: read portable and embedded PDBs for original local names. Sidecar `.pdb` next to the assembly is used only when its id matches the assembly's CodeView entry. Classic Windows PDBs are ignored (no extra dependency). No PDB or mismatch: unchanged output, no diagnostic noise.
- E3 type maps: `namespace-map.md` and `symbol-map.md` include all type kinds (class, record, struct, interface, enum, delegate). Line format unchanged.
- E4 `--timeout <seconds>`: optional, per-assembly decompilation timeout, default 180, positive integer; additive CLI change.

- E5 NuGet update: all packages to the latest stable version compatible with `net10.0`. Stay on the .NET 10 line for Microsoft runtime/SDK-aligned packages (no 11.x). Target framework stays `net10.0`. A decompiler package update may change generated source; the final real export reports such drift.

## Non-goals

- Building maps from metadata instead of Roslyn parsing (no current need; partial/nested type mapping risk).
- Classic Windows PDB support.

## Rules

- Confidential inputs: no third-party product names in tracked files or commits (see `.agents/rules/01-language-and-scope.mdc`).
- Review: one independent review round after E2-E4, one fix pass, then close.
