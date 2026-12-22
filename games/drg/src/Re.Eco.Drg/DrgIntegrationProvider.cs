using System.Text.Json.Serialization;
using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>One cooked asset edit supplied by a provider as data. The edit id is dispatched by the
/// provider's <c>apply-edit</c> handler; no live callback crosses the contract point.</summary>
public sealed record DrgAssetEdit(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("edit")] string Edit,
    [property: JsonPropertyName("required")] bool Required = false);

/// <summary>The bounded plan a provider describes through the contract point. The runtime file
/// bytes and extra cooked files are obtained separately through <c>export</c>.</summary>
public sealed record DrgIntegrationDescriptor(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("launchArguments")] IReadOnlyList<string> LaunchArguments,
    [property: JsonPropertyName("runtimeFileName")] string? RuntimeFileName,
    [property: JsonPropertyName("runtimeSha256")] string? RuntimeSha256,
    [property: JsonPropertyName("runtimeSize")] long RuntimeSize,
    [property: JsonPropertyName("filesDigest")] string FilesDigest,
    [property: JsonPropertyName("filesCount")] int FilesCount,
    [property: JsonPropertyName("edits")] IReadOnlyList<DrgAssetEdit> Edits)
{
    /// <summary>True when the descriptor declares a runtime file placed under
    /// <c>FSD/Binaries/Win64</c>.</summary>
    [JsonIgnore]
    public bool HasRuntime => !string.IsNullOrEmpty(RuntimeSha256);
}

/// <summary>One operation's view of the provider point. A caller refreshes this once and passes it
/// down, so a status read, preview and apply cannot disagree about which provider was active.</summary>
public sealed record DrgIntegrationSnapshot(
    ExtensionPointStatus Status,
    DrgIntegrationDescriptor? Descriptor,
    string ProviderId,
    string ProviderVersion,
    string CacheKey,
    string? Detail = null)
{
    /// <summary>The valid ready state with no provider contribution.</summary>
    public static DrgIntegrationSnapshot NoProvider { get; } = new(
        ExtensionPointStatus.Ready,
        null,
        string.Empty,
        string.Empty,
        string.Empty);

    /// <summary>True when a provider is usable; false for absence or a refused point.</summary>
    public bool HasProvider => Descriptor is not null;

    /// <summary>The stable refusal for a point that is not ready.</summary>
    public string? Refusal => Detail ?? DrgIntegrationPoint.Refusal(Status);
}

/// <summary>The provider's exported runtime file and cooked files. Paths are absolute and were
/// produced under the consumer-selected target directory.</summary>
public sealed record DrgIntegrationExport(string? RuntimePath, string FilesRoot);

/// <summary>The consumer-side source over the contract point: fresh snapshots plus the bounded
/// export and edit operations. In-process tests can implement it directly; the module binds it to
/// <see cref="IExtensionContractRuntime"/>.</summary>
public interface IDrgIntegrationSource
{
    /// <summary>Resolves the point fresh and builds one operation's snapshot.</summary>
    ValueTask<DrgIntegrationSnapshot> SnapshotAsync(CancellationToken ct = default);

    /// <summary>Invokes the provider's <c>export</c> operation into <paramref name="targetDirectory"/>.</summary>
    ValueTask<DrgIntegrationExport> ExportAsync(
        string targetDirectory,
        CancellationToken ct = default);

    /// <summary>Invokes the provider's <c>apply-edit</c> operation for one asset path.</summary>
    ValueTask ApplyEditAsync(
        string edit,
        string assetPath,
        CancellationToken ct = default);
}

/// <summary>A pending runtime-file write under <c>FSD/Binaries/Win64</c>. <see cref="Source"/> is
/// the verified materialized cache file copied to <see cref="Path"/>.</summary>
internal sealed record DrgRuntimeFilePlan(
    string? Path,
    bool Install,
    bool ReplaceForeign,
    string? Source);

/// <summary>A pending runtime-file removal; a foreign file is left alone.</summary>
internal sealed record DrgRuntimeFileRemoval(string? Path, bool Remove, bool Foreign);
