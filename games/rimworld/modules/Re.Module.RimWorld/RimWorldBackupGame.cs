using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>Classifies RimWorld's per-user configuration tree and locally installed mods. The
/// configuration root owns saves, settings, scenarios and the active mod list; the game install
/// only contributes <c>Mods</c>, never official <c>Data</c> or generated files.</summary>
internal sealed class RimWorldBackupGame(RimWorldWorkspace workspace) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored installation.</summary>
    internal const string RestoreHint = "rl rimworld status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("Logs", "diagnostic output, never personal state"),
        ("Player.log", "diagnostic output, never personal state"),
        ("Player-prev.log", "diagnostic output, never personal state"),
        ("Crashes", "crash dumps, never personal state"),
    ];

    /// <inheritdoc />
    public string GameId => RimWorldGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var install = workspace.ResolveInstall();
        var sets = new List<BackupSet>();
        var config = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install.ConfigDir));
        if (Directory.Exists(config))
        {
            var items = new List<BackupItem>();
            AddTopLevel(items, config, Generated);
            sets.Add(new BackupSet(
                "config",
                "RimWorld saves and configuration",
                config,
                items)
            {
                RestoreHint = RestoreHint,
            });
        }

        if (install.GameDir is { } gameDir)
        {
            var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
            var mods = Path.Combine(game, "Mods");
            if (Directory.Exists(mods)
                && !string.Equals(game, config, StringComparison.Ordinal))
            {
                sets.Add(new BackupSet(
                    "install",
                    "RimWorld local mods",
                    game,
                    [new BackupItem(mods, BackupContentClass.LocalContent)])
                {
                    RestoreHint = RestoreHint,
                });
            }
        }

        return Task.FromResult<IReadOnlyList<BackupSet>>(sets);
    }

    private static void AddTopLevel(
        List<BackupItem> items,
        string root,
        IReadOnlyList<(string Name, string Reason)> generated)
    {
        var excluded = generated.ToDictionary(item => item.Name, item => item.Reason, StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entry);
            if (excluded.TryGetValue(name, out var reason))
                items.Add(new BackupItem(entry, BackupContentClass.Excluded, reason));
            else
                items.Add(new BackupItem(entry, BackupContentClass.LocalContent));
        }
    }

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(new BackupRestoreResult(0, 0, [], []));
    }
}
