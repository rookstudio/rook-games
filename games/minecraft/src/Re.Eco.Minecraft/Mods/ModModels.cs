using System.Text.Json.Serialization;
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

/// <summary>Immutable publisher metadata needed to plan a governed download. The optional display
/// and project details are carried only when a provider response already contained them; they
/// enrich installed content facts and never participate in download authority or generation
/// identity.</summary>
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
    bool DependencyClosureKnown = true)
{
    /// <summary>The project's display title when the provider's metadata response carried one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>A human-readable version or file display name when distinct from a numeric version.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; init; }

    /// <summary>The project author or owner published with the metadata, when known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Author { get; init; }

    /// <summary>Total project downloads when the provider's metadata response carried them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Downloads { get; init; }

    /// <summary>The project description or summary when the metadata response carried it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    /// <summary>The official HTTPS project page when the provider exposed a canonical one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Uri? ProjectUrl { get; init; }
}

/// <summary>A search hit containing discovery metadata only, with no installability, exact-size,
/// dependency-closure, or download-authority promise. The optional display facts mirror what the
/// provider's search response published and are safe to show alongside an installed match.</summary>
internal sealed record ModSearchHit(
    string Provider,
    string ProjectId,
    string Title,
    string? Summary = null)
{
    /// <summary>The author or owner published by the catalog, when known.</summary>
    public string? Author { get; init; }

    /// <summary>Total project downloads published by the catalog, when known.</summary>
    public long? Downloads { get; init; }

    /// <summary>The official HTTPS project page when the catalog exposed a canonical one.</summary>
    public string? ProjectUrl { get; init; }
}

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

/// <summary>The neutral reason a mod desired-state refusal happened, so a content surface can map
/// it to the platform's conflict kinds without parsing prose.</summary>
internal enum ModConflictKind
{
    Other,
    Missing,
    Incompatible,
    Cycle,
    Duplicate,
}

/// <summary>A desired-state refusal that occurs before any effects are issued. <see cref="Kind"/>
/// and <see cref="InvolvedIds"/> name the provider:project roots and dependencies the refusal is
/// about, so a content plan can attribute the conflict to the selections that caused it.</summary>
internal class ModResolutionException : InvalidOperationException
{
    public ModResolutionException(string message) : this(message, null, ModConflictKind.Other, [])
    {
    }

    public ModResolutionException(string message, Exception inner)
        : this(message, inner, ModConflictKind.Other, [])
    {
    }

    public ModResolutionException(string message, ModConflictKind kind, params string[] involvedIds)
        : this(message, null, kind, involvedIds)
    {
    }

    private ModResolutionException(
        string message,
        Exception? inner,
        ModConflictKind kind,
        IEnumerable<string> involvedIds)
        : base(message, inner)
    {
        Kind = kind;
        InvolvedIds = involvedIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public ModConflictKind Kind { get; }

    public IReadOnlyList<string> InvolvedIds { get; }

    /// <summary>Returns the same refusal with an additional involved id, preserving its kind and
    /// message when a caller learns which requested root pulled in the failing artifact.</summary>
    public ModResolutionException WithInvolved(params string[] ids) =>
        new(Message, InnerException, Kind, InvolvedIds.Concat(ids));
}

/// <summary>Publisher metadata cannot prove a safe, exact artifact plan.</summary>
internal sealed class ModAuthorityException : ModResolutionException
{
    public ModAuthorityException(string message) : base(message) { }

    public ModAuthorityException(string message, ModConflictKind kind, params string[] involvedIds)
        : base(message, kind, involvedIds)
    {
    }
}

/// <summary>A pending revision or generation cannot be activated by this confirmation.</summary>
internal sealed class ModActivationException : InvalidOperationException
{
    public ModActivationException(string message) : base(message) { }
}
