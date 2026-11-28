using Re.Steam;

namespace Re.Eco.Valheim;

/// <summary>The Steam-backed Valheim installation as the status surface reads it.</summary>
public sealed record ValheimAppState(
    bool Installed,
    string? InstallDirectory,
    string? Executable,
    string Runtime,
    string InstallState,
    string? BuildId,
    DateTimeOffset? UpdatedAt,
    int StateFlags);

/// <summary>A full local snapshot: Steam, the game install, the loader, the active profile and the
/// enabled package count. No network call and no game launch is involved.</summary>
public sealed record ValheimStatus(
    bool SteamFound,
    string? SteamRoot,
    SteamClientState SteamClient,
    SteamSessionState SteamSession,
    SteamOwnershipState SteamOwnership,
    SteamDiscoveryReport? Discovery,
    ValheimAppState App,
    ValheimLoaderState Loader,
    ValheimProfileSummary? ActiveProfile,
    int EnabledMods,
    bool Running,
    string Next)
{
    /// <summary>Update state that local files cannot prove without a network request.</summary>
    public string PendingUpdates { get; init; } =
        "unknown; run rl valheim mods outdated --allow-network";
}
