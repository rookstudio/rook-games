using Re.Eco.Valheim;
using Re.Product;

namespace Re.Module.Valheim;

/// <summary>First-run facts read from Steam manifests, the loader manifest and profile documents.
/// The report never fetches metadata and never launches the game.</summary>
internal sealed class ValheimGameStatus(ValheimGame game) : IGameStatus, IBackupGame
{
    internal const string EcosystemId = "eco:valheim";

    private readonly ValheimBackupGame _backups = new(game.Layout);

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Valheim";

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
        _backups.DescribeBackupAsync(ct);

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        _backups.RestoreAsync(context, ct);

    /// <summary>Valheim has mods through BepInEx, manages its own launch, and contributes neither
    /// platform instances nor account bindings.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        HasMods = true,
        ManagesInstall = false,
        ManagesLaunch = true,
        ContributesInstances = false,
        UsesAccounts = false,
    };

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var app = status.App;
        var loader = status.Loader;
        var profile = status.ActiveProfile;
        var steps = new List<ReadinessStep>
        {
            new("Steam detected", status.SteamFound, null),
            new("Valheim installed", app.Installed,
                app.Installed ? null : "rl valheim status"),
            new("BepInEx loader installed", loader.Installed,
                loader.Installed
                    ? null
                    : "rl valheim loader install --allow-network --allow-write"),
            new("Profile active", profile is not null,
                profile is not null ? null : "rl valheim profiles use default --yes"),
        };
        var ready = app.Installed && loader.Installed;
        var summary = !status.SteamFound
            ? "Steam was not found; Valheim is installed and launched through Steam. "
                + (status.Discovery?.Detail ?? string.Empty)
            : !app.Installed
                ? "Steam found; Valheim is not installed"
                : !loader.Installed
                    ? "Valheim is installed; BepInEx is not"
                    : profile is null
                        ? "BepInEx is installed; no profile is active"
                        : $"Ready; {status.EnabledMods} package(s) enabled in "
                            + $"'{profile.Name}'"
                            + (status.Running ? " (game running)" : string.Empty);
        var install = InstallState(status);
        // The profile is the subject a launch acts on; it is not a platform instance.
        var launchProfile = profile?.Name ?? ValheimProfileNames.DefaultName;
        return new GameStatus(
            Id, DisplayName, ready, summary, steps, status.Next)
        {
            Capabilities = Capabilities,
            InstallState = install.State,
            InstallDetail = install.Detail,
            InstallEvidence = install.Evidence,
            SelectedSubject = new GameSubjectRef(
                ValheimPlugin.Kind, launchProfile, launchProfile),
        };
    }

    private static (string State, string Detail, LauncherGameInstallEvidence Evidence)
        InstallState(ValheimStatus status)
    {
        var app = status.App;
        if (!status.SteamFound)
            return (LauncherGameInstallState.Unavailable, "Steam", Evidence(app));
        return (app.Installed
                ? LauncherGameInstallState.Installed
                : app.InstallState,
            "Valheim",
            Evidence(app));
    }

    private static LauncherGameInstallEvidence Evidence(ValheimAppState app) =>
        new(
            app.BuildId is not null || app.UpdatedAt is not null || app.StateFlags != 0
                ? "steam-appmanifest"
                : "steam",
            app.BuildId,
            app.UpdatedAt);
}
