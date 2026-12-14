using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>SS14's one game contribution. It deliberately reports no instance model: a server
/// session is transient, and the module's favorites/history are reached through its own commands.
/// The status is a local read only; the account comes from the shared account directory.</summary>
internal sealed class SS14GameStatus(SS14Game game)
    : IGameStatus, IBackupGame, IDiagnostics, IGameVerify
{
    internal const string EcosystemId = "eco:ss14";

    private readonly SS14BackupGame _backups = new(game);
    private readonly SS14DiagnosticGame _diagnostics = new(game);
    private readonly SS14VerifyGame _verify = new(game);

    internal static readonly GameCapabilities DeclaredCapabilities = new()
    {
        ContributesInstances = false,
        UsesAccounts = true,
        HasMods = false,
        ManagesInstall = true,
        CanLaunch = true,
        SupervisesProcess = true,
        ExternalStores = [],
    };

    public string Id => EcosystemId;
    public string DisplayName => "Space Station 14";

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

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default) =>
        _diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default) =>
        _diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public Task<GameVerifyResult> VerifyAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        _verify.VerifyAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        _verify.RepairAsync(request, progress, ct);

    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var engines = status.Engines;
        var selectedServer = status.State.LastServerAddress;
        var steps = new List<ReadinessStep>
        {
            new(
                "Accounts module installed",
                status.AccountsAvailable,
                status.AccountsAvailable ? null : "rl module registry install accounts"),
            new(
                "SS14 account selected",
                status.Account is not null,
                status.Account is not null ? null : "rl ss14 account add --username NAME"),
            new(
                "Robust engine cached",
                engines.Count > 0,
                engines.Count > 0 ? null : "rl ss14 servers"),
            new(
                "Server content cached",
                status.Versions.Count > 0,
                status.Versions.Count > 0 ? null : "rl ss14 servers"),
            new(
                "Server selected",
                !string.IsNullOrWhiteSpace(selectedServer),
                string.IsNullOrWhiteSpace(selectedServer) ? "rl ss14 servers" : null),
        };
        var ready = steps.All(step => step.Done);
        var summary = !status.AccountsAvailable
            ? "The accounts module is missing; SS14 sign-in and server auth are unavailable."
            : status.Account is null
                ? "Sign in to an SS14 account to join authenticated servers."
                : engines.Count == 0
                    ? "Ready to resolve a server; its Robust engine will be installed on request."
                    : string.IsNullOrWhiteSpace(selectedServer)
                        ? "Ready; choose a server from a hub or connect by address."
                        : status.Running
                            ? $"Running as {status.Account.Username}."
                            : $"Ready for {selectedServer} as {status.Account.Username}.";
        var installState = engines.Count > 0
            ? engines.Any(engine => engine.Present)
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.FilesCorrupt
            : LauncherGameInstallState.NotInstalled;
        var detail = engines.Count == 0
            ? null
            : string.Join(", ", engines.Select(engine => engine.Version));
        var presentEngine = engines.FirstOrDefault(engine => engine.Present);
        var evidence = presentEngine is not null
            ? new LauncherGameInstallEvidence(
                "robust-engine",
                presentEngine.Version,
                presentEngine.InstalledAt)
            : null;
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (status.Account is not null)
        {
            facts["account"] = status.Account.Username;
            if (status.AccountHealth is { } health)
            {
                facts["accountHealth"] = health.State;
                facts["accountExpiry"] = health.ExpiryUtc?.ToString("O") ?? string.Empty;
                facts["accountRefreshable"] = health.CanRefresh ? "yes" : "no";
                if (!string.IsNullOrWhiteSpace(health.Next))
                    facts["accountNext"] = health.Next!;
            }
        }
        if (presentEngine is not null)
            facts["engine"] = presentEngine.Version;
        facts["auth"] = !status.AccountsAvailable
            ? "unavailable"
            : status.Account is null ? "anonymous" : "account";
        return new GameStatus(
            EcosystemId,
            DisplayName,
            ready,
            summary,
            steps,
            status.Next)
        {
            Targets =
            [
                new GameTarget(
                    EcosystemId,
                    DisplayName,
                    "servers",
                    "Favorite servers and hubs",
                    GameTargetKind.Global,
                    GameTargetIsolation.GlobalMutation,
                    null,
                    status.State.Favorites.Count + status.State.Hubs.Count,
                    Active: true,
                    Installed: true)
                {
                    Detail = "shared server list; not a game build",
                    Capabilities =
                    [
                        GameTargetCapabilities.Share,
                        GameTargetCapabilities.Backup,
                    ],
                    CheckpointSets = ["state"],
                    Rules = new GameTargetRules(CanSelect: false),
                },
            ],
            SelectedAccountId = status.Account?.Id,
            SelectedIdentity = status.Account is { } account
                ? new LauncherIdentityView(
                    LauncherIdentityKinds.Account, account.Id, account.Username)
                : null,
            NextCommand = SS14Next.TypedCommand(status),
            SelectedSubject = string.IsNullOrWhiteSpace(selectedServer)
                ? null
                : new GameSubjectRef(
                    SS14Kinds.Server,
                    selectedServer,
                    ServerName(status.State, selectedServer)),
            Facts = facts,
            Capabilities = DeclaredCapabilities,
            OwningStore = null,
            Source = GameCardSources.Module,
            Kind = "game",
            InstallState = installState,
            InstallDetail = detail,
            InstallEvidence = evidence,
        };
    }

    private static string? ServerName(SS14StateDocument state, string address)
    {
        var favorite = state.Favorites.FirstOrDefault(item => string.Equals(
            item.Address, address, StringComparison.OrdinalIgnoreCase));
        if (favorite is not null && !string.IsNullOrWhiteSpace(favorite.Name))
            return favorite.Name;
        return state.History.FirstOrDefault(item => string.Equals(
            item.Address, address, StringComparison.OrdinalIgnoreCase))?.Name;
    }

}
