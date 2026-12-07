using Re.Eco.SS14;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>Classifies Space Station 14's launcher root. Robust engines, content bundles, module
/// archives and caches are reproducible downloads; only local configuration and small state that
/// is not already in the product database are claimed.</summary>
internal sealed class SS14BackupGame(SS14Game game) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored installation.</summary>
    internal const string RestoreHint = "rl ss14 status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("cache", "downloaded metadata and archives rebuilt from the hubs"),
        ("engines", "Robust engines rebuilt from the signed build manifest"),
        ("modules", "Robust modules rebuilt from the signed module manifest"),
        ("client", "extracted client content rebuilt from a server bundle"),
        ("content.db", "server content index rebuilt from a server bundle"),
    ];

    /// <inheritdoc />
    public string GameId => SS14GameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.Root));
        if (!Directory.Exists(root))
            return Task.FromResult<IReadOnlyList<BackupSet>>([]);

        var items = new List<BackupItem>();
        var excluded = Generated.ToDictionary(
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
        return Task.FromResult<IReadOnlyList<BackupSet>>(
        [
            new BackupSet("state", "Space Station 14 local configuration", root, items)
            {
                RestoreHint = RestoreHint,
            },
        ]);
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
