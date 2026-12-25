using Re.Eco.Drg;
using Re.Module.Sdk;
using Re.Product;
using Re.Steam;

namespace Re.Module.Drg;

/// <summary>First-run facts read from Steam manifests, profile documents and the integration pak.
/// The report never fetches metadata and never launches the game.</summary>
internal sealed class DrgGameStatus(
    DrgGame game,
    DrgBackupGame backups,
    IContentGame? content = null,
    IContentUpdate? updates = null,
    DrgContentDeployment? deployment = null)
    : IGameStatus, IBackupGame, IExternalStoreGame, IContentGame, IContentApply, IContentEdit,
        IContentUpdate, IContentConflictKindSource, IGameTargetSwitch, IGameTargetLifecycle,
        IContentDeployment, IContentDeploymentIngest
{
    internal const string EcosystemId = "eco:drg";

    /// <summary>The profiles shape the host workspace renders, including before the first profile
    /// exists. Profiles are named desired states inside one install.</summary>
    internal static readonly GameWorkspaceLayout Workspace = new("Profiles", GameTargetKind.Profile)
    {
        Shelf = GameShelfStyle.Compact,
        Emblem = GameEmblemStyle.Layers,
        Pages =
        [
            GameWorkspacePage.Targets,
            GameWorkspacePage.Content,
            GameWorkspacePage.Extensions,
            GameWorkspacePage.Advanced,
        ],
        SubtitleKeys = ["$detail"],
    };

    /// <summary>The content capability, implemented on this contribution.</summary>
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default) =>
        Deployment().InspectAsync(instanceId, deep, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default) =>
        Deployment().PlanAsync(instanceId, method, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default) =>
        Deployment().IngestAsync(request, ct);

    public Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        Deployment().ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default) =>
        Deployment().RecoverAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        Deployment().PurgeAsync(request, progress, ct);

    private DrgContentDeployment Deployment() =>
        deployment ?? throw new ContentCapabilityException(
            ContentDeploymentErrorCodes.NoCapability,
            "This DRG composition has no deployment adapter.");

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        content is null
            ? Task.FromResult<IReadOnlyList<ContentProfile>>([])
            : content.ListProfilesAsync(ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default) =>
        content is null
            ? Task.FromResult<IReadOnlyList<ContentPackage>>([])
            : content.SearchAsync(query, ct);

    /// <inheritdoc />
    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default) =>
        content is null
            ? Task.FromResult(new ContentResolution(false, []))
            : content.ResolveAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default) =>
        content is IContentApply apply
            ? apply.ApplyAsync(request, progress, ct)
            : throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "This DRG composition has no content apply adapter.");

    /// <inheritdoc />
    public ContentEditView Edits => content is IContentEdit edit ? edit.Edits : new ContentEditView();

    /// <inheritdoc />
    public Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default) =>
        Edit.SetEnabledAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default) =>
        Edit.ReorderAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default) =>
        Edit.SortAsync(request, ct);

    private IContentEdit Edit => content as IContentEdit
        ?? throw new ContentCapabilityException(
            ContentErrorCodes.NoEdit,
            "This DRG composition has no content edit adapter.");

    /// <inheritdoc />
    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This DRG composition has no update adapter.")
            : updates.CheckAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This DRG composition has no update adapter.")
            : updates.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public string Id => EcosystemId;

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

    /// <inheritdoc />
    public IReadOnlyList<string> ExternalStores => Capabilities.ExternalStores;

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => DrgContentGame.ConflictKindMap;

    /// <summary>Steam owns the install and the process; the external loader owns mod content.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        HasMods = true,
        CanLaunch = true,
        SupervisesProcess = false,
        Workspace = Workspace,
        ExternalStores = ["steam"],
    };

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var app = status.App;
        var profile = status.ActiveProfile;
        var integration = status.Integration;
        var clean = DrgTargetLaunch.IsVanilla(status);
        var installed = status.SteamFound && app.Installed && app.MainPakPresent;
        // A recognized integration can be switched at launch. Only unknown game files
        // require manual setup; a stale profile is not a reason to block Steam play.
        var canSwitch = (!status.RuntimeFilePresent || status.RuntimeFileCurrent)
            && integration.Kind is DrgIntegrationKind.None or DrgIntegrationKind.Current or DrgIntegrationKind.Stale;
        var canStartMode = installed && canSwitch;
        var integrationReady = canSwitch && profile is not { Readable: false };
        var steps = new List<ReadinessStep>
        {
            new("Steam detected", status.SteamFound, null),
            new("Deep Rock Galactic installed", app.Installed,
                app.Installed ? null : "rl drg install --allow-launch"),
            new("Main pak present", app.MainPakPresent,
                app.MainPakPresent ? null : "rl drg status"),
            new("Mod integration ready", integrationReady, integrationReady ? null : "rl drg status"),
        };
        var ready = installed && integrationReady;
        var summary = !status.SteamFound
            ? "Steam was not found; Deep Rock Galactic is installed and launched through Steam."
            : !app.Installed
                ? "Steam found; Deep Rock Galactic is not installed"
                : !app.MainPakPresent
                    ? "Deep Rock Galactic is installed; the main pak is missing"
                    : ready && (clean || !integration.IsCurrent || status.EnabledMods == 0)
                        ? "Ready to play · Steam"
                        : profile is { Readable: false }
                            ? $"The active DRG profile '{profile.Name}' cannot be read"
                            : integration.Kind switch
                        {
                            DrgIntegrationKind.Current when ready =>
                                $"Ready; {status.EnabledMods} mod(s) active in '{profile?.Name}'"
                                + (status.Running ? " (game running)" : string.Empty),
                            DrgIntegrationKind.None or DrgIntegrationKind.Current or DrgIntegrationKind.Stale =>
                                "An unrecognized mod runtime is installed",
                            DrgIntegrationKind.Foreign =>
                                "A foreign mods_P.pak is installed",
                            _ => integration.Detail ?? "The mod pak cannot be inspected",
                        };
        var install = InstallState(status);
        var targets = new List<GameTarget>();
        // Steam's ordinary launch is the safe default. Disabling native modding can
        // remove local mod downloads, so it must be an explicit choice.
        var blocked = !installed ? summary : "Remove the installed mod pak or runtime first";
        GameTarget Mode(string id, string name, string detail, bool official)
        {
            var facts = new Dictionary<string, string>(StringComparer.Ordinal) { ["launch.mode"] = "builtin" };
            if (canStartMode) facts["launch.kind"] = DrgTargetLaunch.Kind;
            if (canStartMode && !clean) facts["launch.deploy"] = "true";
            if (official)
            {
                facts["content.url"] = "https://mod.io/g/drg";
                facts["content.description"] = "Sign in with Steam to manage subscriptions. Enable mods in the game’s Modding menu. Your Rook profiles stay separate.";
            }
            return new GameTarget(Id, DisplayName, id, name, GameTargetKind.Global,
                GameTargetIsolation.Switched, null, 0, Active: official && profile is null, Installed: app.Installed)
            {
                Detail = canStartMode ? detail : blocked,
                Capabilities = canStartMode ? [GameTargetCapabilities.Launch] : [],
                Facts = facts,
                Rules = new GameTargetRules(CanSelect: false, CanCreate: true),
            };
        }
        targets.Add(Mode(DrgTargetLaunch.OfficialId, "Official mod.io", "In-game mod manager", true));
        targets.Add(Mode(DrgTargetLaunch.VanillaId, "Vanilla", "Modding off · May remove downloaded mods", false));
        foreach (var item in game.Profiles.List())
        {
            var active = item.Name == profile?.Name;
            var target = FromProfile(item, active);
            var facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["enabled"] = item.Enabled.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["readable"] = item.Readable ? "yes" : "no",
            };
            if (canStartMode && item.Readable)
            {
                facts["launch.kind"] = DrgTargetLaunch.Kind;
                if (!active) facts["launch.select"] = "true";
                if (item.Enabled == 0 ? !clean : !active || !integration.IsCurrent)
                    facts["launch.deploy"] = "true";
                target = target with { Capabilities = [.. target.Capabilities, GameTargetCapabilities.Launch] };
            }
            targets.Add(target with { Facts = facts });
        }
        return new GameStatus(Id, DisplayName, ready, summary, steps, status.Next)
        {
            Targets = targets,
            Capabilities = Capabilities,
            OwningStore = "steam",
            Source = GameCardSources.Module,
            Kind = ModuleKinds.Game,
            ExternalIdentity = new GameExternalIdentity(
                SteamIdentity.AppKind,
                DrgSteam.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            InstallState = install.State,
            InstallDetail = install.Detail,
            InstallEvidence = install.Evidence,
            SelectedSubject = profile is null
                ? null
                : new GameSubjectRef(
                    DrgPlugin.Kind,
                    profile.Name,
                    profile.DisplayName),
            SelectedIdentity = profile is null
                ? null
                : new LauncherIdentityView(
                    LauncherIdentityKinds.Profile, profile.Name, profile.DisplayName),
            NextCommand = DrgNext.TypedCommand(status),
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

    /// <inheritdoc />
    public Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(targetId)
            || !game.Profiles.List().Any(profile =>
                string.Equals(profile.Name, targetId, StringComparison.Ordinal)))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"No DRG profile named '{targetId}' exists.");
        }
        try
        {
            var result = game.Profiles.Use(targetId);
            return Task.FromResult(FromProfile(result.Profile, active: true));
        }
        catch (Exception exception) when (exception is ArgumentException
            or IOException
            or InvalidOperationException)
        {
            throw new GameTargetException(GameTargetErrorCodes.SelectFailed, exception.Message);
        }
    }

    /// <inheritdoc />
    public Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (request.Kind is not GameTargetKind.Profile)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate,
                "DRG creates named profile targets only.");
        }
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.CreateFailed,
                "A DRG profile needs a name.");
        }
        try
        {
            var created = request.Source switch
            {
                null => game.Profiles.Create(name),
                { Action: GameTargetCapabilities.Rename } source => game.Profiles.Rename(source.TargetId, name),
                { Action: GameTargetCapabilities.Duplicate } source => game.Profiles.Clone(source.TargetId, name),
                _ => throw new GameTargetException(GameTargetErrorCodes.NoCreate, "Unknown profile action."),
            };
            return Task.FromResult(FromProfile(created, created.Active));
        }
        catch (Exception exception) when (exception is ArgumentException
            or IOException
            or InvalidOperationException)
        {
            throw new GameTargetException(GameTargetErrorCodes.CreateFailed, exception.Message);
        }
    }

    /// <inheritdoc />
    public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            game.Profiles.Delete(targetId);
        }
        catch (Exception exception) when (exception is ArgumentException
            or IOException
            or InvalidOperationException)
        {
            throw new GameTargetException(GameTargetErrorCodes.DeleteFailed, exception.Message);
        }
        return Task.CompletedTask;
    }

    private GameTarget FromProfile(DrgProfileSummary profile, bool active) =>
        new(
            Id,
            DisplayName,
            profile.Name,
            profile.DisplayName,
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            null,
            profile.Mods,
            active,
            profile.Readable)
        {
            Detail = $"{profile.Enabled} of {profile.Mods} mods enabled",
            Capabilities =
            [
                GameTargetCapabilities.Content,
                GameTargetCapabilities.Backup,
                GameTargetCapabilities.Share,
                .. profile.Readable ? new[] { GameTargetCapabilities.Rename, GameTargetCapabilities.Duplicate } : [],
            ],
            CheckpointSets = ["state"],
            Rules = new GameTargetRules(
                CanCreate: true,
                CanDelete: !profile.Active,
                AllowsAutoApply: false),
        };

    private static (string State, string Detail, LauncherGameInstallEvidence Evidence)
        InstallState(DrgStatus status)
    {
        var app = status.App;
        if (app.Installed)
        {
            return (
                LauncherGameInstallState.Installed,
                status.SteamFound ? "Steam appmanifest 548430" : "explicit game directory",
                Evidence(app));
        }
        if (!status.SteamFound)
            return (LauncherGameInstallState.Unavailable, "Steam", Evidence(app));
        return (app.InstallState, "Steam appmanifest 548430", Evidence(app));
    }

    private static LauncherGameInstallEvidence Evidence(DrgAppState app) =>
        new(
            app.BuildId is not null || app.UpdatedAt is not null || app.StateFlags != 0
                ? "steam-appmanifest"
                : "steam",
            app.BuildId,
            app.UpdatedAt);
}
