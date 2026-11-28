using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Java;

namespace Re.Eco.Minecraft.Java;

/// <summary>How the fetched runtime bytes become one confined tree, in this ecosystem's own durable
/// vocabulary rather than ReLib's. A separate enum keeps the persisted generation independent of the
/// metadata engine's type identities: the stored value survives a ReLib enum reorder untouched.</summary>
internal enum ManagedJavaRecipeKind
{
    Files,
    Zip,
    TarGzip,
}

/// <summary>A durable, content-addressed managed Java generation: everything needed to rebuild the
/// exact same governed fetches and neutral tree projection offline, plus the executable a launch
/// points the JVM at. It carries no ReLib type, so it is a stable store schema, and its generation id
/// is a pure function of the artifacts and recipe, so equal descriptions share one identity.</summary>
internal sealed record ManagedJavaGeneration(
    string Provider,
    string RuntimeId,
    int MajorVersion,
    string Generation,
    string GenerationTarget,
    string ExecutableTarget,
    int ExecutableMode,
    ManagedJavaRecipeKind RecipeKind,
    int StripLeadingPathComponents,
    IReadOnlyList<SourceDeclaration> Sources,
    IReadOnlyList<ManagedJavaArtifact> Artifacts)
{
    /// <summary>The confined executable path inside the generation tree, i.e. the executable target
    /// with the generation-target prefix removed. This is exactly the path the tree projection
    /// promises, so a rebuilt projection names the same required executable.</summary>
    public string ExecutablePath => ExecutableTarget.Length > GenerationTarget.Length
        && ExecutableTarget.StartsWith(GenerationTarget + "/", StringComparison.Ordinal)
            ? ExecutableTarget[(GenerationTarget.Length + 1)..]
            : throw new InvalidOperationException(
                "A managed Java executable target must live inside its generation tree.");
}

/// <summary>The one place a generation becomes kernel steps: governed per-artifact fetches followed
/// by the neutral atomic tree projection. Both the network-time planner and an offline re-plan build
/// their steps here, so an interrupted install resumes with byte-identical ids and promises.</summary>
internal static class ManagedJavaSteps
{
    internal const string FetchSchema = "eco.minecraft/java-fetch@1";

    public static IReadOnlyList<PlannedStep> Build(ManagedJavaGeneration generation)
    {
        ArgumentNullException.ThrowIfNull(generation);
        var projection = ManagedJavaProjection.Build(
            generation.GenerationTarget,
            ToRecipeKind(generation.RecipeKind),
            generation.Artifacts,
            generation.StripLeadingPathComponents,
            generation.ExecutablePath,
            generation.ExecutableMode);
        return [.. generation.Artifacts.Select(Fetch), projection];
    }

    internal static ManagedJavaRecipeKind FromRecipeKind(JavaRuntimeTreeRecipeKind kind) => kind switch
    {
        JavaRuntimeTreeRecipeKind.Files => ManagedJavaRecipeKind.Files,
        JavaRuntimeTreeRecipeKind.Zip => ManagedJavaRecipeKind.Zip,
        JavaRuntimeTreeRecipeKind.TarGzip => ManagedJavaRecipeKind.TarGzip,
        _ => throw new InvalidOperationException("The managed Java tree recipe kind is unsupported."),
    };

    internal static JavaRuntimeTreeRecipeKind ToRecipeKind(ManagedJavaRecipeKind kind) => kind switch
    {
        ManagedJavaRecipeKind.Files => JavaRuntimeTreeRecipeKind.Files,
        ManagedJavaRecipeKind.Zip => JavaRuntimeTreeRecipeKind.Zip,
        ManagedJavaRecipeKind.TarGzip => JavaRuntimeTreeRecipeKind.TarGzip,
        _ => throw new InvalidOperationException("The managed Java tree recipe kind is unsupported."),
    };

    private static PlannedStep Fetch(ManagedJavaArtifact artifact) => new(
        new StepEnvelope(
            new StepId(artifact.Target),
            [
                new Effect("net", artifact.Url, Write: false, ExactBytes: artifact.Size),
                new Effect("fs", artifact.Target, Write: true),
            ],
            Reversibility.Compensable,
            Interruptible: true,
            new Payload(FetchSchema, default)),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [artifact.Target] = artifact.Promise,
        });
}

/// <summary>The durable, pending, and active managed Java generations for one Minecraft instance.
/// Pending is prepared over the network at selection time; active is promoted only after a
/// successful apply, exactly as a mod desired-state generation is.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftManagedJavaState
{
    public const string ComponentId = "eco.minecraft/managed-java";
    public const int SchemaVersion = 1;

    public long Revision { get; init; }
    public ManagedJavaGeneration? Pending { get; init; }
    public ManagedJavaGeneration? Active { get; init; }
}

/// <summary>A pending managed Java revision and the exact generation it will materialize.</summary>
internal sealed record PendingManagedJavaRevision(
    MinecraftManagedJavaState State,
    ManagedJavaGeneration Generation);

/// <summary>A pending managed Java revision cannot be activated by this confirmation.</summary>
internal sealed class ManagedJavaActivationException(string message)
    : InvalidOperationException(message);

/// <summary>Resolves a durable managed Java generation for one instance. Isolated behind an interface
/// because that resolution reaches the network (metadata resolve plus runtime describe), while the
/// registry it feeds is a pure durable-state workflow.</summary>
internal interface IManagedJavaResolver
{
    Task<ManagedJavaGeneration> ResolveAsync(
        Instances.MinecraftInstance instance,
        CancellationToken ct = default);
}
