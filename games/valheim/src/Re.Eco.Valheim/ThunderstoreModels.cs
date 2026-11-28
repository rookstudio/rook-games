namespace Re.Eco.Valheim;

/// <summary>A Thunderstore package identity as returned by search and package endpoints. The
/// human-facing full name is derived, never stored twice.</summary>
public sealed record ThunderstorePackageSummary(
    string Namespace,
    string Name,
    string? Description,
    long DownloadCount,
    DateTimeOffset? LastUpdated,
    bool Deprecated,
    string? IconUrl)
{
    /// <summary>The canonical <c>Namespace-Name</c> full name.</summary>
    public string FullName => $"{Namespace}-{Name}";

    /// <summary>The canonical <c>Namespace/Name</c> lookup key.</summary>
    public string Key => ValheimSteam.Key(Namespace, Name);
}

/// <summary>One page of Thunderstore search results.</summary>
public sealed record ThunderstoreSearchPage(
    IReadOnlyList<ThunderstorePackageSummary> Packages,
    int TotalCount);

/// <summary>One exact Thunderstore package version, including the bytes URL and dependencies.</summary>
public sealed record ThunderstorePackageVersion(
    string Namespace,
    string Name,
    string Version,
    string? Description,
    string DownloadUrl,
    IReadOnlyList<string> Dependencies,
    string? IconUrl)
{
    /// <summary>The canonical <c>Namespace-Name-Version</c> full name.</summary>
    public string FullName => $"{Namespace}-{Name}-{Version}";

    /// <summary>The canonical <c>Namespace/Name</c> lookup key.</summary>
    public string Key => ValheimSteam.Key(Namespace, Name);
}
