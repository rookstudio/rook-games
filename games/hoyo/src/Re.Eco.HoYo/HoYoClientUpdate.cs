using Re.GameKit;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>The game-install update capability for one HoYo game. The installed version comes from
/// the game's own <c>config.ini</c>, the available version from the HYP branch endpoint (or a durable
/// override), and apply never writes: the Sophon patch transport is the official launcher's job.</summary>
public sealed class HoYoClientUpdate(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery,
    HoYoSettingsStore settings,
    HoYoVersionSource versions) : IGameUpdate
{
    private const string MandatoryBasis =
        "Mandatory: the official HoYoPlay launcher updates the client before it starts the game, "
        + "and the game's online services refuse a stale client. Rook therefore blocks play until "
        + "the local version matches the supported HYP branch.";

    private readonly HoYoGameDescriptor _game =
        game ?? throw new ArgumentNullException(nameof(game));
    private readonly HoYoDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly HoYoSettingsStore _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly HoYoVersionSource _versions =
        versions ?? throw new ArgumentNullException(nameof(versions));

    /// <inheritdoc />
    public string GameId => _game.EcosystemId;

    /// <inheritdoc />
    public bool RequiresCurrentVersion => true;

    /// <inheritdoc />
    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                $"{_game.DisplayName} was not found. Point Rook at the install with: "
                + _game.SetupCommand);
        if (!install.IsSteam && !install.IsUsable)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                $"The {_game.DisplayName} install is incomplete, so its version cannot be "
                + "compared: " + string.Join(" ", install.Problems)
                + " Run: " + _game.VerifyCommand);
        }

        var document = await _settings.ReadAsync(ct).ConfigureAwait(false);
        var installed = install.Version;
        var available = string.IsNullOrWhiteSpace(document.LatestVersionOverride)
            ? (await new ArtifactSourceResolver([_versions]).ResolveAsync(null, ct)
                .ConfigureAwait(false)).Version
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
        var name = _game.DisplayName;
        var summary = install.IsSteam
            ? $"{name}: Steam owns the install"
                + (installed is { Length: > 0 }
                    ? $" (local version {installed}); "
                    : " and no local version is readable; ")
                + $"the supported HYP branch offers {available} but is not compared with Steam."
            : installed is { Length: > 0 }
                ? differs
                    ? $"{name}: installed {installed}, the supported HYP branch offers {available}."
                    : $"{name}: client {installed} is current for the supported HYP branch."
                : $"{name}: the local version is unreadable; the supported HYP branch offers "
                    + $"{available}.";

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
            ExternalCommand = _game.UpdateCommand,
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
                $"{_game.DisplayName} was not found. Point Rook at the install with: "
                + _game.SetupCommand);

        if (install.IsSteam)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                $"Steam owns this {_game.DisplayName} install, so Rook will not replace its files. "
                + $"Run: {_game.UpdateCommand} to open Steam, or use Steam's "
                + "\"Verify integrity of game files\".");
        }

        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                $"Updating the {_game.DisplayName} install needs explicit confirmation.");
        }

        if (!request.AllowDownload)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.DownloadNotAllowed,
                $"A {_game.DisplayName} client update downloads via the official launcher; pass "
                + "--allow-download.");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.NotOwned,
            $"Rook does not implement {_game.DisplayName}'s Sophon patch transport (the asb chunk "
            + "set alone is tens of gigabytes), so it never writes the install. Run: "
            + $"{_game.UpdateCommand} to let the official HoYoPlay launcher update the client.");
    }
}
