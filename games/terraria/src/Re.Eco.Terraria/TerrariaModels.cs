using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>Whether tModLoader has completed its first-launch bootstrap. The Steam manifest can say
/// installed before tModLoader has downloaded its private runtime or written a log.</summary>
public sealed record TerrariaBootstrapState(bool Known, bool Pending, string Detail)
{
    /// <summary>tModLoader is not installed, so bootstrap cannot be judged.</summary>
    public static TerrariaBootstrapState Unknown(string detail) => new(false, false, detail);
}

/// <summary>One app's Steam state as the product commands report it.</summary>
public sealed record TerrariaApp(
    TerrariaEdition Edition,
    uint AppId,
    string DisplayName,
    bool Installed,
    string? InstallDirectory,
    string? BuildId,
    DateTimeOffset? UpdatedAt,
    string InstallState,
    int StateFlags)
{
    /// <summary>DLC app ids Steam records in this app's <c>InstalledDepots</c>. An empty list means
    /// Steam recorded no <c>dlcappid</c>; it does not prove the app has no DLC.</summary>
    public IReadOnlyList<uint> DlcAppIds { get; init; } = [];
}

/// <summary>The host target a Steam-backed game is read on. tModLoader ships native Linux and
/// Windows builds; the Workshop path is the same, but the Steam client that owns the download
/// differs, so readiness is reported per target rather than as a single global flag.</summary>
public sealed record TerrariaTarget(
    string Runtime,
    string SteamIntegration,
    bool Supported,
    string WorkshopHint);

/// <summary>A local snapshot of the Steam-backed game. No network call is made to produce it.</summary>
public sealed record TerrariaStatus(
    bool SteamFound,
    string? SteamRoot,
    SteamClientState SteamClient,
    SteamSessionState SteamSession,
    SteamOwnershipState SteamOwnership,
    TerrariaApp Vanilla,
    TerrariaApp TModLoader,
    TerrariaLayout Layout,
    IReadOnlyList<TerrariaMod> Mods)
{
    /// <summary>The roots Steam discovery searched and the chosen result. Present even when
    /// Steam is absent, so a missing-client report is actionable.</summary>
    public SteamDiscoveryReport? Discovery { get; init; }

    /// <summary>App manifests that could not be read or safely resolved.</summary>
    public IReadOnlyList<SteamManifestIssue> ManifestIssues { get; init; } = [];

    /// <summary>Malformed or ambiguous mod files that the listing skipped.</summary>
    public IReadOnlyList<TerrariaModIssue> ModIssues { get; init; } = [];

    /// <summary>Workshop items Steam records for tModLoader whose content directory is absent.</summary>
    public IReadOnlyList<TerrariaWorkshopIssue> WorkshopIssues { get; init; } = [];

    /// <summary>First-launch bootstrap evidence for tModLoader.</summary>
    public TerrariaBootstrapState Bootstrap { get; init; } =
        TerrariaBootstrapState.Unknown("tModLoader is not installed.");

    /// <summary>Host target and the Steam/Workshop integration that target uses.</summary>
    public TerrariaTarget Target { get; init; } =
        new("unknown", "unknown", false, "Unknown host target.");

    /// <summary>tModLoader is the default Play target because it is the editable, modded one.</summary>
    public TerrariaEdition PreferredEdition => TModLoader.Installed
        ? TerrariaEdition.TModLoader
        : TerrariaEdition.Vanilla;

    /// <summary>At least one playable app is installed.</summary>
    public bool ReadyToPlay => Vanilla.Installed || TModLoader.Installed;

    /// <summary>tModLoader needs the vanilla app files and a completed bootstrap before the
    /// launcher calls it playable. Steam owns the actual first launch.</summary>
    public bool TModLoaderPlayable =>
        Vanilla.Installed && TModLoader.Installed && !Bootstrap.Pending;

    /// <summary>The exact next command a newcomer should run.</summary>
    public string Next => TerrariaNext.Command(this);
}

/// <summary>One mod file discovered locally or in Steam Workshop content.</summary>
public sealed record TerrariaMod(
    string Name,
    string DisplayName,
    string Version,
    bool Enabled,
    string Source,
    ulong? WorkshopId,
    string Path);

/// <summary>Metadata the public tModLoader catalog exposes for one Workshop item.</summary>
public sealed record TerrariaModInfo(
    ulong WorkshopId,
    string InternalName,
    string DisplayName,
    string Version,
    IReadOnlyList<string> References)
{
    /// <summary>The catalog's published tModLoader/version pairs. Older catalog entries may omit
    /// them; an empty list means compatibility is unknown, not incompatible.</summary>
    public IReadOnlyList<TerrariaCatalogVersion> Versions { get; init; } = [];

    /// <summary>The exact string written to <c>enabled.json</c>.</summary>
    public string EnabledName => InternalName;
}

