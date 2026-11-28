namespace Re.Eco.Valheim;

/// <summary>One package identity a request resolved to.</summary>
public sealed record ValheimPackageRef(
    string Namespace,
    string Name,
    string? Version)
{
    /// <summary>The canonical <c>Namespace/Name</c> key.</summary>
    public string Key => ValheimSteam.Key(Namespace, Name);

    /// <summary>The display spelling, including a version when one is known.</summary>
    public string Display => Version is null ? Key : $"{Key}@{Version}";
}

/// <summary>The result of one mod install, including the loader action when the install had to
/// bootstrap BepInEx.</summary>
public sealed record ValheimModInstallResult(
    IReadOnlyList<ValheimPackageRef> Requested,
    IReadOnlyList<ValheimPackageRef> Dependencies,
    IReadOnlyList<string> Installed,
    ValheimLoaderResult? Loader,
    bool LoaderWasPresent,
    IReadOnlyList<string> Warnings);

/// <summary>One package with a newer Thunderstore version.</summary>
public sealed record ValheimOutdatedPackage(
    string Namespace,
    string Name,
    string InstalledVersion,
    string LatestVersion)
{
    /// <summary>The canonical <c>Namespace/Name</c> key.</summary>
    public string Key => ValheimSteam.Key(Namespace, Name);
}

/// <summary>The result of comparing installed packages with Thunderstore.</summary>
public sealed record ValheimOutdatedResult(IReadOnlyList<ValheimOutdatedPackage> Packages);

/// <summary>The result of updating packages.</summary>
public sealed record ValheimUpdateResult(
    IReadOnlyList<ValheimOutdatedPackage> Updated,
    IReadOnlyList<string> Installed,
    IReadOnlyList<string> Warnings);
