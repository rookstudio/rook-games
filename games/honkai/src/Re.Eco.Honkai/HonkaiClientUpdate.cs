using Re.Product;

namespace Re.Eco.Honkai;

/// <summary>The game-install update capability. The installed version comes from the game's own
/// <c>config.ini</c>, the available version from the HYP branch endpoint (or a durable override),
/// and apply never writes: the Sophon patch transport is the official launcher's job.</summary>
public sealed class HonkaiClientUpdate(
    HonkaiDiscovery discovery,
    HonkaiSettingsStore settings,
    HonkaiVersionSource versions) : IGameUpdate
{
    private const string MandatoryBasis =
        "Mandatory: the official HoYoPlay launcher updates the client before it starts the game, "
        + "and the game's online services refuse a stale client. Rook therefore blocks play until "
        + "the local version matches the supported HYP branch.";

    private readonly HonkaiDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly HonkaiSettingsStore _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly HonkaiVersionSource _versions =
        versions ?? throw new ArgumentNullException(nameof(versions));

    /// <inheritdoc />
    public string GameId => HonkaiIdentity.EcosystemId;

    /// <inheritdoc />
    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Honkai Impact 3rd was not found. Point Rook at the install with: "
                + "rl honkai setup --game-dir \"<install root>\"");
        if (!install.IsSteam && !install.IsUsable)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                "The Honkai Impact 3rd install is incomplete, so its version cannot be compared: "
                + string.Join(" ", install.Problems)
                + " Run: rl game verify --game eco:honkai");
        }

        var document = await _settings.ReadAsync(ct).ConfigureAwait(false);
        var installed = install.Version;
        var available = string.IsNullOrWhiteSpace(document.LatestVersionOverride)
            ? await _versions.LatestAsync(ct).ConfigureAwait(false)
            : document.LatestVersionOverride.Trim();
        var differs = installed is { Length: > 0 }
            && !string.Equals(installed, available, StringComparison.Ordinal);

        var detail = MandatoryBasis;
        if (install.IsSteam)
        {
            detail += " This install belongs to Steam: Rook does not compare Steam's build with "
                + "the HYP global branch and will never write it; the HYP tag is reported for "
                + "information only.";
        }

        if (!string.IsNullOrWhiteSpace(document.LatestVersionOverride))
        {
            detail += " The available version is pinned by the durable latest-version setting "
                + $"('{available}'), so no HYP request was made.";
        }

        var availableNow = !install.IsSteam
            && (installed is not { Length: > 0 } || differs);
        var summary = install.IsSteam
            ? "Honkai Impact 3rd: Steam owns the install"
                + (installed is { Length: > 0 }
                    ? $" (local version {installed}); "
                    : " and no local version is readable; ")
                + $"the supported HYP branch offers {available} but is not compared with Steam."
            : installed is { Length: > 0 }
                ? differs
                    ? $"Honkai Impact 3rd: installed {installed}, the supported HYP branch offers "
                        + $"{available}."
                    : $"Honkai Impact 3rd: client {installed} is current for the supported HYP branch."
                : $"Honkai Impact 3rd: the local version is unreadable; the supported HYP branch "
                    + $"offers {available}.";

        return new GameUpdateCheck(
            GameId,
            instanceId,
            installed,
            available,
            availableNow,
            Mandatory: true,
            summary)
        {
            Source = "hoyoplay",
            Detail = detail,
            ExternalCommand = HonkaiIdentity.ExternalUpdateCommand,
            Changes =
            [
                "The official launcher applies a Sophon chunk patch; Rook never writes game files.",
                "Opening the official launcher (or Steam for a Steam install) is the supported "
                    + "update path.",
            ],
        };
    }

    /// <inheritdoc />
    public async Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Honkai Impact 3rd was not found. Point Rook at the install with: "
                + "rl honkai setup --game-dir \"<install root>\"");

        if (install.IsSteam)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                "Steam owns this Honkai Impact 3rd install, so Rook will not replace its files. "
                + $"Run: {HonkaiIdentity.ExternalUpdateCommand} to open Steam, or use Steam's "
                + "\"Verify integrity of game files\".");
        }

        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Updating the Honkai Impact 3rd install needs explicit confirmation.");
        }

        if (!request.AllowDownload)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.DownloadNotAllowed,
                "A Honkai Impact 3rd client update downloads via the official launcher; pass "
                + "--allow-download.");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.NotOwned,
            "Rook does not implement Honkai Impact 3rd's Sophon patch transport (the asb chunk set "
            + $"alone is about 32 GB), so it never writes the install. Run: "
            + $"{HonkaiIdentity.ExternalUpdateCommand} to let the official HoYoPlay launcher "
            + "update the client.");
    }
}
