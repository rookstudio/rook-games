using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's first-run status, read from the same local state the product commands use.
/// The platform renders this without knowing which game produced it.</summary>
internal sealed class SunriseGameStatus(
    ISunriseLauncher launcher,
    ISunriseSessionSource sessions,
    SunriseBackupGame backups) : IGameStatus, IBackupGame
{
    internal const string EcosystemId = "eco:sunrise";

    /// <summary>The shortest command that installs and prepares a build in one step.</summary>
    internal const string SetupCommand = "rl sunrise setup --allow-network --allow-write";

    /// <summary>Play with an online session.</summary>
    internal const string PlayCommand = "rl sunrise play --allow-launch";

    /// <summary>Play without an online session; the player name is a placeholder.</summary>
    internal const string OfflinePlayCommand =
        "rl sunrise play --offline --username NAME --allow-launch";

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Sunrise";

    /// <inheritdoc />
    public string GameId => Id;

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
        ManagesLaunch = true,
    };

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await launcher.StatusAsync(ct).ConfigureAwait(false);
        var tag = InstalledTag(status);
        var prepared = IsPrepared(status, tag);
        var ready = tag is not null && prepared;
        var online = await sessions.CanProvideAsync(ct).ConfigureAwait(false);
        IReadOnlyList<ReadinessStep> steps =
        [
            new("Build installed", tag is not null,
                tag is null ? SetupCommand : null),
            new("Resources prepared", prepared,
                prepared ? null : tag is null ? SetupCommand : PrepareCommand(tag)),
            new("Ready to play", ready,
                ready ? null : tag is null ? SetupCommand : PrepareCommand(tag)),
        ];
        var summary = ready
            ? "Ready to play"
            : tag is null
                ? "No build installed"
                : "Build installed but not prepared";
        return new GameStatus(
            Id, DisplayName, ready, summary, steps, NextCommand(status, online))
        {
            Capabilities = Capabilities,
            InstallState = tag is null
                ? LauncherGameInstallState.NotInstalled
                : LauncherGameInstallState.Installed,
            InstallDetail = tag,
        };
    }

    /// <summary>The shortest command sequence that takes this local state to a first Play.</summary>
    internal static string NextCommand(SunriseStatus status, bool onlineSession)
    {
        ArgumentNullException.ThrowIfNull(status);
        var tag = InstalledTag(status);
        if (tag is null)
            return SetupCommand;
        return IsPrepared(status, tag)
            ? onlineSession ? PlayCommand : OfflinePlayCommand
            : PrepareCommand(tag);
    }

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

    private static string PrepareCommand(string tag) =>
        $"rl sunrise prepare --build {tag} --allow-network --allow-write";
}
