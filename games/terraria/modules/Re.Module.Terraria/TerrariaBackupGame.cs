using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Classifies the shared Terraria data root. Worlds, players, tModLoader mods and local
/// configuration are personal content; diagnostic logs and the launcher cache are omitted. Steam
/// binaries and Workshop downloads stay with Steam and are never claimed.</summary>
internal sealed class TerrariaBackupGame(TerrariaGame game) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored installation.</summary>
    internal const string RestoreHint = "rl terraria status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("tModLoader-Logs", "diagnostic output, never personal state"),
        ("Logs", "diagnostic output, never personal state"),
        ("tModLoader/Logs", "diagnostic output, never personal state"),
        ("tModLoader/Cache", "generated tModLoader cache rebuilt on demand"),
        ("tModLoader/Mods/Cache", "generated mod cache rebuilt on demand"),
        ("Cache", "generated game cache rebuilt on demand"),
    ];

    /// <inheritdoc />
    public string GameId => TerrariaGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(game.Layout.DataRoot));
        if (!Directory.Exists(root))
            return Task.FromResult<IReadOnlyList<BackupSet>>([]);

        var items = new List<BackupItem>();
        AddTopLevel(items, root, Generated);
        AddTModLoader(items, root, Generated);

        return Task.FromResult<IReadOnlyList<BackupSet>>(
        [
            new BackupSet("state", "Terraria worlds, players and mods", root, items)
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

    private static void AddTopLevel(
        List<BackupItem> items,
        string root,
        IReadOnlyList<(string Name, string Reason)> generated)
    {
        var excluded = generated
            .Where(item => !item.Name.Contains('/', StringComparison.Ordinal))
            .ToDictionary(item => item.Name, item => item.Reason, StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entry);
            if (string.Equals(name, "tModLoader", StringComparison.Ordinal))
                continue;
            if (excluded.TryGetValue(name, out var reason))
                items.Add(new BackupItem(entry, BackupContentClass.Excluded, reason));
            else
                items.Add(new BackupItem(entry, BackupContentClass.LocalContent));
        }
    }

    private static void AddTModLoader(
        List<BackupItem> items,
        string root,
        IReadOnlyList<(string Name, string Reason)> generated)
    {
        var tmod = Path.Combine(root, "tModLoader");
        if (!Directory.Exists(tmod))
            return;

        var excluded = generated
            .Where(item => item.Name.StartsWith("tModLoader/", StringComparison.Ordinal))
            .ToDictionary(
                item => item.Name["tModLoader/".Length..],
                item => item.Reason,
                StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(tmod)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entry);
            if (excluded.TryGetValue(name, out var reason))
            {
                items.Add(new BackupItem(entry, BackupContentClass.Excluded, reason));
                continue;
            }
            if (!string.Equals(name, "Mods", StringComparison.Ordinal))
            {
                items.Add(new BackupItem(entry, BackupContentClass.LocalContent));
                continue;
            }

            foreach (var mod in Directory.EnumerateFileSystemEntries(entry)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                var modName = Path.GetFileName(mod);
                if (string.Equals(modName, "Cache", StringComparison.Ordinal)
                    || string.Equals(modName, "cache", StringComparison.Ordinal))
                {
                    items.Add(new BackupItem(
                        mod,
                        BackupContentClass.Excluded,
                        "generated mod cache rebuilt on demand"));
                }
                else
                {
                    items.Add(new BackupItem(mod, BackupContentClass.LocalContent));
                }
            }
        }
    }
}
