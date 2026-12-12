using Re.Abi;

namespace Re.Eco.Minecraft.Packs;

internal sealed record InspectedPack(
    string Format,
    string Name,
    string Version,
    string ProjectId,
    IReadOnlyList<PackComponentRoot> ComponentRoots,
    IReadOnlyList<PackDownload> Downloads,
    IReadOnlyList<PackOverride> Overrides,
    IReadOnlyList<string> Conflicts);

internal sealed record PackComponentRoot(string Uid, string Version);

internal sealed record PackDownload(
    string Target,
    IReadOnlyList<Uri> Mirrors,
    IReadOnlyDictionary<string, string> Hashes,
    long ExactSize,
    string? ProviderProjectId = null,
    string? ProviderVersionId = null);

internal sealed record PackOverride(
    string ArchiveEntry,
    string Target,
    IReadOnlyDictionary<string, string> Hashes,
    long ExactSize,
    bool ExistingTarget = false);

internal sealed record PackImportOptions(
    bool AllowUserOwnedOverrides = false,
    bool ReplaceExisting = false);

internal enum PackOverrideCustody
{
    PublisherOwned,
    UserOwned,
}

internal sealed record PlannedPackDownload(
    string Target,
    IReadOnlyList<Uri> Mirrors,
    string Promise,
    long ExactSize,
    // The CurseForge numeric ids the file was resolved from, retained so a CurseForge export can
    // name it by projectID/fileID again. Present only for a CurseForge-sourced download; a Modrinth
    // download has none. Deliberately excluded from the generation hash (see CanonicalPack), so
    // carrying them changes neither an existing generation's identity nor the round-trip tests.
    string? ProviderProjectId = null,
    string? ProviderVersionId = null);

internal sealed record PlannedPackOverride(
    string ArchiveEntry,
    string Target,
    string Promise,
    long ExactSize,
    PackOverrideCustody Custody,
    bool ReplaceExisting);

internal sealed record PackProvenance(
    string Format,
    string ProjectId,
    string Version,
    string Digest,
    // Published with the pack, so an export names the same pack the import read rather than the
    // slug this launcher derived from it. Absent on state written before this was recorded, which
    // is why an export falls back to the project id instead of refusing.
    string? Name = null);

[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftPackDesiredState
{
    public const string ComponentId = "eco.minecraft/pack-desired-state";
    public const int SchemaVersion = 1;

    public long Revision { get; init; }
    public string? ActiveGeneration { get; init; }
    public required PackProvenance Provenance { get; init; }

    /// <summary>The desired generation recipe an import resolved, before an apply confirms it. The
    /// reconciler plans its downloads purely from here, so a re-plan after a successful import names
    /// the same steps rather than re-inspecting the archive.</summary>
    public PackGenerationRecipe? Pending { get; init; }

    /// <summary>The generation an apply confirmed materialized. A launch trusts only this.</summary>
    public PackGenerationRecipe? Active { get; init; }
}

internal sealed record PackGenerationRecipe(
    string Generation,
    IReadOnlyList<PackComponentRoot> ComponentRoots,
    IReadOnlyList<PlannedPackDownload> Downloads,
    IReadOnlyList<PlannedPackOverride> Overrides);

internal sealed record PendingPackRevision(
    MinecraftPackDesiredState State,
    PackGenerationRecipe Recipe);

internal sealed class PackResolutionException : InvalidOperationException
{
    public PackResolutionException(string message) : base(message) { }

    public PackResolutionException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A desired-state refusal raised when confirming a pending pack revision that no longer
/// matches the durable state, before any promotion to active.</summary>
internal sealed class PackActivationException : InvalidOperationException
{
    public PackActivationException(string message) : base(message) { }
}

/// <summary>A refusal raised when an import targets an existing instance whose pinned game or
/// loader differs from what the pack declares. It is raised before any pending revision or
/// override is written, so a mismatched pack leaves the instance and its active generation
/// untouched.</summary>
internal sealed class PackCompatibilityException : InvalidOperationException
{
    public PackCompatibilityException(string message) : base(message) { }
}
