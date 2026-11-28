using Re.Eco.Valheim;

namespace Re.Module.Valheim;

/// <summary>The typed payload of a Play preview or launch.</summary>
public sealed record ValheimPlayView(
    bool Accepted,
    bool Preview,
    string Mode,
    string Action,
    string? Command,
    string? Error,
    string? Next,
    string? Warning,
    ValheimLoaderState Loader);

/// <summary>The typed payload of a loader install or removal.</summary>
public sealed record ValheimLoaderView(
    bool Installed,
    string Detail,
    string? Version,
    int Written,
    int Removed,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Warnings,
    bool AlreadyInstalled);

/// <summary>The typed payload of a Thunderstore search.</summary>
public sealed record ValheimSearchView(
    IReadOnlyList<ThunderstorePackageSummary> Packages,
    int TotalCount);

/// <summary>The typed payload of a mod listing or mutation.</summary>
public sealed record ValheimModsView(IReadOnlyList<ValheimInstalledPackage> Packages)
{
    /// <summary>The install result when the command installed packages.</summary>
    public ValheimModInstallResult? Install { get; init; }

    /// <summary>The removal result when the command removed packages.</summary>
    public ValheimRemoveResult? Remove { get; init; }

    /// <summary>The toggle result when the command enabled or disabled packages.</summary>
    public ValheimToggleResult? Toggle { get; init; }
}

/// <summary>The typed payload of an outdated check or an update.</summary>
public sealed record ValheimUpdatesView(IReadOnlyList<ValheimOutdatedPackage> Packages)
{
    /// <summary>The package keys updated by an update command.</summary>
    public IReadOnlyList<string>? Updated { get; init; }
}

/// <summary>The typed payload of a profile listing.</summary>
public sealed record ValheimProfilesView(
    IReadOnlyList<ValheimProfileSummary> Profiles,
    string? Active);

/// <summary>The typed payload of one profile operation.</summary>
public sealed record ValheimProfileView(
    ValheimProfileSummary Profile,
    string? Previous,
    IReadOnlyList<string> Adopted,
    IReadOnlyList<string> Warnings);
