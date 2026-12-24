using System.Globalization;
using Re.Eco.RimWorld;
using Re.Module.Sdk;
using Re.Product;
using Re.Steam;

namespace Re.Module.RimWorld;

/// <summary>First-run facts read only from local install, configuration and mod files. The status
/// report never fetches metadata, never launches the game and never writes; the content capability
/// it delegates to mutates only through the workspace's journaled mod and sort paths.</summary>
internal sealed class RimWorldGameStatus(
    RimWorldWorkspace workspace,
    IContentGame? content = null,
    IContentUpdate? updates = null,
    IDiagnostics? diagnostics = null)
    : IGameStatus, IExternalStoreGame, ISaveGame, ICaptureSource, IBackupGame, IContentGame,
        IContentApply, IContentEdit, IContentUpdate, IContentConflictKindSource,
        IGameTargetSwitch, IGameTargetLifecycle, IDiagnostics
{
    internal const string EcosystemId = "eco:rimworld";

    private readonly RimWorldSaveGame _saves = new(workspace);
    private readonly RimWorldCaptureSource _captures = new(workspace);
    private readonly RimWorldBackupGame _backups = new(workspace);

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public IReadOnlyList<string> ExternalStores => Capabilities.ExternalStores;

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => RimWorldContentGame.ConflictKindMap;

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
                "This RimWorld composition has no content apply adapter.");

    /// <inheritdoc />
    public ContentEditView Edits => content is IContentEdit edit
        ? edit.Edits
        : new ContentEditView();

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
            "This RimWorld composition has no content edit adapter.");
    /// <inheritdoc />
    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This RimWorld composition has no content update adapter.")
            : updates.CheckAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This RimWorld composition has no content update adapter.")
            : updates.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
        _backups.DescribeBackupAsync(ct);

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        _backups.RestoreAsync(context, ct);

    /// <inheritdoc />
    public string DisplayName => "RimWorld";

    /// <summary>RimWorld has a mod surface, the launcher points at the install, and the shared
    /// launch workflow starts the native process. It contributes no platform instances and consumes
    /// no accounts.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        HasMods = true,
        ManagesInstall = true,
        CanLaunch = true,
        SupervisesProcess = true,
        ExternalStores = ["steam"],
        ContributesInstances = false,
        UsesAccounts = false,
    };

    /// <inheritdoc />
    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = workspace.Status();
        var configUsable = !status.Issues.Any(issue =>
            issue.Code == RimWorldDiagnosticCodes.UnreadableModsConfig);
        var configReady = status.ModsConfigPresent && configUsable;
        var steps = new List<ReadinessStep>
        {
            new(
                "Game directory found",
                status.Found,
                status.Found ? null : "rl rimworld setup --game-dir <path>"),
            new(
                "ModsConfig.xml ready",
                configReady,
                configReady
                    ? null
                    : status.ModsConfigPresent
                        ? "rl rimworld mods validate"
                        : "rl rimworld mods sort --apply"),
            new(
                "Ready to play",
                status.Found && configUsable && !status.GameRunning,
                status.GameRunning
                    ? "Close RimWorld"
                    : configUsable
                        ? "rl rimworld play --allow-launch"
                        : "rl rimworld mods validate"),
        };
        var rules = status.RulesApplied > 0
            ? $"; {status.RulesApplied} load-order rules applied"
            : string.Empty;
        var updates = status.OutdatedWorkshopItems > 0
            ? $"; {status.OutdatedWorkshopItems} Workshop updates"
            : string.Empty;
        var summary = !status.Found
            ? "RimWorld was not found locally. Point the launcher at a GOG or direct install."
            : status.GameRunning
                ? $"{status.ModCount} mods installed, {status.ActiveCount} active{updates}; "
                    + "RimWorld is running"
                : $"{status.ModCount} mods installed, {status.ActiveCount} active; "
                    + $"game {status.GameVersion ?? "version unknown"}{rules}{updates}";
        var profiles = workspace.ListProfiles().Profiles;
        var targets = new List<GameTarget>
        {
            new(
                Id,
                DisplayName,
                "install",
                "RimWorld install",
                GameTargetKind.Global,
                GameTargetIsolation.GlobalMutation,
                status.GameVersion,
                status.ModCount,
                Active: false,
                Installed: status.Found)
            {
                Detail = "one install; profiles are separate load orders",
                Facts = status.Found
                    ? LaunchFacts()
                    : new Dictionary<string, string>(StringComparer.Ordinal),
                Capabilities = status.Found
                    ? PlayableInstallCapabilities
                    : InstallCapabilities,
                CheckpointSets = ["config"],
                Rules = new GameTargetRules(CanSelect: false),
            },
        };
        targets.AddRange(profiles.Select(profile => new GameTarget(
            Id,
            DisplayName,
            profile.Name,
            profile.Name,
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            profile.GameVersion,
            profile.ModCount,
            Active: false,
            Installed: status.Found)
        {
            Detail = $"saved load order · {profile.SavedAt:yyyy-MM-dd}",
            Capabilities =
            [
                GameTargetCapabilities.Share,
                GameTargetCapabilities.Backup,
            ],
            CheckpointSets = ["config"],
            Rules = new GameTargetRules(
                CanCreate: true,
                CanDelete: true,
                AllowsAutoApply: false,
                RequiresClosedGame: true),
        }));
        if (status.Found)
        {
            targets.Add(new GameTarget(
                Id,
                DisplayName,
                "active",
                "Active load order",
                GameTargetKind.Global,
                GameTargetIsolation.GlobalMutation,
                status.GameVersion,
                status.ActiveCount,
                Active: true,
                Installed: status.Found)
            {
                Detail = "current ModsConfig.xml order",
                Facts = LaunchFacts(),
                Capabilities =
                [
                    GameTargetCapabilities.Share,
                    GameTargetCapabilities.Diagnostics,
                    GameTargetCapabilities.Backup,
                    GameTargetCapabilities.Launch,
                ],
                CheckpointSets = ["config"],
                Rules = new GameTargetRules(
                    CanSelect: false,
                    CanCreate: true,
                    RequiresClosedGame: true),
            });
        }
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            status.Found,
            summary,
            steps,
            status.Next)
        {
            Targets = targets,
            NextCommand = RimWorldWorkspace.NextStep(status) is { } next
                ? new LauncherNextCommand(next.Route, next.Arguments)
                : null,
            Capabilities = Capabilities,
            OwningStore = status.Found
                && string.Equals(status.InstallSource, "steam", StringComparison.Ordinal)
                ? "steam"
                : null,
            Source = GameCardSources.Module,
            Kind = ModuleKinds.Game,
            ExternalIdentity = new GameExternalIdentity(
                SteamIdentity.AppKind,
                RimWorldDiscovery.SteamAppId.ToString(CultureInfo.InvariantCulture)),
            InstallState = status.Found
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = status.Found
                ? $"{status.InstallSource}: {status.GameDir}"
                : status.Detail,
        });
    }

    private static readonly string[] InstallCapabilities =
    [
        GameTargetCapabilities.Content,
        GameTargetCapabilities.Diagnostics,
        GameTargetCapabilities.Backup,
    ];

    private static readonly string[] PlayableInstallCapabilities =
    [
        GameTargetCapabilities.Content,
        GameTargetCapabilities.Diagnostics,
        GameTargetCapabilities.Backup,
        GameTargetCapabilities.Launch,
    ];

    /// <summary>The install target and the live load order target both start the one installed
    /// game. Profiles are load orders that must be applied first, so they carry no launch binding;
    /// the launch subject is always the install id rather than either target id.</summary>
    private static Dictionary<string, string> LaunchFacts() => new(StringComparer.Ordinal)
    {
        ["launch.kind"] = RimWorldSubject.Kind,
        ["launch.subject"] = RimWorldSubject.InstallId,
    };

    /// <inheritdoc />
    public Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(targetId, "active", StringComparison.OrdinalIgnoreCase))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoSwitch,
                "The active RimWorld order is already live; choose a saved profile instead.");
        }
        var applied = workspace.ApplyProfile(targetId);
        return Task.FromResult(new GameTarget(
            Id,
            DisplayName,
            applied.Profile.Name,
            applied.Profile.Name,
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            applied.Profile.GameVersion,
            applied.Profile.ActiveMods.Count,
            Active: true,
            Installed: true)
        {
            Detail = $"active load order · {applied.Profile.SavedAt:yyyy-MM-dd}",
            Capabilities = [GameTargetCapabilities.Share],
            Rules = new GameTargetRules(
                AllowsAutoApply: false,
                RequiresClosedGame: true),
        });
    }

    /// <inheritdoc />
    public Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        var saved = workspace.SaveProfile(request.Name.Trim(), overwrite: false);
        return Task.FromResult(FromProfile(saved.Profile, active: false));
    }

    /// <inheritdoc />
    public Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        workspace.DeleteProfile(targetId);
        return Task.CompletedTask;
    }

    private GameTarget FromProfile(RimWorldProfile profile, bool active) =>
        new(
            Id,
            DisplayName,
            profile.Name,
            profile.Name,
            GameTargetKind.Profile,
            GameTargetIsolation.Switched,
            profile.GameVersion,
            profile.ActiveMods.Count,
            active,
            Installed: true)
        {
            Detail = $"saved load order · {profile.SavedAt:yyyy-MM-dd}",
            Capabilities =
            [
                GameTargetCapabilities.Share,
                GameTargetCapabilities.Backup,
            ],
            CheckpointSets = ["config"],
            Rules = new GameTargetRules(
                CanCreate: true,
                CanDelete: true,
                AllowsAutoApply: false,
                RequiresClosedGame: true),
        };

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
                Id,
                request.InstanceId,
                DateTimeOffset.UtcNow.ToString("O"),
                [],
                ["No RimWorld diagnostic adapter is installed."]))
            : diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
        _saves.ListAsync(ct);

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
        _saves.GetAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default) =>
        _captures.ListRootsAsync(request, ct);
}
