using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Java;

namespace Re.Eco.Minecraft.Java;

/// <summary>Pure, governed description of a managed Java generation.</summary>
internal sealed record ManagedJavaPlan(
    string Provider,
    string RuntimeId,
    int MajorVersion,
    string Generation,
    string GenerationTarget,
    string ExecutableTarget,
    int ExecutableMode,
    JavaRuntimeTreeRecipeKind RecipeKind,
    int StripLeadingPathComponents,
    IReadOnlyList<SourceDeclaration> Sources,
    IReadOnlyList<ManagedJavaArtifact> Artifacts,
    IReadOnlyList<PlannedStep> Steps)
{
    /// <summary>The durable generation this plan describes, in the ecosystem's own persisted
    /// vocabulary. It drops the ReLib-typed recipe kind and the derived steps, keeping exactly what
    /// an offline re-plan needs to rebuild byte-identical steps through
    /// <see cref="ManagedJavaSteps.Build"/>.</summary>
    public ManagedJavaGeneration ToGeneration() => new(
        Provider,
        RuntimeId,
        MajorVersion,
        Generation,
        GenerationTarget,
        ExecutableTarget,
        ExecutableMode,
        ManagedJavaSteps.FromRecipeKind(RecipeKind),
        StripLeadingPathComponents,
        Sources,
        Artifacts);
}

/// <summary>One exactly bounded and publisher-verified runtime artifact.</summary>
internal sealed record ManagedJavaArtifact(
    string Url,
    string SourcePrefix,
    string Target,
    string RelativePath,
    string Promise,
    long Size,
    bool Executable,
    int? UnixMode);
