namespace Re.Eco.Valheim;

/// <summary>One file the loader install wrote, relative to the game directory, with the hash that
/// proves it is still the file this launcher created.</summary>
public sealed record ValheimLoaderFile(string Path, string Sha256);

/// <summary>The durable record of one loader installation.</summary>
public sealed record ValheimLoaderManifest(IReadOnlyList<ValheimLoaderFile> Files)
{
    /// <summary>The manifest schema this build writes.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>The Thunderstore package version installed, when known.</summary>
    public string? Version { get; init; }
}

/// <summary>The local loader state: the preloader, the doorstop configuration and the start
/// script are the three pieces that make the loader able to run.</summary>
public sealed record ValheimLoaderState(
    bool Installed,
    string Detail,
    string? Version,
    int FileCount,
    bool CorePresent,
    bool DoorstopPresent,
    bool ScriptPresent);

/// <summary>The result of installing or removing the loader.</summary>
public sealed record ValheimLoaderResult(
    ValheimLoaderState State,
    int Written,
    int Removed,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Whether the loader was already installed and nothing needed writing.</summary>
    public bool AlreadyInstalled { get; init; }
}

/// <summary>The result of removing the loader, including changed files deliberately kept.</summary>
public sealed record ValheimLoaderRemoval(
    int Deleted,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Warnings);
