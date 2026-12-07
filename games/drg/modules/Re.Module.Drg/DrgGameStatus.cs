using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>First-run facts read from Steam manifests, profile documents and the integration pak.
/// The report never fetches metadata and never launches the game.</summary>
internal sealed class DrgGameStatus(DrgGame game, DrgBackupGame backups) : IGameStatus, IBackupGame
{
    internal const string EcosystemId = "eco:drg";

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(backups.Describe());
    }

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        backups.RestoreAsync(context, ct);

    /// <inheritdoc />
    public string DisplayName => DrgSteam.DisplayName;

    /// <summary>Steam owns the install and the process; the external loader owns mod content.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        HasMods = true,
        ExternalStore = "steam",
    };

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var app = status.App;
        var profile = status.ActiveProfile;
        var integration = status.Integration;
        var integrationReady = status.EnabledMods == 0
            ? integration.Kind == DrgIntegrationKind.None
            : integration.IsCurrent;
        var steps = new List<ReadinessStep>
        {
            new("Steam detected", status.SteamFound, null),
            new("Deep Rock Galactic installed", app.Installed,
                app.Installed ? null : "rl drg install --allow-launch"),
            new("Main pak present", app.MainPakPresent,
                app.MainPakPresent ? null : "rl drg status"),
            new("Profile active", profile is { Readable: true },
                profile switch
                {
                    null => "rl drg profiles use default --yes",
                    { Readable: false } => "repair the active profile document",
                    _ => null,
                }),
            new("Mod integration current", integrationReady,
                integrationReady
                    ? null
                    : status.EnabledMods == 0
                        ? "rl drg mods uninstall --yes"
                        : "rl drg mods apply --allow-write"),
        };
        var ready = app.Installed
            && app.MainPakPresent
            && profile is { Readable: true }
            && integrationReady;
        var summary = !status.SteamFound
            ? "Steam was not found; Deep Rock Galactic is installed and launched through Steam."
            : !app.Installed
                ? "Steam found; Deep Rock Galactic is not installed"
                : !app.MainPakPresent
                    ? "Deep Rock Galactic is installed; the main pak is missing"
                    : profile is null
                        ? "No DRG profile is active"
                        : !profile.Readable
                            ? $"The active DRG profile '{profile.Name}' cannot be read"
                            : integration.Kind switch
                        {
                            DrgIntegrationKind.Current =>
                                $"Ready; {status.EnabledMods} mod(s) active in '{profile.Name}'"
                                + (status.Running ? " (game running)" : string.Empty),
                            DrgIntegrationKind.None =>
                                $"Vanilla; '{profile.Name}' has {status.EnabledMods} mod(s) ready"
                                + (status.Running ? " (game running)" : string.Empty),
                            DrgIntegrationKind.Stale when status.EnabledMods == 0 =>
                                "No mods are enabled, but a stale mod pak is still installed; "
                                + "uninstall it for vanilla play",
                            DrgIntegrationKind.Stale =>
                                $"'{profile.Name}' is installed but stale; apply it again",
                            DrgIntegrationKind.Foreign =>
                                "A foreign mods_P.pak is installed",
                            _ => integration.Detail ?? "The mod pak cannot be inspected",
                        };
        var install = InstallState(status);
        return new GameStatus(Id, DisplayName, ready, summary, steps, status.Next)
        {
            Capabilities = Capabilities,
            InstallState = install.State,
            InstallDetail = install.Detail,
            InstallEvidence = install.Evidence,
            SelectedSubject = new GameSubjectRef(
                DrgPlugin.Kind,
                profile?.Name ?? DrgProfiles.DefaultName,
                profile?.Name ?? DrgProfiles.DefaultName),
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["steamAppId"] = DrgSteam.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["profile"] = profile?.Name ?? string.Empty,
                ["enabledMods"] = status.EnabledMods.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                ["integration"] = integration.Kind.ToString(),
                ["integrationProfile"] = integration.Profile ?? string.Empty,
            },
        };
    }

    private static (string State, string Detail, LauncherGameInstallEvidence Evidence)
        InstallState(DrgStatus status)
    {
        var app = status.App;
        if (!status.SteamFound)
            return (LauncherGameInstallState.Unavailable, "Steam", Evidence(app));
        return (app.Installed
                ? LauncherGameInstallState.Installed
                : app.InstallState,
            "Steam appmanifest 548430",
            Evidence(app));
    }

    private static LauncherGameInstallEvidence Evidence(DrgAppState app) =>
        new(
            app.BuildId is not null || app.UpdatedAt is not null || app.StateFlags != 0
                ? "steam-appmanifest"
                : "steam",
            app.BuildId,
            app.UpdatedAt);
}
