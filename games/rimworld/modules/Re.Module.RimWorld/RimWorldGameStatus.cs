using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>First-run facts read only from local install, configuration and mod files. The report
/// never fetches metadata, never launches the game and never writes.</summary>
internal sealed class RimWorldGameStatus(RimWorldWorkspace workspace)
    : IGameStatus, ISaveGame, ICaptureSource, IBackupGame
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
        ManagesLaunch = true,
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
        var summary = !status.Found
            ? "RimWorld was not found locally. Point the launcher at a GOG or direct install."
            : status.GameRunning
                ? $"{status.ModCount} mods installed, {status.ActiveCount} active; RimWorld is running"
                : $"{status.ModCount} mods installed, {status.ActiveCount} active; "
                    + $"game {status.GameVersion ?? "version unknown"}";
        return Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            status.Found,
            summary,
            steps,
            status.Next)
        {
            Capabilities = Capabilities,
            InstallState = status.Found
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = status.Found
                ? $"{status.InstallSource}: {status.GameDir}"
                : status.Detail,
        });
    }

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
