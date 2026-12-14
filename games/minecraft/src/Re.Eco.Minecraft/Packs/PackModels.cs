using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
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

/// <summary>One recorded desired-state generation of an instance's pack. The history is ordered by
/// first observation: a new import appends its generation, an apply promotes one, and a rollback
/// moves the active pointer back without dropping later generations.</summary>
internal sealed record PackGenerationEntry(
    string Generation,
    PackProvenance Provenance,
    PackGenerationRecipe Recipe,
    bool Pinned = false);

[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftPackDesiredState
{
    public const string ComponentId = "eco.minecraft/pack-desired-state";
    public const int SchemaVersion = 2;

    public long Revision { get; init; }
    public string? ActiveGeneration { get; init; }
    public string? PreviousGeneration { get; init; }
    public string? PendingGeneration { get; init; }
    public IReadOnlyList<PackGenerationEntry> Generations { get; init; } = [];

    /// <summary>The recorded entry the active pointer names, or null before the first apply.</summary>
    [JsonIgnore]
    public PackGenerationEntry? ActiveEntry => Find(ActiveGeneration);

    /// <summary>The recorded entry the fallback pointer names, or null when none was recorded.</summary>
    [JsonIgnore]
    public PackGenerationEntry? PreviousEntry => Find(PreviousGeneration);

    /// <summary>The recorded entry a pending apply names, or null when no apply is staged.</summary>
    [JsonIgnore]
    public PackGenerationEntry? PendingEntry => Find(PendingGeneration);

    /// <summary>The desired recipe an import resolved before an apply confirms it.</summary>
    [JsonIgnore]
    public PackGenerationRecipe? Pending => PendingEntry?.Recipe;

    /// <summary>The generation an apply confirmed materialized. A launch trusts only this.</summary>
    [JsonIgnore]
    public PackGenerationRecipe? Active => ActiveEntry?.Recipe;

    /// <summary>The active provenance, or the pending one before the first apply. Export and share
    /// projection read the active generation first so a pending import never rewrites identity.</summary>
    [JsonIgnore]
    public PackProvenance Provenance =>
        (ActiveEntry ?? PendingEntry ?? Latest)?.Provenance
        ?? throw new InvalidOperationException(
            "The pack desired state has no recorded generation provenance.");

    /// <summary>The most recently recorded generation entry, or null when history is empty.</summary>
    [JsonIgnore]
    public PackGenerationEntry? Latest =>
        Generations.Count == 0 ? null : Generations[Generations.Count - 1];

    /// <summary>Finds one recorded generation by its stable generation id, or null.</summary>
    public PackGenerationEntry? Find(string? generation) =>
        string.IsNullOrWhiteSpace(generation)
            ? null
            : Generations.FirstOrDefault(entry =>
                string.Equals(entry.Generation, generation, StringComparison.Ordinal));
}

internal sealed record PackGenerationRecipe(
    string Generation,
    IReadOnlyList<PackComponentRoot> ComponentRoots,
    IReadOnlyList<PlannedPackDownload> Downloads,
    IReadOnlyList<PlannedPackOverride> Overrides);

internal sealed record PendingPackRevision(
    MinecraftPackDesiredState State,
    PackGenerationRecipe Recipe);

/// <summary>The stable pack identity the lifecycle and platform payloads use: provider format plus
/// the pack's project identity. It stays the same across versions of one pack.</summary>
internal static class PackGenerationIdentity
{
    public static string PackId(PackProvenance provenance) =>
        $"{provenance.Format.ToLowerInvariant()}:{provenance.ProjectId}";
}

/// <summary>Migrates the pre-generation pack desired state (schema 1: one Provenance plus Pending
/// and Active recipes) into the generation history shape (schema 2). The old active and pending
/// recipes become recorded generations in that order; the old active pointer is preserved, the
/// pending recipe becomes the pending pointer, and no previous generation is invented because the
/// old shape discarded it.</summary>
internal static class PackDesiredStateMigration
{
    private static readonly JsonSerializerOptions LegacyJson = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    internal sealed record LegacyPackDesiredState(
        long Revision,
        string? ActiveGeneration,
        PackProvenance? Provenance,
        PackGenerationRecipe? Pending,
        PackGenerationRecipe? Active);

    public static JsonObject? Migrate(JsonObject legacy)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        var old = JsonSerializer.Deserialize<LegacyPackDesiredState>(
                legacy.ToJsonString(), LegacyJson)
            ?? throw new JsonException("The pack desired state payload is empty.");
        var entries = new List<PackGenerationEntry>(2);
        var provenance = old.Provenance ?? LegacyProvenance(old);
        if (old.Active is { } active)
            entries.Add(new PackGenerationEntry(
                active.Generation,
                provenance,
                active,
                Pinned: false));
        if (old.Pending is { } pending
            && entries.All(entry => !string.Equals(
                entry.Generation, pending.Generation, StringComparison.Ordinal)))
        {
            entries.Add(new PackGenerationEntry(
                pending.Generation,
                provenance,
                pending,
                Pinned: false));
        }

        var activeGeneration = old.Active is { } activeRecipe
            ? activeRecipe.Generation
            : old.ActiveGeneration;
        var migrated = new MinecraftPackDesiredState
        {
            Revision = old.Revision,
            ActiveGeneration = activeGeneration,
            PreviousGeneration = null,
            PendingGeneration = old.Pending?.Generation,
            Generations = entries,
        };
        return JsonSerializer.SerializeToNode(migrated)!.AsObject();
    }

    private static PackProvenance LegacyProvenance(LegacyPackDesiredState old)
    {
        var recipe = old.Pending ?? old.Active;
        return new PackProvenance(
            "mrpack",
            recipe?.Generation ?? old.ActiveGeneration ?? "unknown",
            string.Empty,
            string.Empty,
            null);
    }
}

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
