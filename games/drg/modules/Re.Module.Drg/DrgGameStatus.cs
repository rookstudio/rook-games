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
        var ready = status.SteamFound
            && app.Installed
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
        var summaries = game.Profiles.List();
        var activeName = game.Profiles.ActiveName ?? DrgProfiles.DefaultName;
        var effectiveActive = summaries.Any(item =>
            string.Equals(item.Name, activeName, StringComparison.Ordinal))
            ? activeName
            : null;
        var targets = summaries
            .Select(item => new GameTarget(
                Id,
                DisplayName,
                item.Name,
                item.Name,
                GameTargetKind.Profile,
                GameTargetIsolation.Switched,
                null,
                item.Mods,
                effectiveActive is not null
                    && string.Equals(item.Name, effectiveActive, StringComparison.Ordinal),
                item.Readable)
            {
                Detail = $"{item.Enabled} of {item.Mods} mods enabled",
                Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["enabled"] = item.Enabled.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    ["readable"] = item.Readable ? "yes" : "no",
                },
                Capabilities =
                [
                    GameTargetCapabilities.Content,
                    GameTargetCapabilities.Backup,
                    GameTargetCapabilities.Share,
                ],
                CheckpointSets = ["state"],
                Rules = new GameTargetRules(
                    CanCreate: true,
                    CanDelete: true,
                    AllowsAutoApply: false),
            })
            .ToList();
        if (targets.Count == 0)
        {
            // The workspace advertises profile targets, but with no profile there is no profile
            // row to carry creation. Keep one non-active fallback entry so the UI can create the
            // first named profile without pretending a default profile exists.
            targets.Add(new GameTarget(
                Id,
                DisplayName,
                "install",
                "Profiles",
                GameTargetKind.Global,
                GameTargetIsolation.Switched,
                null,
                0,
                Active: false,
                Installed: app.Installed)
            {
                Detail = "No profile yet; create a profile to manage DRG mods",
                Capabilities = [],
                CheckpointSets = ["state"],
                Rules = new GameTargetRules(
                    CanSelect: false,
                    CanCreate: true,
                    CanDelete: false,
                    AllowsAutoApply: false),
            });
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
                    profile.Name),
            SelectedIdentity = profile is null
                ? null
                : new LauncherIdentityView(
                    LauncherIdentityKinds.Profile, profile.Name, profile.Name),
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
            var created = game.Profiles.Create(name);
            return Task.FromResult(FromProfile(created, active: false));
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
            profile.Name,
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
            ],
            CheckpointSets = ["state"],
            Rules = new GameTargetRules(
                CanCreate: true,
                CanDelete: true,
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
