using Re.Eco.Valheim;
using Re.Product;

namespace Re.Module.Valheim;

/// <summary>Classifies IronGate's per-user data directory: worlds, characters and local
/// configuration. BepInEx profiles already live under the launcher data root, and generated game
/// files stay outside the set. The provider reads local paths only and never writes.</summary>
internal sealed class ValheimBackupGame(ValheimLayout layout) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored installation.</summary>
    internal const string RestoreHint = "rl valheim status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("logs", "diagnostic output, never personal state"),
        ("Logs", "diagnostic output, never personal state"),
        ("Player.log", "diagnostic output, never personal state"),
        ("Player-prev.log", "diagnostic output, never personal state"),
    ];

    /// <inheritdoc />
    public string GameId => ValheimGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(layout.GameDataRoot));
        if (!Directory.Exists(root))
            return Task.FromResult<IReadOnlyList<BackupSet>>([]);

        var items = new List<BackupItem>();
        AddTopLevel(items, root, Generated);
        return Task.FromResult<IReadOnlyList<BackupSet>>(
        [
            new BackupSet("state", "Valheim worlds and characters", root, items)
            {
                RestoreHint = RestoreHint,
            },
        ]);
    }

    private static void AddTopLevel(
        List<BackupItem> items,
        string root,
        IReadOnlyList<(string Name, string Reason)> generated)
    {
        var excluded = generated.ToDictionary(
            item => item.Name, item => item.Reason, StringComparer.Ordinal);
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