/// <summary>One published version pair from the tModLoader catalog.</summary>
public sealed record TerrariaCatalogVersion(string ModVersion, string TModLoaderVersion);

/// <summary>A search result plus the cache/source evidence the user needs to judge staleness.</summary>
public sealed record TerrariaCatalogSearch(
    IReadOnlyList<TerrariaModInfo> Mods,
    string Source,
    DateTimeOffset? FetchedAt,
    bool Stale,
    string? InstalledTModLoaderVersion,
    IReadOnlyList<string> Warnings);

/// <summary>Progress for a mod download/scan operation, independent of a terminal or GUI.</summary>
public sealed record TerrariaProgress(string Stage, double Fraction);

/// <summary>One result of a mod enable/disable request, in the same shape every surface reads.</summary>
public sealed record TerrariaModToggle(string Mod, bool Enabled)
{
    /// <summary>The continuation command when the toggle was refused.</summary>
    public string? Next { get; init; }
}

/// <summary>A local .tmod file that was skipped or an identity collision that was observed.</summary>
public sealed record TerrariaModIssue(string File, string Reason);

/// <summary>A Workshop item Steam records for an app but whose content directory is absent. This
/// is local manifest evidence, not a subscription or an entitlement check.</summary>
public sealed record TerrariaWorkshopIssue(
    uint AppId,
    ulong ItemId,
    string? Path,
    string Reason);

/// <summary>The typed payload of a tModLoader mod listing.</summary>
public sealed record TerrariaModsView(IReadOnlyList<TerrariaMod> Mods)
{
    /// <summary>Malformed, oversized or ambiguous mod files that were not enabled.</summary>
    public IReadOnlyList<TerrariaModIssue> Issues { get; init; } = [];
}

/// <summary>The typed payload of a Workshop catalog search.</summary>
public sealed record TerrariaModSearchView(IReadOnlyList<TerrariaModInfo> Mods)
{
    /// <summary>Where the catalog list came from: <c>network</c>, <c>cache</c>, or <c>none</c>.</summary>
    public string Source { get; init; } = "none";

    /// <summary>When the cached list was written, when one was used.</summary>
    public DateTimeOffset? FetchedAt { get; init; }

    /// <summary>Whether a failed refresh served a stale cache.</summary>
    public bool Stale { get; init; }

    /// <summary>The locally detected tModLoader version, if any.</summary>
    public string? InstalledTModLoaderVersion { get; init; }

    /// <summary>Compatibility or fallback warnings that must not be hidden in the GUI.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The result of asking Steam to fetch and enable a set of mods.</summary>
public sealed record TerrariaModInstallResult(
    IReadOnlyList<TerrariaModInfo> Requested,
    IReadOnlyList<TerrariaModInfo> Dependencies,
    IReadOnlyList<string> Enabled,
    IReadOnlyList<string> Warnings,
    SteamCommandResult Steam);

/// <summary>The stable launch-outcome vocabulary shared with JSON and GUI surfaces.</summary>
public static class TerrariaLaunchOutcome
{
    /// <summary>The launcher supervised the process and can report its exit. Terraria never
    /// produces this: Steam owns the process.</summary>
    public const string ManagedExit = "managed-exit";

    /// <summary>Steam accepted the launch request and owns the game process.</summary>
    public const string ExternalHandoff = "external-handoff";

    /// <summary>The request was refused before any game process was handed to Steam.</summary>
    public const string Refused = "refused";
}

/// <summary>The result of an install or launch request. Steam owns the long-running game process,
/// so <see cref="Accepted"/> means the client accepted the request, not that a world loaded.</summary>
public sealed record TerrariaActionResult(
    bool Accepted,
    bool Preview,
    TerrariaEdition Edition,
    string Action,
    string? InstallCommand,
    string? Error,
    SteamCommandResult? Steam)
{
    /// <summary>For Play, <see cref="TerrariaLaunchOutcome.ExternalHandoff"/> once Steam accepted
    /// the request, otherwise <see cref="TerrariaLaunchOutcome.Refused"/>. Null for previews and
    /// install requests. Never a synthetic exit code.</summary>
    public string? LaunchOutcome { get; init; }

    /// <summary>Non-fatal warnings from the launch gate or workflow.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>A result that describes what would happen without starting Steam.</summary>
    public static TerrariaActionResult Describe(
        TerrariaEdition edition,
        string action,
        string installCommand) =>
        new(false, true, edition, action, installCommand, null, null);

    /// <summary>A refusal with an actionable diagnostic.</summary>
    public static TerrariaActionResult Refuse(
        TerrariaEdition edition,
        string action,
        string error,
        string? installCommand = null) =>
        new(false, false, edition, action, installCommand, error, null)
        {
            LaunchOutcome = action == "play" ? TerrariaLaunchOutcome.Refused : null,
        };
}
