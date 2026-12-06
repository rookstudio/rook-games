using Re.Abi;

namespace Re.Eco.Minecraft.Mods;

/// <summary>How one mod relates to another project.</summary>
internal enum ModRelation
{
    Required,
    Optional,
    Conflicts,
}

/// <summary>A provider-neutral relationship published with a mod version.</summary>
internal sealed record ModDependency(string Provider, string ProjectId, ModRelation Relation);

/// <summary>The game profiles for which a published file is valid.</summary>
internal sealed record ModCompatibility(
    IReadOnlyList<string> MinecraftVersions,
    IReadOnlyList<string> Loaders)
{
    public bool Supports(string minecraftVersion, string loader) =>
        MinecraftVersions.Contains(minecraftVersion, StringComparer.Ordinal)
        && Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Immutable publisher metadata needed to plan a governed download.</summary>
internal sealed record ModArtifact(
    string Provider,
    string ProjectId,
    string FileId,
    string Version,
    Uri DownloadUrl,
    Uri ProvenanceUrl,
    IReadOnlyDictionary<string, string> Hashes,
    long ExactSize,
    string FileName,
    ModCompatibility Compatibility,
    IReadOnlyList<ModDependency> Dependencies,
    long Rank = 0,
    bool DependencyClosureKnown = true);

/// <summary>A search hit containing discovery metadata only, with no installability, exact-size,
/// dependency-closure, or download-authority promise.</summary>
internal sealed record ModSearchHit(
    string Provider,
    string ProjectId,
    string Title,
    string? Summary = null);

/// <summary>Metadata access used by the pure desired-state resolver.</summary>
internal interface IModMetadataProvider : IModSearchProvider
{
    /// <summary>Returns published versions in any order. Rank breaks provider-specific precedence.</summary>
    Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
        string projectId,
        CancellationToken ct = default);
}

/// <summary>One user-requested mod root. Dependencies remain lock-owned, never implicit roots.
/// <paramref name="PinnedFileId"/> is the provider's exact version-file id when the person asked for
/// one version rather than the newest; it survives enable/disable so a pinned install stays pinned.</summary>
internal sealed record RequestedModRoot(
    string Provider,
    string ProjectId,
    bool Enabled = true,
    string? PinnedFileId = null);

/// <summary>One exact immutable file pin in a resolved lock.</summary>
internal sealed record ModPin(ModArtifact Artifact, bool Enabled = true);

/// <summary>A deterministic, revisioned lock resolved from requested roots.</summary>
internal sealed record ResolvedModLock(
    long Revision,
    IReadOnlyList<ModPin> Mods,
    ModGenerationRecipe Recipe);

/// <summary>The durable desired, pending, and active state for one Minecraft instance.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftModDesiredState
{
    public const string ComponentId = "eco.minecraft/mod-desired-state";
    public const int SchemaVersion = 1;

    public long Revision { get; init; }
    public IReadOnlyList<RequestedModRoot> Requested { get; init; } = [];
    public ResolvedModLock? Pending { get; init; }
    public ResolvedModLock? Active { get; init; }
}

/// <summary>One complete generation item which an application planner can translate into effects.</summary>
internal sealed record ModGenerationItem(
    string Target,
    Uri DownloadUrl,
    Uri ProvenanceUrl,
    string Promise,
    long ExactSize,
    string Provider,
    string ProjectId,
    string FileId);

/// <summary>A complete immutable directory recipe, never an in-place jar mutation.</summary>
internal sealed record ModGenerationRecipe(
    string Generation,
    IReadOnlyList<ModGenerationItem> Items);

/// <summary>A pending desired-state revision and its exact immutable generation plan.</summary>
internal sealed record PendingModRevision(
    MinecraftModDesiredState State,
    ModGenerationRecipe Recipe)
{
    public ResolvedModLock Lock => State.Pending
        ?? throw new InvalidOperationException("A pending revision must contain a resolved lock.");
}

/// <summary>A desired-state refusal that occurs before any effects are issued.</summary>
internal class ModResolutionException : InvalidOperationException
{
    public ModResolutionException(string message) : base(message) { }

    public ModResolutionException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Publisher metadata cannot prove a safe, exact artifact plan.</summary>
internal sealed class ModAuthorityException : ModResolutionException
{
    public ModAuthorityException(string message) : base(message) { }
}

/// <summary>A pending revision or generation cannot be activated by this confirmation.</summary>
internal sealed class ModActivationException : InvalidOperationException
{
    public ModActivationException(string message) : base(message) { }
}
