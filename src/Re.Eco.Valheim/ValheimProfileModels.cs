namespace Re.Eco.Valheim;

/// <summary>One file a package owns inside its profile, relative to the profile root.</summary>
public sealed record ValheimManagedFile(string Path, string Sha256);

/// <summary>One package recorded in a profile. <see cref="Files"/> is the ownership record removal
/// relies on; a changed file is never deleted.</summary>
public sealed record ValheimInstalledPackage(
    string Namespace,
    string Name,
    string Version,
    IReadOnlyList<string> Dependencies,
    bool Enabled,
    IReadOnlyList<ValheimManagedFile> Files)
{
    /// <summary>The canonical <c>Namespace/Name</c> key.</summary>
    public string Key => ValheimSteam.Key(Namespace, Name);

    /// <summary>The canonical <c>Namespace-Name</c> full name.</summary>
    public string FullName => $"{Namespace}-{Name}";

    /// <summary>The canonical <c>Namespace-Name-Version</c> identity.</summary>
    public string FullVersion => $"{Namespace}-{Name}-{Version}";
}

/// <summary>The durable profile document. Only the active profile is linked into the game.</summary>
public sealed record ValheimProfileDocument(IReadOnlyList<ValheimInstalledPackage> Packages)
{
    /// <summary>The schema this build writes.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>The profile's directory name.</summary>
    public string Name { get; init; } = "default";
}

/// <summary>A profile listing row, including whether it is linked into the game right now.</summary>
public sealed record ValheimProfileSummary(
    string Name,
    bool Active,
    int Packages,
    int Enabled,
    string Path);

/// <summary>A profile operation's typed result.</summary>
public sealed record ValheimProfileResult(
    ValheimProfileSummary Profile,
    string? Previous,
    IReadOnlyList<string> Adopted,
    IReadOnlyList<string> Warnings);

/// <summary>The result of enabling or disabling packages.</summary>
public sealed record ValheimToggleResult(
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> DisabledDependents);

/// <summary>The result of removing packages, including files deliberately kept.</summary>
public sealed record ValheimRemoveResult(
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> DisabledDependents,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Warnings);

/// <summary>The default profile name created on first run.</summary>
public static class ValheimProfileNames
{
    /// <summary>The profile every first run starts with.</summary>
    public const string DefaultName = "default";
}
