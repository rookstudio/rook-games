using Re.Abi;
using Re.Accounts;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Module.Sdk;
using Re.Product;
using ReLib.Meta.Abstractions;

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

    public bool CanDownload => MinecraftLicense.CanDownload(AccountSessions, Account);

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
    /// A session-only provider can launch files that are already installed.</summary>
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

    /// <summary>Guide accounts with client download support straight to installation.</summary>
    public string Next => Ready
        ? LaunchCommand
        : !CanDownload ? AccountCommand : PlayCommand;

    /// <summary>The same next step as a typed route a surface can dispatch without parsing prose.
    /// The launch route carries the selected instance; the guided route needs no arguments.</summary>
    public LauncherNextCommand NextCommand => Ready && Selected is not null
        ? new LauncherNextCommand(
            "minecraft instance launch", [Selected.Id, "--allow-launch"])
        : !CanDownload
            ? new LauncherNextCommand(
                "account login-capability", [MinecraftLicense.DownloadCapability])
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
    IContentPackLifecycle? packLifecycle = null,
    MinecraftArchiveImporter? archiveImporter = null,
    string? worldRoot = null,
    InstanceIconStore? icons = null)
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

    /// <summary>Loader uids and display names offered by the instance creation form, in the
    /// launcher's fixed family order. Omitting the loader creates a vanilla instance.</summary>
    private static readonly IReadOnlyDictionary<string, string> LoaderChoices =
        new[]
        {
            WellKnownUids.Fabric,
            WellKnownUids.Quilt,
            WellKnownUids.Forge,
            WellKnownUids.NeoForge,
            WellKnownUids.LiteLoader,
        }.ToDictionary(uid => uid, MinecraftLauncherView.LoaderName);

    /// <summary>The workspace shape Minecraft presents: launcher instances arranged as tiles, with
    /// group, version and loader groupings, a loader/version subtitle, and the instance creation
    /// options the lifecycle validates.</summary>
    internal static readonly GameWorkspaceLayout Workspace =
        new("Instances", GameTargetKind.Instance)
        {
            Shelf = GameShelfStyle.Tiles,
            Emblem = GameEmblemStyle.Terrain,
            Pages =
            [
                GameWorkspacePage.Targets,
                GameWorkspacePage.Content,
                GameWorkspacePage.Extensions,
                GameWorkspacePage.Advanced,
            ],
            Groupings =
            [
                new GameTargetGrouping(MinecraftLauncherView.GroupFact, "Groups"),
                new GameTargetGrouping("$version", "Version"),
                new GameTargetGrouping(MinecraftLauncherView.LoaderNameFact, "Loader"),
            ],
            SubtitleKeys = [MinecraftLauncherView.LoaderNameFact, "$version"],
            Import = new GameArchiveImport(
                "Modrinth, CurseForge or Prism / MultiMC",
                [".mrpack", ".zip"],
                Downloads: true),
            CreateFields =
            [
                new GameCreationField(
                    "group", "Group", SeedKey: MinecraftLauncherView.GroupFact),
                new GameCreationField(
                    "version", "Minecraft version", Required: true, SeedKey: "$version"),
                new GameCreationField(
                    "loaderUid",
                    "Mod loader",
                    SeedKey: MinecraftLauncherView.LoaderUidFact,
                    Choices: LoaderChoices,
                    EmptyLabel: "Vanilla"),
                new GameCreationField(
                    "loaderVersion",
                    "Loader version",
                    Required: true,
                    SeedKey: MinecraftLauncherView.LoaderVersionFact,
                    WhenSet: "loaderUid"),
            ],
        };

    /// <summary>The sections Minecraft fills: launcher instances, the shared account broker, mods,
    /// and a launcher-managed install and supervised launch. Minecraft is launcher-owned and has
    /// no external store.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        ContributesInstances = true,
        Workspace = Workspace,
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
        GameTargetCapabilities.Rename,
        GameTargetCapabilities.Duplicate,
        GameTargetCapabilities.Share,
        GameTargetCapabilities.Content,
        GameTargetCapabilities.Saves,
        GameTargetCapabilities.Launch,
        GameTargetCapabilities.Diagnostics,
        GameTargetCapabilities.Capture,
    ];
    private static readonly string[] RestorableCapabilities = [.. TargetCapabilities, GameTargetCapabilities.Backup];

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var setup = await MinecraftSetupReader.ReadAsync(
                accounts, accountSessions, new MinecraftInstanceRegistry(store()), ct)
            .ConfigureAwait(false);
        var steps = new List<ReadinessStep>(4)
        {
            new("Game account", setup.Playable,
                setup.Playable ? null : MinecraftSetup.AccountCommand),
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
                ? "Sign in or play the official demo"
                : !setup.CanDownload
                    ? "Select an account that supports client downloads"
                    : setup.Selected is null
                        ? "No instance"
                        : "Selected instance is not installed";
        var instances = new LauncherInstanceView[setup.Instances.Count];
        var fallback = setup.Selected?.SelectedAccountId is null ? setup.Account
            : await MinecraftLicense.AccountForAsync(accounts, null, ct).ConfigureAwait(false);
        var targets = new GameTarget[instances.Length];
        for (var index = 0; index < instances.Length; index++)
        {
            var source = setup.Instances[index];
            instances[index] = MinecraftLauncherView.Instance(source, source.Id == setup.Selected?.Id);
            var targetAccount = source.SelectedAccountId is null ? fallback : source.Id == setup.Selected?.Id ? setup.Account
                : await MinecraftLicense.AccountForAsync(accounts, source, ct).ConfigureAwait(false);
            targets[index] = await ProjectTargetAsync(instances[index], source, ct, targetAccount, resolved: true).ConfigureAwait(false);
        }
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["notice"] = MinecraftLicense.Notice,
            ["account.consumer"] = "minecraft",
            ["account.session"] = MinecraftLaunch.SessionCapability,
            ["account.download"] = $"{MinecraftLaunch.JavaSessionCapability},{MinecraftLicense.DownloadCapability}",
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
            Targets = targets,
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
        return await ProjectTargetAsync(view, instance, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate, "An instance name is required.");
        if (request.Kind != GameTargetKind.Instance)
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate, "Minecraft creates instances only.");
        if (request.Source is { } origin)
        {
            var storage = store();
            var instances = new MinecraftInstanceRegistry(storage);
            var source = await instances.GetAsync(origin.TargetId, ct).ConfigureAwait(false);
            if (source is null || source.Id != origin.TargetId)
                throw new GameTargetException(GameTargetErrorCodes.NoTarget, "The original instance no longer exists.");
            MinecraftInstance result;
            if (origin.Action == GameTargetCapabilities.Rename)
                result = await instances.RenameAsync(source.Id, name, ct).ConfigureAwait(false);
            else if (origin.Action == GameTargetCapabilities.Duplicate && worldRoot is not null)
            {
                var copier = new MinecraftInstanceCopier(storage, instances);
                var copy = await copier.CopyAsync(source, MinecraftInstanceRules.CreateId(name, nameof(name)),
                    name, worldRoot, ct).ConfigureAwait(false);
                result = copy.Instance;
                icons?.Copy(source.Id, result.Id);
            }
            else
                throw new GameTargetException(GameTargetErrorCodes.NoCreate, "This instance action is not available.");
            var current = await instances.SelectedAsync(ct).ConfigureAwait(false);
            return await ProjectTargetAsync(MinecraftLauncherView.Instance(result, current?.Id == result.Id),
                result, ct).ConfigureAwait(false);
        }
        if (!string.IsNullOrWhiteSpace(request.ImportPath))
        {
            if (archiveImporter is null)
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.CreateFailed,
                    "This Minecraft composition has no archive import adapter.");
            }
            MinecraftInstance imported;
            try
            {
                imported = await archiveImporter
                    .ImportAsync(name, request.ImportPath, request.AllowDownload, ct)
                    .ConfigureAwait(false);
            }
            catch (GameTargetException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.CreateFailed, exception.Message);
            }
            var importedRegistry = new MinecraftInstanceRegistry(store());
            var importedSelection = await importedRegistry.SelectedAsync(ct).ConfigureAwait(false);
            if (importedSelection is null)
            {
                await importedRegistry.SelectAsync(imported.Id, ct).ConfigureAwait(false);
                importedSelection = imported;
            }
            var importedView = MinecraftLauncherView.Instance(
                imported, importedSelection.Id == imported.Id);
            return await ProjectTargetAsync(importedView, imported, ct).ConfigureAwait(false);
        }
        var options = request.Options
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in options.Keys)
        {
            if (key is not ("version" or "loaderUid" or "loaderVersion" or "group"))
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.NoCreate,
                    $"Unknown Minecraft instance option '{key}'.");
            }
        }
        if (!options.TryGetValue("version", out var rawVersion)
            || string.IsNullOrWhiteSpace(rawVersion))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate,
                "Enter a game version to create a Minecraft instance.");
        }
        var version = rawVersion.Trim();
        try
        {
            MinecraftInstanceRules.MetadataId(version, "version");
        }
        catch (ArgumentException exception)
        {
            throw new GameTargetException(GameTargetErrorCodes.NoCreate, exception.Message);
        }
        options.TryGetValue("loaderUid", out var rawLoaderUid);
        options.TryGetValue("loaderVersion", out var rawLoaderVersion);
        var loaderUid = rawLoaderUid?.Trim();
        var loaderVersion = rawLoaderVersion?.Trim();
        MinecraftLoader? loader = null;
        if (!string.IsNullOrWhiteSpace(loaderUid))
        {
            if (string.IsNullOrWhiteSpace(loaderVersion))
            {
                throw new GameTargetException(
                    GameTargetErrorCodes.NoCreate,
                    "A loader needs both loaderUid and loaderVersion.");
            }
            try
            {
                loader = MinecraftInstanceRules.Loader(
                    new MinecraftLoader(loaderUid, loaderVersion), "loaderUid");
            }
            catch (ArgumentException exception)
            {
                throw new GameTargetException(GameTargetErrorCodes.NoCreate, exception.Message);
            }
        }
        else if (!string.IsNullOrWhiteSpace(loaderVersion))
            throw new GameTargetException(GameTargetErrorCodes.NoCreate, "Select a loader for this version.");
        string? group;
        try
        {
            group = MinecraftInstanceRules.Group(options.GetValueOrDefault("group"), "group");
        }
        catch (ArgumentException exception)
        {
            throw new GameTargetException(GameTargetErrorCodes.NoCreate, exception.Message);
        }
        var registry = new MinecraftInstanceRegistry(store());
        // A display name is not a storage path. Preserve existing ids and use the CLI's
        // by-name convention where possible. Entirely non-Latin names need a stable id too.
        var id = MinecraftInstanceRules.CreateId(name, nameof(name));
        MinecraftInstance instance;
        try
        {
            instance = await registry.CreateAsync(
                new CreateMinecraftInstance(id, name, version, loader, Group: group), ct)
                .ConfigureAwait(false);
        }
        catch (MinecraftInstanceAlreadyExistsException exception)
        {
            throw new GameTargetException(GameTargetErrorCodes.CreateFailed, exception.Message);
        }
        catch (ArgumentException exception)
        {
            throw new GameTargetException(GameTargetErrorCodes.NoCreate, exception.Message);
        }
        var selected = await registry.SelectedAsync(ct).ConfigureAwait(false);
        if (selected is null)
        {
            await registry.SelectAsync(instance.Id, ct).ConfigureAwait(false);
            selected = instance;
        }
        var view = MinecraftLauncherView.Instance(instance, selected.Id == instance.Id);
        return await ProjectTargetAsync(view, instance, ct).ConfigureAwait(false);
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

    private async ValueTask<GameTarget> ProjectTargetAsync(
        LauncherInstanceView instance, MinecraftInstance source, CancellationToken ct, Account? account = null, bool resolved = false)
    {
        var content = await MinecraftInstanceContent.ReadAsync(store(), source.Id, ct).ConfigureAwait(false);
        var restorable = backups.HasBackupData(source, content.Mods);
        var target = GameTargetProjection.FromInstance(
            instance,
            DisplayName,
            restorable ? RestorableCapabilities : TargetCapabilities,
            TargetRules,
            contentCount: content.ShareCount);
        var facts = new Dictionary<string, string>(target.Facts, StringComparer.Ordinal)
        {
            ["launch.kind"] = MinecraftPlugin.Kind,
            [MinecraftLauncherView.LoaderNameFact] =
                MinecraftLauncherView.LoaderDisplayName(source.Loader),
        };
        if (!resolved) account = await MinecraftLicense.AccountForAsync(accounts, source, ct).ConfigureAwait(false);
        var demo = account is null || account.IsOffline || accountSessions?.Supports(account, MinecraftLaunch.SessionCapability) != true;
        if (demo)
        {
            facts["launch.label"] = "Play demo";
            facts["launch.identity"] = MinecraftLaunch.DemoIdentity("Player");
            facts["launch.offline"] = "true";
        }
        else
        {
            facts["launch.identity"] = account!.Id;
            facts["launch.session"] = MinecraftLaunch.SessionCapability;
            facts["launch.preview"] = MinecraftSession.ProvisionalLaunchIdentity(account);
            facts["launch.fields"] = "session|username|uuid|user-type";
            facts["launch.placeholder"] = MinecraftLaunch.AccessToken;
        }
        if (source.Install.ActiveSeal is null || source.Install.PendingSeal is not null)
        {
            if (demo || MinecraftLicense.CanDownload(accountSessions, account))
            {
                facts["launch.prepare"] = MinecraftSurfaceProvider.SurfaceId;
                facts["launch.item"] = MinecraftSurfaceProvider.ItemIdFor(source.Id);
            }
            else
            {
                facts.Remove("launch.kind");
                target = target with { Detail = "This account can play an installed instance but cannot download it." };
            }
        }
        if (source.Group is { Length: > 0 } group)
            facts[MinecraftLauncherView.GroupFact] = group;
        else
            facts.Remove(MinecraftLauncherView.GroupFact);
        return target with { Facts = facts, CheckpointSets = [source.Id] };
    }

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
