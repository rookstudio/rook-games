using System.Text.Json.Serialization;

namespace Re.Eco.SS14;

/// <summary>One platform build published in the Robust manifest.</summary>
public sealed record SS14BuildPlatform
{
    /// <summary>The archive URL.</summary>
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    /// <summary>The SHA-256 of the archive.</summary>
    [JsonPropertyName("sha256")]
    public string? Sha256 { get; init; }

    /// <summary>The Ed25519 signature of the archive, hexadecimal.</summary>
    [JsonPropertyName("sig")]
    public string? Signature { get; init; }
}

/// <summary>One engine version in the Robust manifest. A redirect names the canonical version a
/// requested version was superseded by.</summary>
public sealed record SS14EngineVersion
{
    /// <summary>Whether upstream marked this build insecure; an insecure engine is refused.</summary>
    [JsonPropertyName("insecure")]
    public bool Insecure { get; init; }

    /// <summary>The canonical version this one redirects to.</summary>
    [JsonPropertyName("redirect")]
    public string? Redirect { get; init; }

    /// <summary>Available platform archives by runtime identifier.</summary>
    [JsonPropertyName("platforms")]
    public IReadOnlyDictionary<string, SS14BuildPlatform> Platforms { get; init; } =
        new Dictionary<string, SS14BuildPlatform>(StringComparer.Ordinal);
}

/// <summary>One engine module release in <c>modules.json</c>.</summary>
public sealed record SS14ModuleVersion
{
    /// <summary>Whether upstream marked this build insecure.</summary>
    [JsonPropertyName("insecure")]
    public bool Insecure { get; init; }

    /// <summary>A canonical version redirect.</summary>
    [JsonPropertyName("redirect")]
    public string? Redirect { get; init; }

    /// <summary>Available platform archives by runtime identifier.</summary>
    [JsonPropertyName("platforms")]
    public IReadOnlyDictionary<string, SS14BuildPlatform> Platforms { get; init; } =
        new Dictionary<string, SS14BuildPlatform>(StringComparer.Ordinal);
}

/// <summary>All versions of one engine module.</summary>
public sealed record SS14ModuleReleases
{
    /// <summary>Versions by their version string.</summary>
    [JsonPropertyName("versions")]
    public IReadOnlyDictionary<string, SS14ModuleVersion> Versions { get; init; } =
        new Dictionary<string, SS14ModuleVersion>(StringComparer.Ordinal);
}

/// <summary>The <c>modules.json</c> root.</summary>
public sealed record SS14ModulesManifest
{
    /// <summary>Modules by name.</summary>
    [JsonPropertyName("modules")]
    public IReadOnlyDictionary<string, SS14ModuleReleases> Modules { get; init; } =
        new Dictionary<string, SS14ModuleReleases>(StringComparer.Ordinal);
}

/// <summary>One resolved engine version and the platform archive this host can run.</summary>
public sealed record SS14ResolvedEngine(
    string RequestedVersion,
    string Version,
    SS14BuildPlatform Platform,
    string Rid);

/// <summary>One resolved engine module and its platform archive.</summary>
public sealed record SS14ResolvedModule(
    string Name,
    string RequestedVersion,
    string Version,
    SS14BuildPlatform Platform);

/// <summary>A coarse progress report from an engine or content transfer.</summary>
public sealed record SS14Progress(
    string Stage,
    string Detail,
    long Completed = 0,
    long? Total = null)
{
    /// <summary>The fraction, when the total is known and non-zero.</summary>
    public double? Fraction => Total is > 0 ? (double)Completed / Total.Value : null;
}
