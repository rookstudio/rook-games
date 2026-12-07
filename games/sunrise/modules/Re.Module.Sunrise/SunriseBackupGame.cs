using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Classifies each Sunrise instance home: saves, screenshots, options, resource packs and
/// local mods are personal content; logs and crash reports are not. Installed builds, caches and
/// runtimes stay outside the sets because they are reinstallable launcher state.</summary>
internal sealed class SunriseBackupGame(SunriseLayout layout) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored installation.</summary>
    internal const string RestoreHint = "rl sunrise status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("logs", "diagnostic output, never personal state"),
        ("crash-reports", "diagnostic output, never personal state"),
        ("cache", "generated cache rebuilt by preparation"),
    ];

    /// <inheritdoc />
    public string GameId => SunriseGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sets = new List<BackupSet>();
        Add(sets, "default", "Sunrise", layout.GameHome, ct);
        if (Directory.Exists(layout.Instances))
        {
            foreach (var home in Directory.EnumerateDirectories(layout.Instances)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                Add(sets, Path.GetFileName(home), $"Sunrise {Path.GetFileName(home)}", home, ct);
            }
        }
        return Task.FromResult<IReadOnlyList<BackupSet>>(sets);
    }

    /// <inheritdoc />
    public Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(new BackupRestoreResult(0, 0, [], []));
    }

    private void Add(
        List<BackupSet> sets,
        string id,
        string displayName,
        string path,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
            return;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (sets.Any(set => string.Equals(set.Root, root, StringComparison.Ordinal)))
            return;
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
        sets.Add(new BackupSet(id, displayName, root, items)
        {
            RestoreHint = RestoreHint,
        });
    }
}
