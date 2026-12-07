using System.Globalization;
using Re.GameKit;
using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's one game contribution: first-run steps, install evidence and the module-owned
/// instances from a single local read. The module installs into the official layout without the
/// launcher, while updates remain an explicit reinstall or launcher action.</summary>
internal sealed class HytaleGameStatus(HytaleGame game, IPlayStats? stats = null)
    : IGameStatus, IBackupGame
{
    internal const string EcosystemId = "eco:hytale";

    private readonly HytaleMods _mods = new(game);
    private readonly HytaleWorlds _worlds = new(game);
    private readonly HytaleBackupGame _backups = new(game);

    /// <summary>What the module fills: a game-owned instance list, offline profiles rather than
    /// platform accounts, local mods, and a supervised local launch.</summary>
    internal static readonly GameCapabilities DeclaredCapabilities = new()
    {
        ContributesInstances = true,
        UsesAccounts = false,
        HasMods = true,
        ManagesInstall = true,
        ManagesLaunch = true,
        ExternalStore = "hytale",
    };

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "Hytale";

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
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var snapshot = Snapshot(status);
        Re.Product.GameStats? play = null;
        if (stats is not null)
        {
            try
            {
                play = await stats.GetGameAsync(EcosystemId, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Play-time is display evidence; a broken ledger must not hide the game.
            }
        }
        return new GameStatus(
            EcosystemId,
            DisplayName,
            snapshot.Ready,
            snapshot.Summary,
            snapshot.Steps,
            status.Next)
        {
            Instances = status.Instances
                .Select(instance => Instance(
                    instance,
                    status,
                    play?.Instances.FirstOrDefault(item =>
                        string.Equals(item.InstanceId, instance.Id, StringComparison.Ordinal))))
                .ToArray(),
            SelectedInstanceId = status.SelectedInstanceId,
            SelectedAccountId = status.SelectedProfileId,
            Capabilities = DeclaredCapabilities,
            InstallState = status.ClientInstalled
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = InstallDetail(status),
            InstallEvidence = Evidence(status),
        };
    }

    private LauncherInstanceView Instance(
        HytaleInstance instance,
        HytaleStatus status,
        PlayInstanceStats? stats) =>
        new(
            instance.Id,
            instance.Name,
            EcosystemId,
            instance.Build ?? instance.Branch,
            string.Equals(instance.Id, status.SelectedInstanceId, StringComparison.Ordinal),
            File.Exists(HytaleLayout.ClientExecutable(instance.GameDirectory)),
            PendingInstall: false,
            AccountId: status.SelectedProfileId)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["branch"] = instance.Branch,
                ["build"] = instance.Build ?? "latest",
                ["source"] = instance.Source,
                ["kind"] = instance.Kind,
                ["mods"] = _mods.List(instance).Count.ToString(CultureInfo.InvariantCulture),
                ["worlds"] = _worlds.List(instance).Count.ToString(CultureInfo.InvariantCulture),
                ["playtime"] = stats is null
                    ? Played(instance.PlayedSeconds)
                    : DisplayText.Playtime(stats.TotalSeconds),
                ["java"] = instance.JavaExecutable ?? "not found",
            },
        };

    private static (bool Ready, string Summary, IReadOnlyList<ReadinessStep> Steps) Snapshot(
        HytaleStatus status)
    {
        var instance = status.SelectedInstance;
        var profile = status.SelectedProfile;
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
            new("Offline profile selected", profile is not null,
                profile is not null ? null : "rl hytale profile create NAME"),
            new("Java 25 available", status.JavaFound,
                status.JavaFound ? null : "Install Java 25, or set one with rl hytale instance java"),
        };
        var ready = steps.All(step => step.Done);
        var summary = !status.ClientInstalled
            ? "Hytale was not found; run: rl hytale install --allow-download."
            : instance is null
                ? "Hytale found; register the game tree with rl hytale setup."
                : profile is null
                    ? "Instance ready; create an offline profile."
                    : !status.JavaFound
                        ? "Instance and profile ready; Java 25 was not found."
                        : status.Running
                            ? $"Running as {profile.Name}."
                            : $"Ready for offline play as {profile.Name}.";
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

    private static string Played(long seconds) => DisplayText.Playtime(seconds);
}
