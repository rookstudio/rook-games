using System.Globalization;
using Re.Eco.Hytale;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Hytale's one game contribution: first-run steps, install evidence and the module-owned
/// instances from a single local read. The same object carries the optional content, save and
/// diagnostic capabilities so the platform sees one identity and one lifecycle.</summary>
internal sealed class HytaleGameStatus(
    HytaleGame game,
    IContentGame? content = null,
    ISaveGame? saves = null,
    IDiagnostics? diagnostics = null,
    HytaleAccounts? accounts = null,
    IContentUpdate? updates = null,
    IGameUpdate? gameUpdate = null,
    IGameVerify? gameVerify = null,
    IGameVersions? gameVersions = null,
    IContentEdit? edits = null,
    ICaptureSource? captures = null)
    : IGameStatus, IExternalStoreGame, IBackupGame, IContentGame, IContentApply,
        IContentDeployment, IContentDeploymentIngest, IContentConflictKindSource, ISaveGame,
        IDiagnostics, IContentUpdate, IGameTargetSwitch, IGameTargetLifecycle, IGameUpdate,
        IGameVerify, IGameVersions, IContentEdit, ICaptureSource
{
    internal const string EcosystemId = "eco:hytale";

    private readonly HytaleMods _mods = new(game);
    private readonly HytaleWorlds _worlds = new(game);
    private readonly HytaleBackupGame _backups = new(game);

    /// <summary>What the module fills: a game-owned instance list, the shared account broker for
    /// official play, local and catalog mods, and a supervised local launch.</summary>
    internal static readonly GameCapabilities DeclaredCapabilities = new()
    {
        ContributesInstances = true,
        UsesAccounts = true,
        HasMods = true,
        ManagesInstall = true,
        CanLaunch = true,
        SupervisesProcess = true,
        ExternalStores = ["hytale"],
    };

    /// <inheritdoc />
    public IReadOnlyList<string> ExternalStores => DeclaredCapabilities.ExternalStores;

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => HytaleContentGame.ConflictKindMap;

    private static readonly string[] TargetCapabilities =
    [
        GameTargetCapabilities.Share,
        GameTargetCapabilities.Content,
        GameTargetCapabilities.Saves,
        GameTargetCapabilities.Launch,
        GameTargetCapabilities.Diagnostics,
        GameTargetCapabilities.Backup,
    ];

    /// <summary>The content capability, implemented on this contribution.</summary>
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        content is null ? Task.FromResult<IReadOnlyList<ContentProfile>>([]) : content.ListProfilesAsync(ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default) =>
        content is null ? Task.FromResult<IReadOnlyList<ContentPackage>>([]) : content.SearchAsync(query, ct);

    /// <inheritdoc />
    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default) =>
        content is null
            ? Task.FromResult(new ContentResolution(false, []))
            : content.ResolveAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default) =>
        game.Deployment.InspectAsync(instanceId, deep, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default) =>
        game.Deployment.PlanAsync(instanceId, method, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default) =>
        game.Deployment.RecoverAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default) =>
        game.Deployment.IngestAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        game.Deployment.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        game.Deployment.PurgeAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default) =>
        content is IContentApply apply
            ? apply.ApplyAsync(request, progress, ct)
            : throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "This Hytale composition has no content apply adapter.");

    /// <inheritdoc />
    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This Hytale composition has no update adapter.")
            : updates.CheckAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This Hytale composition has no update adapter.")
            : updates.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    async Task<GameUpdateCheck> IGameUpdate.CheckAsync(
        string? instanceId,
        CancellationToken ct) =>
        gameUpdate is null
            ? throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                "This Hytale composition has no client update adapter.")
            : await gameUpdate.CheckAsync(instanceId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        gameUpdate is null
            ? throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                "This Hytale composition has no client update adapter.")
            : gameUpdate.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.VerifyAsync(
        string? instanceId,
        CancellationToken ct) =>
        gameVerify is null
            ? throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                "This Hytale composition has no client verify adapter.")
            : gameVerify.VerifyAsync(instanceId, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        gameVerify is null
            ? throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                "This Hytale composition has no client verify adapter.")
            : gameVerify.RepairAsync(request, progress, ct);

    /// <inheritdoc />
    Task<IReadOnlyList<GameVersionInfo>> IGameVersions.ListAsync(
        string? instanceId,
        CancellationToken ct) =>
        gameVersions is null
            ? Task.FromResult<IReadOnlyList<GameVersionInfo>>([])
            : gameVersions.ListAsync(instanceId, ct);

    /// <inheritdoc />
    public ContentEditView Edits => edits?.Edits ?? new ContentEditView();

    /// <inheritdoc />
    public Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request, CancellationToken ct = default) =>
        edits is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Hytale composition has no content edit adapter.")
            : edits.SetEnabledAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request, CancellationToken ct = default) =>
        edits is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Hytale composition has no content edit adapter.")
            : edits.ReorderAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request, CancellationToken ct = default) =>
        edits is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Hytale composition has no content edit adapter.")
            : edits.SortAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request, CancellationToken ct = default) =>
        captures is null
            ? Task.FromResult<IReadOnlyList<CaptureRoot>>([])
            : captures.ListRootsAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
        saves is null ? Task.FromResult<IReadOnlyList<SaveSet>>([]) : saves.ListAsync(ct);

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
        saves is null ? Task.FromResult<SaveSet?>(null) : saves.GetAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default) =>
        diagnostics is null
            ? Task.FromResult<IReadOnlyList<DiagnosticSource>>([])
            : diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default) =>
        diagnostics is null
            ? Task.FromResult(new DiagnosticReport(
                EcosystemId,
                request.InstanceId,
                DateTimeOffset.UtcNow.ToString("O"),
                [],
                ["No Hytale diagnostic adapter is installed."]))
            : diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Hytale";

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
        _backups.DescribeBackupAsync(ct);

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        _backups.RestoreAsync(context, ct);

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        Re.Accounts.Account? account = null;
        if (accounts is not null)
        {
            try
            {
                account = await accounts.SelectedAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Account lookup is display evidence; a broken provider must not hide the game.
            }
        }
        var snapshot = Snapshot(status, account, accounts?.Available == true);
        Re.Accounts.AccountHealth? health = null;
        if (account is not null && accounts is not null)
        {
            try
            {
                health = accounts.Health(account);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Account health is display evidence; a broken broker must not hide the game.
            }
        }
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (health is not null)
        {
            facts["accountHealth"] = health.State;
            if (health.ExpiryUtc is { } expiry)
            {
                facts["accountExpiry"] = expiry.ToString("O", CultureInfo.InvariantCulture);
            }

            facts["accountRefreshable"] = health.CanRefresh ? "true" : "false";
            if (!string.IsNullOrWhiteSpace(health.Next))
                facts["accountNext"] = health.Next;
        }
        var instances = status.Instances
            .Select((instance, order) => Instance(
                instance,
                status,
                account,
                status.SessionFor(instance.Id),
                order))
            .ToArray();
        return new GameStatus(
            EcosystemId,
            DisplayName,
            snapshot.Ready,
            snapshot.Summary,
            snapshot.Steps,
            status.Next)
        {
            Instances = instances,
            Targets = instances.Select(ProjectTarget).ToArray(),
            SelectedInstanceId = status.SelectedInstanceId,
            SelectedAccountId = account?.Id,
            SelectedIdentity = account is not null
                ? new LauncherIdentityView(
                    LauncherIdentityKinds.Account, account.Id, account.Username)
                : status.SelectedProfile is { } profile
                    ? new LauncherIdentityView(
                        LauncherIdentityKinds.Profile, profile.Id, profile.Name)
                    : null,
            NextCommand = HytaleNext.TypedCommand(status),
            Capabilities = DeclaredCapabilities,
            OwningStore = "hytale",
            Source = GameCardSources.Module,
            Kind = ModuleKinds.Game,
            Facts = facts,
            InstallState = status.ClientInstalled
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = InstallDetail(status),
            InstallEvidence = Evidence(status),
        };
    }

    /// <inheritdoc />
    public async Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        var instance = await game.State.SelectInstanceAsync(targetId, ct).ConfigureAwait(false);
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var view = Instance(instance, status, account: null);
        return ProjectTarget(view);
    }

    /// <inheritdoc />
    public async Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = request.Options
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var instance = await game.AddInstanceAsync(
            request.Name.Trim(),
            options.GetValueOrDefault("source"),
            options.GetValueOrDefault("gameDirectory"),
            options.GetValueOrDefault("userData"),
            options.GetValueOrDefault("java"),
            IsTrue(options.GetValueOrDefault("isolated")),
            ct).ConfigureAwait(false);
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        return ProjectTarget(Instance(instance, status, account: null));
    }

    /// <inheritdoc />
    public async Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        if (!await game.RemoveInstanceAsync(targetId, deleteUserData: false, ct)
                .ConfigureAwait(false))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"Hytale instance '{targetId}' does not exist.");
        }
    }

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);

    private static readonly GameTargetRules TargetRules = new(
        CanCreate: true,
        CanDelete: true);

    private GameTarget ProjectTarget(LauncherInstanceView instance)
    {
        var target = GameTargetProjection.FromInstance(
            instance,
            DisplayName,
            TargetCapabilities,
            TargetRules);
        var facts = new Dictionary<string, string>(target.Facts, StringComparer.Ordinal)
        {
            ["launch.kind"] = HytalePlugin.Kind,
        };
        return target with { Facts = facts };
    }

    private LauncherInstanceView Instance(
        HytaleInstance instance,
        HytaleStatus status,
        Re.Accounts.Account? account,
        PlaySession? session = null,
        int order = 0)
    {
        var installed = File.Exists(HytaleLayout.ClientExecutable(instance.GameDirectory));
        var marker = HytaleClientMarker.TryReadFor(instance.GameDirectory);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["branch"] = instance.Branch,
            ["side"] = "client",
            ["build"] = marker?.Build?.ToString(CultureInfo.InvariantCulture)
                ?? instance.Build
                ?? "latest",
            ["source"] = instance.Source,
            ["kind"] = instance.Kind,
            ["mods"] = _mods.Count(instance).ToString(CultureInfo.InvariantCulture),
            ["worlds"] = _worlds.Count(instance).ToString(CultureInfo.InvariantCulture),
            ["java"] = instance.JavaExecutable ?? "not found",
            ["account"] = account?.Username ?? "offline",
        };
        if (marker?.PendingBuild is { } pending)
        {
            facts["updatePending"] = pending.ToString(CultureInfo.InvariantCulture);
        }

        return new LauncherInstanceView(
            instance.Id,
            instance.Name,
            EcosystemId,
            marker?.Version ?? instance.Build ?? instance.Branch,
            string.Equals(instance.Id, status.SelectedInstanceId, StringComparison.Ordinal),
            installed,
            PendingInstall: !installed && Directory.Exists(instance.GameDirectory),
            AccountId: account?.Id ?? status.SelectedProfileId)
        {
            Facts = facts,
            Image = instance.IconPath is { } icon && File.Exists(icon)
                ? new ImageRef(ImageRole.Icon, icon) { FallbackSeed = instance.Id }
                : null,
            Activity = new LauncherInstanceActivity(
                session is not null,
                session?.SessionId,
                session?.StartedAt,
                instance.PlayedSeconds,
                instance.LastPlayed),
            Metadata = new LauncherInstanceMetadata(
                instance.Description,
                order,
                instance.Environment is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(
                        instance.Environment, StringComparer.Ordinal)),
        };
    }

    private static (bool Ready, string Summary, IReadOnlyList<ReadinessStep> Steps) Snapshot(
        HytaleStatus status,
        Re.Accounts.Account? account,
        bool accountsAvailable)
    {
        var instance = status.SelectedInstance;
        var profile = status.SelectedProfile;
        var identity = account?.Username ?? profile?.Name;
        var steps = new List<ReadinessStep>
        {
            new("Hytale client installed", status.ClientInstalled,
                status.ClientInstalled ? null : HytaleNext.Install),
            new("Instance selected", instance is not null,
                instance is not null
                    ? null
                    : status.Instances.Count == 0
                        ? HytaleNext.Setup
                        : "rl hytale instance use NAME"),
            new("Account or offline profile", identity is not null,
                identity is not null
                    ? null
                    : accountsAvailable
                        ? "rl account login hytale (or rl hytale profile create NAME)"
                        : "rl hytale profile create NAME"),
            new("Java 25 available", status.JavaFound,
                status.JavaFound ? null : "rl hytale java install --allow-download"),
        };
        var ready = steps.All(step => step.Done);
        var summary = !status.ClientInstalled
            ? "Hytale was not found; run: rl hytale install --allow-download."
            : instance is null
                ? "Hytale found; register the game tree with rl hytale setup."
                : identity is null
                    ? "Instance ready; sign in or create an offline profile."
                    : !status.JavaFound
                        ? "Instance and identity ready; Java 25 was not found."
                        : status.Running
                            ? $"Running as {identity}."
                            : account is not null
                                ? $"Ready for online play as {identity}."
                                : $"Ready for offline play as {identity}.";
        return (ready, summary, steps);
    }

    private static string? InstallDetail(HytaleStatus status)
    {
        var selected = status.SelectedInstance;
        if (selected is not null)
        {
            return $"{selected.Source}; {selected.Branch}; {selected.Build ?? "latest"}";
        }
        var preferred = status.Discovery.Preferred;
        return preferred is null
            ? null
            : $"{preferred.Kind}; {preferred.Branch}; {preferred.Build ?? "latest"}";
    }

    private static LauncherGameInstallEvidence? Evidence(HytaleStatus status)
    {
        var client = status.ClientExecutable;
        DateTimeOffset? updated = null;
        if (!string.IsNullOrWhiteSpace(client) && File.Exists(client))
            updated = new DateTimeOffset(File.GetLastWriteTimeUtc(client));
        var selected = status.SelectedInstance;
        var preferred = status.Discovery.Preferred;
        return new LauncherGameInstallEvidence(
            "hytale-client",
            selected?.Build ?? preferred?.Build,
            updated);
    }
}
