using Re.Abi;
using Re.Accounts;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Local, durable first-run facts for one Minecraft installation: the account a launch
/// would use, the selected instance, how many instances exist, and whether that instance carries a
/// completed install seal. Every command here is one a person can paste, and nothing is fetched.</summary>
internal sealed record MinecraftSetup(
    Account? Account,
    MinecraftInstance? Selected,
    IReadOnlyList<MinecraftInstance> Instances,
    IAccountSessionBroker? AccountSessions = null)
{
    /// <summary>Whether the selected account proves a Minecraft: Java Edition licence. An offline
    /// account is an identity, not ownership proof.</summary>
    public bool Licensed => MinecraftLicense.Owns(AccountSessions, Account);

    /// <summary>Whether an installed instance can start online with this identity. Ownership proof
    /// is sufficient, and a provider that advertises the generic Minecraft game-session capability
    /// can launch an already-installed instance; an offline account is not playable.</summary>
    public bool Playable => Licensed
        || Account is { IsOffline: false } account
            && AccountSessions?.Supports(account, MinecraftLaunch.SessionCapability) == true;

    /// <summary>The selected instance is installed when an install has activated a seal. A dry-run
    /// or preview never writes one, so this is exactly "the game files are present".</summary>
    public bool Installed => Selected?.Install.ActiveSeal is not null;

    /// <summary>Ready means an installed selected instance and an identity that can start it.
    /// A download still needs the official Microsoft licence; a session-only provider can only
    /// launch files that are already installed.</summary>
    public bool Ready => Playable && Installed;

    /// <summary>The exact command that completes the account step.</summary>
    public const string AccountCommand = MinecraftLicense.CapabilityLoginCommand;

    /// <summary>The guided command that carries a newcomer from zero to a launched game.</summary>
    public const string PlayCommand = "rl minecraft play";

    /// <summary>The account-free official demo, for a machine with no licensed account.</summary>
    public const string DemoCommand = MinecraftLicense.DemoCommand;

    /// <summary>The exact command for the instance step, which may be to create it or to select an
    /// existing one.</summary>
    public string InstanceCommand => Instances.Count == 0
        ? PlayCommand
        : $"rl minecraft instance use {Instances[0].Id}";

    /// <summary>The exact command for the installed step. Without an instance the guided command
    /// creates one; with one, install names it.</summary>
    public string InstallCommand => Selected is null
        ? PlayCommand
        : $"rl minecraft instance install {Selected.Id} --allow-sources all";

    /// <summary>The exact command for the ready-to-play step.</summary>
    public string LaunchCommand => Selected is null
        ? PlayCommand
        : $"rl minecraft instance launch {Selected.Id} --allow-launch";

    /// <summary>The one command a person should run next, as prose for a terminal. Ownership comes
    /// before every download or offline launch, so a missing licence names the Microsoft login.</summary>
    public string Next => Ready
        ? LaunchCommand
        : !Licensed ? AccountCommand : PlayCommand;

    /// <summary>The same next step as a typed route a surface can dispatch without parsing prose.
    /// The launch route carries the selected instance; the guided route needs no arguments.</summary>
    public LauncherNextCommand NextCommand => Ready && Selected is not null
        ? new LauncherNextCommand(
            "minecraft instance launch", [Selected.Id, "--allow-launch"])
        : !Licensed
            ? new LauncherNextCommand(
                "account login-capability", [MinecraftLaunch.JavaSessionCapability])
            : new LauncherNextCommand("minecraft play", []);
}

/// <summary>Reads first-run facts from durable local state only.</summary>
internal static class MinecraftSetupReader
{
    public static async Task<MinecraftSetup> ReadAsync(
        IAccountDirectory accounts,
        IAccountSessionBroker? accountSessions,
        MinecraftInstanceRegistry instances,
        CancellationToken ct)
    {
        var selected = await instances.SelectedAsync(ct).ConfigureAwait(false);
        var account = await MinecraftLicense.AccountForAsync(accounts, selected, ct)
            .ConfigureAwait(false);
        var all = await instances.ListAsync(ct).ConfigureAwait(false);
        return new MinecraftSetup(account, selected, all, accountSessions);
    }
}

