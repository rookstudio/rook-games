using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>
/// An optional external integration plan supplied by a separately installed provider. The official
/// module ships no plan of its own; it only applies one when a provider is present.
/// </summary>
public interface IDrgIntegrationProvider
{
    /// <summary>Stable provider identity for diagnostics, conflict reports and the build digest.</summary>
    string Id => GetType().FullName ?? GetType().Name;

    /// <summary>Provider contract/version string; changing the supplied plan should change it.</summary>
    string Version => "1.0.0";

    /// <summary>Cooked asset edits applied to the base game files.</summary>
    IReadOnlyList<DrgAssetEdit> Edits { get; }

    /// <summary>Extra cooked files added after the mod files. Normalized pak paths to bytes.</summary>
    IReadOnlyDictionary<string, byte[]> Files { get; }

    /// <summary>Extra Steam launch arguments supplied by the provider.</summary>
    IReadOnlyList<string> LaunchArguments { get; }

    /// <summary>An optional runtime file placed under <c>FSD/Binaries/Win64</c>.</summary>
    byte[]? RuntimeFile { get; }

    /// <summary>The runtime file name placed under <c>FSD/Binaries/Win64</c>.</summary>
    string RuntimeFileName { get; }

    /// <summary>True when <paramref name="path"/> is byte-identical to this provider's runtime file.</summary>
    bool IsCurrentRuntimeFile(string path);
}

/// <summary>One operation's view of the provider point. A caller reads this once and passes it
/// down, so a status read, preview and apply cannot disagree about which provider was active.</summary>
public sealed record DrgIntegrationSnapshot(
    ExtensionPointStatus Status,
    IDrgIntegrationProvider? Provider,
    string ProviderId,
    string ProviderVersion,
    string CacheKey,
    string? Detail = null)
{
    /// <summary>True when a provider is usable; false for absence or a refused point.</summary>
    public bool HasProvider => Provider is not null;

    /// <summary>The stable refusal for a point that is not ready.</summary>
    public string? Refusal => Detail ?? DrgIntegrationPoint.Refusal(Status);
}

/// <summary>One cooked asset edit supplied by a provider.</summary>
public sealed record DrgAssetEdit(string Path, Action<string> Apply, bool Required = false);

/// <summary>A pending runtime-file write under <c>FSD/Binaries/Win64</c>.</summary>
internal sealed record DrgRuntimeFilePlan(
    string? Path,
    bool Install,
    bool ReplaceForeign,
    byte[] Payload);

/// <summary>A pending runtime-file removal; a foreign file is left alone.</summary>
internal sealed record DrgRuntimeFileRemoval(string? Path, bool Remove, bool Foreign);
