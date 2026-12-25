using System.Globalization;
using Re.Eco.Terraria;
using Re.Module.Sdk;
using Re.Product;
using Re.Steam;

namespace Re.Module.Terraria;

/// <summary>First-run facts read from Steam manifests and tModLoader's save directory only. The
/// status never fetches metadata and never launches Steam.</summary>
internal sealed class TerrariaGameStatus(
    TerrariaGame game,
    IContentGame? content = null,
    IContentUpdate? updates = null,
    ISaveGame? saves = null,
    IDiagnostics? diagnostics = null,
    ICaptureSource? captures = null)
    : IGameStatus, IExternalStoreGame, IBackupGame, IContentGame, IContentApply, IContentEdit,
        IContentUpdate, IContentConflictKindSource, ISaveGame, IDiagnostics, ICaptureSource
{
    internal const string EcosystemId = "eco:terraria";

    private readonly TerrariaBackupGame _backups = new(game);

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Terraria";

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public IReadOnlyList<string> ExternalStores { get; } = ["steam"];

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => TerrariaContentGame.ConflictKindMap;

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
                "This Terraria composition has no content apply adapter.");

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
            "This Terraria composition has no content edit adapter.");

    /// <inheritdoc />
    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This Terraria composition has no update adapter.")
            : updates.CheckAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        updates is null
            ? throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoCapability,
                "This Terraria composition has no update adapter.")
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
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
        Saves.ListAsync(ct);

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
        Saves.GetAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default) =>
        Diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default) =>
        Diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default) =>
        Captures.ListRootsAsync(request, ct);

    private ISaveGame Saves => saves
        ?? throw new SaveException(
            SaveErrorCodes.NoSaveSet,
            "This Terraria composition has no save adapter.");

    private IDiagnostics Diagnostics => diagnostics
        ?? throw new DiagnosticException(
            DiagnosticErrorCodes.NoCapability,
            "This Terraria composition has no diagnostic adapter.");

    private ICaptureSource Captures => captures
        ?? throw new CaptureException(
            CaptureErrorCodes.NoCapability,
            "This Terraria composition has no capture adapter.");

    /// <summary>Terraria has no platform-managed instances or accounts, has Workshop mods, and
    /// delegates install and launch to Steam.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        HasMods = true,
        CanLaunch = true,
        SupervisesProcess = false,
        ExternalStores = ["steam"],
    };

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var tmodReady = status.TModLoaderPlayable;
        var enabled = status.Mods.Count(mod => mod.Enabled);
        var steps = new List<ReadinessStep>
        {
            new("Steam detected", status.SteamFound, null),
            new("Terraria installed", status.Vanilla.Installed,
                status.Vanilla.Installed
                    ? null
                    : TerrariaGame.InstallCommand(TerrariaEdition.Vanilla)),
            new("tModLoader installed", status.TModLoader.Installed,
                status.TModLoader.Installed
                    ? null
                    : TerrariaGame.InstallCommand(TerrariaEdition.TModLoader)),
            new("Ready to play", status.Vanilla.Installed,
                status.Vanilla.Installed ? null : TerrariaGame.InstallCommand(TerrariaEdition.Vanilla)),
        };
        var summary = !status.SteamFound
            ? "Steam was not found; Terraria is supported only through Steam. "
                + (status.Discovery?.Detail ?? string.Empty)
            : tmodReady
                ? $"{(status.SteamClient.Running ? "Ready to play" : "Ready; start Steam to launch")}"
                    + $"; {enabled} of {status.Mods.Count} mods enabled"
                : status.TModLoader.Installed && status.Bootstrap.Pending
                    ? "tModLoader is installed; its first launch will finish the runtime bootstrap"
                    : status.ReadyToPlay
                        ? "Terraria is installed; install tModLoader to play modded"
                        : "Steam found; neither game app is installed";
        var next = status.Next;
        var install = InstallState(status);
        var playable = status.Vanilla.Installed;
        var modded = status.TModLoader.Installed;
        var targets = new List<GameTarget>(2)
        {
            new(Id, DisplayName, "vanilla", "Terraria", GameTargetKind.Global,
                GameTargetIsolation.GlobalMutation, null, 0, Active: !modded, Installed: playable)
            {
                Detail = playable ? "Vanilla · Steam" : "Install Terraria in Steam",
                Facts = LaunchFacts(TerrariaEdition.Vanilla),
                Capabilities = playable ? [GameTargetCapabilities.Launch] : [],
                Rules = new GameTargetRules(CanSelect: false),
            },
        };
        if (modded)
        {
            targets.Add(new GameTarget(Id, DisplayName, "install", "tModLoader", GameTargetKind.Global,
                GameTargetIsolation.GlobalMutation, null, status.Mods.Count, Active: true, Installed: playable)
            {
                Detail = !playable ? "Install Terraria in Steam first" : status.Bootstrap.Pending
                    ? "Steam will finish setup on first launch" : $"{enabled} of {status.Mods.Count} mods enabled",
                Facts = LaunchFacts(TerrariaEdition.TModLoader),
                Capabilities = [
                    .. playable ? new[] { GameTargetCapabilities.Launch } : Array.Empty<string>(),
                    GameTargetCapabilities.Share, GameTargetCapabilities.Content, GameTargetCapabilities.Saves,
                    GameTargetCapabilities.Capture, GameTargetCapabilities.Diagnostics, GameTargetCapabilities.Backup,
                ],
                CheckpointSets = ["state"],
                Rules = new GameTargetRules(CanSelect: false, RequiresClosedGame: true),
            });
        }
        static Dictionary<string, string> LaunchFacts(TerrariaEdition edition) => new()
        {
            ["launch.mode"] = "builtin",
            ["launch.kind"] = TerrariaTargetLaunch.Kind,
            ["launch.subject"] = TerrariaSteam.AppId(edition).ToString(CultureInfo.InvariantCulture),
        };
        return new GameStatus(
            Id, DisplayName, playable, summary, steps, next)
        {
            Targets = targets,
            Facts = new Dictionary<string, string>
            {
                ["library.companion"] = TerrariaSteam.TModLoaderAppId.ToString(CultureInfo.InvariantCulture),
            },
            Capabilities = Capabilities,
            OwningStore = "steam",
            Source = GameCardSources.Module,
            Kind = ModuleKinds.Game,
            ExternalIdentity = new GameExternalIdentity(
                SteamIdentity.AppKind,
                TerrariaSteam.VanillaAppId.ToString(CultureInfo.InvariantCulture)),
            InstallState = install.State,
            InstallDetail = install.Detail,
            InstallEvidence = install.Evidence,
            NextCommand = TerrariaNext.TypedCommand(status),
        };
    }

    /// <summary>The state of the app the game would play next. An in-progress tModLoader install
    /// wins over a ready vanilla app because that is the surface's next action; once tModLoader is
    /// absent and no work is pending, the vanilla state is the useful evidence.</summary>
    private static (string State, string Detail, LauncherGameInstallEvidence Evidence)
        InstallState(TerrariaStatus status)
    {
        if (!status.SteamFound)
            return (LauncherGameInstallState.Unavailable, "Steam", Evidence(null));
        if (status.TModLoader.Installed)
            return (status.TModLoader.InstallState, "tModLoader", Evidence(status.TModLoader));
        if (status.TModLoader.InstallState is
            LauncherGameInstallState.Queued
            or LauncherGameInstallState.Installing
            or LauncherGameInstallState.UpdatePending
            or LauncherGameInstallState.FilesCorrupt)
            return (status.TModLoader.InstallState, "tModLoader", Evidence(status.TModLoader));
        return (status.Vanilla.InstallState, "Terraria", Evidence(status.Vanilla));
    }

    private static LauncherGameInstallEvidence Evidence(TerrariaApp? app)
    {
        var manifest = app is not null
            && (app.BuildId is not null || app.UpdatedAt is not null || app.StateFlags != 0);
        return new LauncherGameInstallEvidence(
            manifest ? "steam-appmanifest" : "steam",
            app?.BuildId,
            app?.UpdatedAt);
    }
}
