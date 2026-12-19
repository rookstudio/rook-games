using System.Globalization;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>The single game contribution for one HoYo title. It carries the status read and the
/// game's install-update, integrity, diagnostic and capture capabilities on one identity, so the
/// platform discovers all of them from the same registration. No method here fetches in a status
/// read.</summary>
public sealed class HoYoGameStatus(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery,
    HoYoClientUpdate update,
    HoYoClientVerify verify,
    IHoYoPlatform platform,
    HoYoDiagnostics diagnostics,
    HoYoCaptureSource captures)
    : IGameStatus, IGameUpdate, IGameVerify, IDiagnostics, ICaptureSource,
        IExternalStoreGame
{
    /// <summary>The provider-owned external identity kind for a Steam app id.</summary>
    internal const string SteamAppKind = "steam-app";

    private readonly HoYoGameDescriptor _game =
        game ?? throw new ArgumentNullException(nameof(game));
    private readonly HoYoDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly HoYoClientUpdate _update =
        update ?? throw new ArgumentNullException(nameof(update));
    private readonly HoYoClientVerify _verify =
        verify ?? throw new ArgumentNullException(nameof(verify));
    private readonly IHoYoPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly HoYoDiagnostics _diagnostics =
        diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly HoYoCaptureSource _captures =
        captures ?? throw new ArgumentNullException(nameof(captures));

    private readonly GameCapabilities _capabilities = new()
    {
        // Play hands the launch to HoYoPlay or Steam; Rook never sees the game process, its exit
        // code or its runtime, so it must not promise supervision.
        CanLaunch = true,
        SupervisesProcess = false,
        RequiresCurrentVersion = true,
        ExternalStores = game.SteamAppId is not null
            ? ["hoyoplay", "steam"]
            : ["hoyoplay"],
    };

    /// <inheritdoc />
    public IReadOnlyList<string> ExternalStores => _capabilities.ExternalStores;

    /// <inheritdoc />
    public string Id => _game.EcosystemId;

    /// <inheritdoc />
    public string DisplayName => _game.DisplayName;

    /// <inheritdoc />
    string IGameUpdate.GameId => _game.EcosystemId;

    /// <inheritdoc />
    bool IGameUpdate.RequiresCurrentVersion => true;

    /// <inheritdoc />
    string IGameVerify.GameId => _game.EcosystemId;

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        var usable = install is { IsUsable: true };
        var steam = install?.IsSteam == true;
        var version = install?.Version;
        var next = NextCommand(result);
        var name = _game.DisplayName;
        var summary =
            install is null
                ? $"{name} was not found; point Rook at the install to enable Play."
                : install.IsSteam && !install.Located
                    ? "Steam owns this install; open Steam to install or update the client."
                    : !usable
                        ? $"The install at '{install.Root}' is incomplete: "
                            + string.Join(" ", install.Problems)
                        : steam
                            ? $"Steam owns the install; local version {version ?? "unknown"}. "
                                + "Rook hands launch and updates to Steam and never compares its "
                                + "build with the HYP branch."
                            : $"{name} {version} is installed; Play checks the mandatory HYP "
                                + "version first.";

        var userData = _game.UserDataRoot(_platform.LocalAppData);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["branch"] = _game.BranchGameId,
            ["branchBiz"] = _game.BranchBiz,
            ["updateCommand"] = _game.UpdateCommand,
            ["steam"] = steam ? "yes" : "no",
            ["side"] = "client",
        };
        if (version is { Length: > 0 })
            facts["version"] = version;
        if (install?.Config?.Channel is { Length: > 0 } channel)
            facts["channel"] = channel;
        if (install?.Config?.SubChannel is { Length: > 0 } subChannel)
            facts["subChannel"] = subChannel;
        if (install?.Config?.Cps is { Length: > 0 } cps)
            facts["cps"] = cps;
        if (result.ExplicitRoot is { Length: > 0 } explicitRoot)
            facts["explicitRoot"] = explicitRoot;
        if (userData is { Length: > 0 })
            facts["userData"] = userData;

        IReadOnlyList<ReadinessStep> steps =
        [
            new("Client located", install is not null,
                install is null ? _game.SetupCommand : null),
            new("Structure valid", usable,
                usable ? null : install is null ? _game.SetupCommand : _game.VerifyCommand),
            new("Version recorded", !string.IsNullOrWhiteSpace(version),
                string.IsNullOrWhiteSpace(version) ? _game.UpdateCommand : null),
            new("Ready to play", usable,
                usable ? null : install is null ? _game.SetupCommand : _game.VerifyCommand),
        ];

        var steamAppId = _game.SteamAppId;
        return new GameStatus(
            _game.EcosystemId,
            name,
            usable,
            summary,
            steps,
            next)
        {
            Capabilities = _capabilities,
            OwningStore = install is null
                ? null
                : install.IsSteam
                    ? "steam"
                    : "hoyoplay",
            Source = GameCardSources.Module,
            Kind = "game",
            ExternalIdentity = steamAppId is null
                ? null
                : new GameExternalIdentity(
                    SteamAppKind,
                    steamAppId.ToString(CultureInfo.InvariantCulture)),
            InstallState = install is null
                ? LauncherGameInstallState.NotInstalled
                : install.IsSteam
                    ? usable
                        ? LauncherGameInstallState.Installed
                        : LauncherGameInstallState.Unknown
                    : usable
                        ? LauncherGameInstallState.Installed
                        : LauncherGameInstallState.FilesCorrupt,
            InstallDetail = install?.Root is { Length: > 0 } root
                ? version is { Length: > 0 } ? $"{root} · {version}" : root
                : result.SteamRoot is { Length: > 0 } steamRoot
                    ? $"Steam · {steamRoot}"
                    : null,
            Facts = facts,
        };
    }

    /// <inheritdoc />
    async Task<GameUpdateCheck> IGameUpdate.CheckAsync(
        string? instanceId,
        CancellationToken ct) =>
        await _update.CheckAsync(instanceId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        _update.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.VerifyAsync(
        string? instanceId,
        CancellationToken ct) =>
        _verify.VerifyAsync(instanceId, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        _verify.RepairAsync(request, progress, ct);

    /// <inheritdoc />
    string IDiagnostics.GameId => _game.EcosystemId;

    /// <inheritdoc />
    Task<IReadOnlyList<DiagnosticSource>> IDiagnostics.ListSourcesAsync(
        string instanceId,
        CancellationToken ct) =>
        _diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    Task<DiagnosticReport> IDiagnostics.DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct) =>
        _diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    string ICaptureSource.GameId => _game.EcosystemId;

    /// <inheritdoc />
    Task<IReadOnlyList<CaptureRoot>> ICaptureSource.ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct) =>
        _captures.ListRootsAsync(request, ct);

    private string NextCommand(HoYoDiscoveryResult result)
    {
        var install = result.Install;
        if (install is null)
            return _game.SetupCommand;
        if (install.IsSteam && !install.Located)
            return _game.UpdateCommand;
        if (!install.IsUsable)
            return _game.VerifyCommand;
        return _game.PlayCommand;
    }
}