/// <summary>Minecraft's one game contribution: first-run steps and the instance list, read in one
/// inspect so the platform status and the home screen cannot disagree. The steps are the same four
/// a newcomer follows by hand; a done step carries no command, an undone one carries the exact
/// command that finishes it.</summary>
internal sealed class MinecraftReadiness(
    IAccountDirectory accounts,
    Func<IStore> store,
    IContentGame content,
    ISaveGame saves,
    IDiagnostics diagnostics,
    ICaptureSource captures,
    IContentUpdate updates,
    MinecraftBackupGame backups,
    MinecraftContentDeployment deployment,
    IContentInstaller installer,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null,
    IGameVersions? versions = null,
    IAccountSessionBroker? accountSessions = null,
    IContentPackLifecycle? packLifecycle = null)
    : IGameStatus, IBackupGame, IContentGame, IContentApply, IContentEdit, ISaveGame, IDiagnostics,
        ICaptureSource, IContentUpdate, IGameTargetSwitch, IGameTargetLifecycle, IGameVersions,
        IContentDeployment, IContentDeploymentIngest, IContentInstaller, IContentPackLifecycle,
        IContentConflictKindSource
{
    /// <summary>The ecosystem id the platform status and instance payloads share.</summary>
    internal const string EcosystemId = MinecraftPlugin.EcosystemId;

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Minecraft";

    private static readonly GameBranding Branding = new() { Lettering = GameLettering.Block };

    /// <summary>The sections Minecraft fills: launcher instances, the shared account broker, mods,
    /// and a launcher-managed install and supervised launch. Minecraft is launcher-owned and has
    /// no external store.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        ContributesInstances = true,
        UsesAccounts = true,
        HasMods = true,
        ManagesInstall = true,
        CanLaunch = true,
        SupervisesProcess = true,
        ExternalStores = [],
    };

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => MinecraftContentGame.ConflictKinds;

    private IContentPackLifecycle Lifecycle => packLifecycle
        ?? throw new ContentPackException(
            ContentPackErrorCodes.NoCapability,
            "This Minecraft composition has no content pack lifecycle adapter.");

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        Lifecycle.ListGenerationsAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentPackCheck> CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct = default) =>
        Lifecycle.CheckAsync(instanceId, packId, ct);

    /// <inheritdoc />
    public Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct = default) =>
        Lifecycle.PinAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        Lifecycle.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        Lifecycle.RollbackAsync(request, progress, ct);

    /// <inheritdoc />
    Task<IReadOnlyList<GameVersionInfo>> IGameVersions.ListAsync(
        string? instanceId,
        CancellationToken ct) =>
        versions is null
            ? Task.FromResult<IReadOnlyList<GameVersionInfo>>([])
            : versions.ListAsync(instanceId, ct);

    private static readonly GameTargetRules TargetRules = new(
        CanCreate: true,
        CanDelete: true,
        AllowsAutoApply: true);

    private static readonly string[] TargetCapabilities =
    [
        GameTargetCapabilities.Share,
        GameTargetCapabilities.Content,
        GameTargetCapabilities.Saves,
        GameTargetCapabilities.Launch,
        GameTargetCapabilities.Diagnostics,
        GameTargetCapabilities.Capture,
        GameTargetCapabilities.Backup,
    ];

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var setup = await MinecraftSetupReader.ReadAsync(
                accounts, accountSessions, new MinecraftInstanceRegistry(store()), ct)
            .ConfigureAwait(false);
        var steps = new List<ReadinessStep>(4)
        {
            new("Microsoft account", setup.Licensed,
                setup.Licensed ? null : MinecraftSetup.AccountCommand),
            new("Instance", setup.Selected is not null,
                setup.Selected is null ? setup.InstanceCommand : null),
            new("Installed", setup.Installed,
                setup.Installed ? null : setup.InstallCommand),
            new("Ready to play", setup.Ready,
                setup.Ready ? null : MinecraftSetup.PlayCommand),
        };
        var summary = setup.Ready
            ? $"Ready to play {setup.Selected!.DisplayName} as {setup.Account!.Username}"
            : setup.Account is null
                ? "No Microsoft account; sign in or use the official demo"
                : !setup.Licensed
                    ? "Selected account does not prove a Minecraft: Java Edition licence"
                    : setup.Selected is null
                        ? "No instance"
                        : "Selected instance is not installed";
        var instances = setup.Instances
            .Select(instance => MinecraftLauncherView.Instance(
                instance, instance.Id == setup.Selected?.Id))
            .ToArray();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["notice"] = MinecraftLicense.Notice,
            ["ownership"] = setup.Licensed ? "verified" : "not-verified",
        };
        if (setup.Account is { } selectedAccount && accountSessions is not null)
        {
            try
            {
                var health = accountSessions.GetHealth(
                    selectedAccount,
                    MinecraftLaunch.SessionCapability);
                facts["accountHealth"] = health.State;
                facts["accountExpiry"] = health.ExpiryUtc?.ToString("O") ?? string.Empty;
                facts["accountRefreshable"] = health.CanRefresh ? "yes" : "no";
                if (!string.IsNullOrWhiteSpace(health.Next))
                    facts["accountNext"] = health.Next!;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Account health is display evidence; a broken provider must not hide the game.
            }
        }
        return new GameStatus(
            EcosystemId, DisplayName, setup.Ready, summary, steps, setup.Next)
        {
            Instances = instances,
            Targets = instances.Select(instance => GameTargetProjection.FromInstance(
                instance,
                DisplayName,
                TargetCapabilities,
                TargetRules))
                .ToArray(),
            SelectedInstanceId = setup.Selected?.Id,
            SelectedAccountId = setup.Account?.Id,
            SelectedIdentity = setup.Account is { } account
                ? new LauncherIdentityView(
                    LauncherIdentityKinds.Account, account.Id, account.Username)
                : null,
            NextCommand = setup.NextCommand,
            Capabilities = Capabilities,
            Branding = Branding,
            OwningStore = null,
            Source = GameCardSources.Module,
            Kind = ModuleKinds.Game,
            Facts = facts,
            InstallState = setup.Installed
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = setup.Selected?.DisplayName,
        };
    }

    /// <inheritdoc />
    public async Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        var registry = new MinecraftInstanceRegistry(store());
        var instance = await registry.SelectAsync(targetId, ct).ConfigureAwait(false);
        var view = MinecraftLauncherView.Instance(instance, selected: true);
        return GameTargetProjection.FromInstance(
            view,
            DisplayName,
            TargetCapabilities,
            TargetRules);
    }

    /// <inheritdoc />
    public async Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate, "An instance name is required.");
        var options = request.Options
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (!options.TryGetValue("version", out var version)
            || string.IsNullOrWhiteSpace(version))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate,
                "Creating a Minecraft instance needs --options version=<game-version>.");
        }
        MinecraftLoader? loader = null;
        if (options.TryGetValue("loaderUid", out var loaderUid)
            && !string.IsNullOrWhiteSpace(loaderUid))
        {
            if (!options.TryGetValue("loaderVersion", out var loaderVersion)
                || string.IsNullOrWhiteSpace(loaderVersion))
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.NoCreate,
                    "A loader needs both loaderUid and loaderVersion.");
            }
            loader = new MinecraftLoader(loaderUid.Trim(), loaderVersion.Trim());
        }
        var registry = new MinecraftInstanceRegistry(store());
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance(name, name, version.Trim(), loader), ct)
            .ConfigureAwait(false);
        var selected = await registry.SelectedAsync(ct).ConfigureAwait(false);
        if (selected is null)
        {
            await registry.SelectAsync(instance.Id, ct).ConfigureAwait(false);
            selected = instance;
        }
        return ProjectTarget(instance, selected.Id == instance.Id);
    }

    /// <inheritdoc />
    public async Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        var registry = new MinecraftInstanceRegistry(store());
        var instance = await registry.GetAsync(targetId, ct).ConfigureAwait(false)
            ?? throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"Minecraft instance '{targetId}' does not exist.");
        await registry.DeleteAsync(instance.Id, ct).ConfigureAwait(false);
        if (deleteStorage is not null)
            await deleteStorage(instance, ct).ConfigureAwait(false);
    }

    private GameTarget ProjectTarget(MinecraftInstance instance, bool selected) =>
        GameTargetProjection.FromInstance(
            MinecraftLauncherView.Instance(instance, selected),
            DisplayName,
            TargetCapabilities,
            TargetRules);

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
        backups.DescribeAsync(ct);

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        backups.RestoreAsync(context, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default) =>
        deployment.InspectAsync(instanceId, deep, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default) =>
        deployment.PlanAsync(instanceId, method, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        deployment.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default) =>
        deployment.IngestAsync(request, ct);

    public Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default) =>
        deployment.RecoverAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        deployment.PurgeAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        content.ListProfilesAsync(ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default) =>
        content.SearchAsync(query, ct);

    /// <inheritdoc />
    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default) =>
        content.ResolveAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default) =>
        content is IContentApply apply
            ? apply.ApplyAsync(request, progress, ct)
            : throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "This Minecraft composition has no content apply adapter.");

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
            "This Minecraft composition has no content edit adapter.");

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
        saves.ListAsync(ct);

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
        saves.GetAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default) =>
        captures.ListRootsAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default) =>
        updates.CheckAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default) =>
        updates.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default) =>
        diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default) =>
        diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentArchiveInstallPlan> PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct = default) =>
        installer.PlanAsync(instanceId, archivePath, mappings, choices, ct);

    /// <inheritdoc />
    public Task<ContentArchiveInstallResult> ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default) =>
        installer.ApplyAsync(request, progress, ct);
}
