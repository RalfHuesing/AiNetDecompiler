using AiNetDecompiler.References;

namespace AiNetDecompiler.Planning;

internal sealed record FilteredExportReference(AssemblyReferenceEdge Reference, string Rule);
internal sealed record PlannedAssembly(string SourcePath, string ChildPath, AssemblyIdentity Identity,
    bool IsExplicit, AssemblyReferenceClosure Closure, IReadOnlyList<FilteredExportReference> FilteredReferences)
{
    // Original closure edges retain their provenance; decompilation gets one proven path per identity.
    internal IReadOnlyList<AssemblyReferenceEdge> DecompilationReferences { get; init; } = Closure.References;
    internal string ContentHash { get; init; } = "";
    internal string ChildRelativePath { get; init; } = "";
}
internal sealed record ExportPlanIssue(string Input, string? SourcePath, string ChildRelativePath, string Error, bool BlocksAssembly = true);
internal sealed record ExcludedExportAssembly(string SourcePath, string Rule);
internal sealed record ExportPlan(ExportArguments Arguments, string OutputDirectory,
    IReadOnlyList<PlannedAssembly> Assemblies, IReadOnlyList<ExportPlanIssue> Issues)
{
    internal IReadOnlyList<ExcludedExportAssembly> Exclusions { get; init; } = [];
}
