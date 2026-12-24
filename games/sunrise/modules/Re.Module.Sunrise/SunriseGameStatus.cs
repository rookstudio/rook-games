using Re.Accounts;
using Re.Application.Product;
using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's first-run status, read from the same local state the product commands use.
/// The platform renders this without knowing which game produced it.</summary>
internal sealed class SunriseGameStatus(
    ISunriseLauncher launcher,
    ISunriseSessionSource sessions,
    SunriseBackupGame backups,
    SunriseState? state = null,
    IContentGame? content = null,
    IContentEdit? contentEdit = null,
    ISaveGame? saves = null,
    IDiagnostics? diagnostics = null,
    ICaptureSource? captures = null,
    IAccountDirectory? accounts = null,
    IAccountSessionBroker? broker = null,
    IPlayStats? stats = null)
    : IGameStatus, IBackupGame, IGameTargetSwitch, IGameTargetLifecycle,
        IContentGame, IContentConflictKindSource, IContentEdit, ISaveGame, IDiagnostics,
        ICaptureSource
{
    internal const string EcosystemId = SunriseIds.Ecosystem;

    /// <summary>The shortest command that installs and prepares a build in one step.</summary>
    internal static string SetupCommand => Prose(SetupTyped());

    /// <summary>Play with an online session.</summary>
    internal static string PlayCommand => Prose(PlayTyped(onlineSession: true));

    /// <summary>Play without an online session; the player name is a placeholder.</summary>
    internal static string OfflinePlayCommand => Prose(PlayTyped(onlineSession: false));

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Sunrise (unofficial)";

    /// <inheritdoc />
    public string GameId => Id;

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default) =>
        content is null
            ? Task.FromResult<IReadOnlyList<ContentProfile>>([])
            : content.ListProfilesAsync(ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default) =>
        content is null
            ? Task.FromResult<IReadOnlyList<ContentPackage>>([])
            : content.SearchAsync(query, ct);

    /// <inheritdoc />
    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default) =>
        content is null
            ? Task.FromResult(new ContentResolution(false, []))
            : content.ResolveAsync(request, ct);

    /// <inheritdoc />
    public ContentEditView Edits => contentEdit?.Edits ?? new ContentEditView();

    private static readonly ContentConflictKindMap SunriseConflictKinds = new(
        ContentConflictKindMap.Default.Aliases
            .Append(new KeyValuePair<string, string>(
                "unsupported", ContentSortConflictKinds.Other)));

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => SunriseConflictKinds;

    /// <inheritdoc />
    public Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request, CancellationToken ct = default) =>
        contentEdit is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Sunrise composition has no local content edit adapter.")
            : contentEdit.SetEnabledAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request, CancellationToken ct = default) =>
        contentEdit is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Sunrise composition has no local content edit adapter.")
            : contentEdit.ReorderAsync(request, ct);

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request, CancellationToken ct = default) =>
        contentEdit is null
            ? throw new ContentCapabilityException(
                ContentErrorCodes.NoEdit,
                "This Sunrise composition has no local content edit adapter.")
            : contentEdit.SortAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default) =>
        saves is null
            ? Task.FromResult<IReadOnlyList<SaveSet>>([])
            : saves.ListAsync(ct);

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default) =>
        saves is null
            ? Task.FromResult<SaveSet?>(null)
            : saves.GetAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId, CancellationToken ct = default) =>
        diagnostics is null
            ? Task.FromResult<IReadOnlyList<DiagnosticSource>>([])
            : diagnostics.ListSourcesAsync(instanceId, ct);

    /// <inheritdoc />
    public Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request, CancellationToken ct = default) =>
        diagnostics is null
            ? Task.FromResult(new DiagnosticReport(
                EcosystemId,
                request.InstanceId,
                DateTimeOffset.UtcNow.ToString("O"),
                [],
                ["No Sunrise diagnostic adapter is installed."]))
            : diagnostics.DiagnoseAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request, CancellationToken ct = default) =>
        captures is null
            ? Task.FromResult<IReadOnlyList<CaptureRoot>>([])
            : captures.ListRootsAsync(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default) =>
        backups.DescribeBackupAsync(ct);

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default) =>
        backups.RestoreAsync(context, ct);

    /// <summary>The sections Sunrise fills: shared accounts, its own instance commands, mods, and
    /// launcher-managed build install and launch. Its instances stay game-owned, not platform
    /// instances, so the generic instance card is suppressed.</summary>
    internal static readonly GameCapabilities Capabilities = new()
    {
        UsesAccounts = true,
        HasMods = true,
        ManagesInstall = true,
        CanLaunch = true,
        SupervisesProcess = true,
        ExternalStores = [],
    };

    private static readonly string[] TargetCapabilities =
    [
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
        var status = await launcher.StatusAsync(ct).ConfigureAwait(false);
        var tag = InstalledTag(status);
        var prepared = IsPrepared(status, tag);
        var licensed = await sessions.CanProvideAsync(ct).ConfigureAwait(false);
        var ready = licensed && tag is not null && prepared;
        IReadOnlyList<ReadinessStep> steps =
        [
            new("Microsoft account", licensed,
                licensed ? null : SunriseNotices.LicenseCommand),
            new("Build installed", tag is not null,
                tag is null ? SetupCommand : null),
            new("Resources prepared", prepared,
                prepared ? null : tag is null ? SetupCommand : PrepareCommand(tag)),
            new("Ready to play", ready,
                ready ? null : !licensed ? SunriseNotices.LicenseCommand
                    : tag is null ? SetupCommand : PrepareCommand(tag)),
        ];
        var summary = !licensed
            ? "No Microsoft account that owns Minecraft: Java Edition"
            : ready
                ? "Ready to play"
                : tag is null
                    ? "No build installed"
                    : "Build installed but not prepared";
        var account = await sessions.SelectedAccountAsync(ct).ConfigureAwait(false);
        var next = NextCommand(status, licensed);
        var targets = status.Instances.Select(instance =>
        {
            var mods = SunriseMods.Read(instance.Home).Count;
            var facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kind"] = instance.Kind,
                ["version"] = instance.SunriseVersion,
                ["mods"] = mods.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            // Imported Java records belong to another runner, not the local Sunrise launcher.
            if (instance.Java is null)
                facts["launch.kind"] = SunrisePlugin.Kind;
            return new GameTarget(
                Id,
                DisplayName,
                instance.Id,
                instance.Name,
                GameTargetKind.Instance,
                GameTargetIsolation.Isolated,
                instance.SunriseVersion,
                mods,
                instance.Selected,
                Installed: tag is not null)
            {
                Detail = $"{instance.Kind} · {instance.SunriseVersion}",
                Facts = facts,
                Capabilities = TargetCapabilities,
                Rules = new GameTargetRules(CanCreate: true, CanDelete: true),
            };
        }).ToArray();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["notice"] = SunriseNotices.Unofficial,
        };
        if (await AccountHealthAsync(ct).ConfigureAwait(false) is { } health)
        {
            facts["accountHealth"] = health.State;
            facts["accountExpiry"] = health.ExpiryUtc?.ToString("O") ?? string.Empty;
            facts["accountRefreshable"] = health.CanRefresh ? "yes" : "no";
            if (!string.IsNullOrWhiteSpace(health.Next))
                facts["accountNext"] = health.Next!;
        }
        var contribution = new GameStatus(
            Id, DisplayName, ready, summary, steps, Prose(next))
        {
            Targets = targets,
            SelectedIdentity = account is null
                ? null
                : new LauncherIdentityView(
                    LauncherIdentityKinds.Account, account.Id, account.Username),
            NextCommand = next,
            Capabilities = Capabilities,
            OwningStore = null,
            Source = GameCardSources.Module,
            Kind = "game",
            Facts = facts,
            InstallState = tag is null
                ? LauncherGameInstallState.NotInstalled
                : LauncherGameInstallState.Installed,
            InstallDetail = tag,
        };
        var play = await GameStatusPlayProjection.ReadGameAsync(stats, Id, ct).ConfigureAwait(false);
        return GameStatusPlayProjection.Apply(contribution, play);
    }

    private async Task<AccountHealth?> AccountHealthAsync(CancellationToken ct)
    {
        if (accounts is not { } directory || broker is not { } sessionsBroker)
            return null;
        try
        {
            var account = await SunriseAccountSelection.SelectedAsync(directory, sessionsBroker, ct)
                .ConfigureAwait(false);
            return account is null
                ? null
                : sessionsBroker.GetHealth(account, SunriseAccountSelection.Capability);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Account health is display evidence; a broken provider must not hide the game.
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<GameTarget> SelectTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        if (state is null)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoSwitch,
                "This Sunrise composition has no writable instance state.");
        }
        var instance = await state.SelectAsync(targetId, ct).ConfigureAwait(false);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kind"] = instance.Kind,
            ["launch.kind"] = SunrisePlugin.Kind,
        };
        var target = new GameTarget(
            Id,
            DisplayName,
            instance.Id,
            instance.Name,
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            null,
            0,
            Active: true,
            Installed: true)
        {
            Detail = $"{instance.Kind} · selected",
            Facts = facts,
            Capabilities = TargetCapabilities,
            Rules = new GameTargetRules(CanCreate: true, CanDelete: true),
        };
        return await WithActivityAsync(target, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (state is null)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoCreate,
                "This Sunrise composition has no writable instance state.");
        }
        var instance = await state.CreateAsync(request.Name.Trim(), ct).ConfigureAwait(false);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kind"] = instance.Kind,
            ["launch.kind"] = SunrisePlugin.Kind,
        };
        var target = new GameTarget(
            Id,
            DisplayName,
            instance.Id,
            instance.Name,
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            null,
            0,
            Active: true,
            Installed: true)
        {
            Detail = $"{instance.Kind} · selected",
            Facts = facts,
            Capabilities = TargetCapabilities,
            Rules = new GameTargetRules(CanCreate: true, CanDelete: true),
        };
        return await WithActivityAsync(target, ct).ConfigureAwait(false);
    }

    private async Task<GameTarget> WithActivityAsync(GameTarget target, CancellationToken ct)
    {
        var play = await GameStatusPlayProjection.ReadGameAsync(stats, Id, ct).ConfigureAwait(false);
        if (play is null)
            return target;
        var status = new GameStatus(Id, DisplayName, false, string.Empty, [])
        {
            Targets = [target],
        };
        return GameStatusPlayProjection.Apply(status, play).Targets[0];
    }

    /// <inheritdoc />
    public async Task DeleteTargetAsync(string targetId, CancellationToken ct = default)
    {
        if (state is null)
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoDelete,
                "This Sunrise composition has no writable instance state.");
        }
        if (!await state.RemoveAsync(targetId, ct).ConfigureAwait(false))
        {
            throw new GameTargetException(
                GameTargetErrorCodes.NoTarget,
                $"Sunrise instance '{targetId}' does not exist.");
        }
    }

    /// <summary>The shortest command sequence that takes this local state to a first Play, as
    /// prose for text surfaces.</summary>
    internal static string ProseNextCommand(SunriseStatus status, bool onlineSession) =>
        Prose(NextCommand(status, onlineSession));

    /// <summary>The exact next command, one branch per first-run state. The route has no
    /// <c>rl</c> prefix so a surface can dispatch it without parsing prose.</summary>
    internal static LauncherNextCommand NextCommand(
        SunriseStatus status,
        bool onlineSession)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!onlineSession)
            return new LauncherNextCommand(
                "account login-capability", [SunriseAccountSelection.Capability]);
        var tag = InstalledTag(status);
        if (tag is null)
            return SetupTyped();
        return IsPrepared(status, tag)
            ? PlayTyped(onlineSession: true)
            : PrepareTyped(tag);
    }

    private static LauncherNextCommand SetupTyped() =>
        new("sunrise setup", ["--allow-network", "--allow-write"]);

    private static LauncherNextCommand PrepareTyped(string tag) =>
        new("sunrise prepare", ["--build", tag, "--allow-network", "--allow-write"]);

    private static LauncherNextCommand PlayTyped(bool onlineSession) =>
        onlineSession
            ? new LauncherNextCommand("sunrise play", ["--allow-launch"])
            : new LauncherNextCommand(
                "sunrise play", ["--offline", "--username", "NAME", "--allow-launch"]);

    private static string Prose(LauncherNextCommand command) =>
        "rl " + command.Route + " " + string.Join(' ', command.Arguments);

    /// <summary>The installed build Play would use, or null when nothing is installed. The selected
    /// build is the one Play resolves, so a stale selection never points at another folder.</summary>
    internal static string? InstalledTag(SunriseStatus status)
    {
        var installed = status.Versions.Entries
            .Where(version => version.Installed)
            .ToArray();
        if (installed.Length == 0)
            return null;
        var selected = status.Versions.Selected;
        if (string.IsNullOrWhiteSpace(selected))
            return installed[0].Tag;
        return installed
            .FirstOrDefault(version => string.Equals(
                version.Tag, selected, StringComparison.Ordinal))
            ?.Tag;
    }

    private static bool IsPrepared(SunriseStatus status, string? tag) =>
        tag is not null
        && status.Prepared
        && string.Equals(status.Versions.Selected, tag, StringComparison.Ordinal);

    private static string PrepareCommand(string tag) => Prose(PrepareTyped(tag));
}
