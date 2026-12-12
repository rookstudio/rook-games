using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Classifies each Hytale instance's <c>UserData</c> for a platform backup. Mods, worlds
/// and configuration are local content; client binaries and assets stay outside the set because
/// the installer owns them. The provider reads the durable instance list only and never writes.</summary>
internal sealed class HytaleBackupGame(HytaleGame game) : IBackupGame
{
    /// <summary>The command a person runs to inspect a restored instance.</summary>
    internal const string RestoreHint = "rl hytale status";

    private static readonly (string Name, string Reason)[] Generated =
    [
        ("Logs", "diagnostic output, never personal state"),
        ("CrashReports", "diagnostic output, never personal state"),
        ("Crashes", "diagnostic output, never personal state"),
        ("cache", "generated cache rebuilt by the client"),
        ("CachedPlayerSkins", "regenerable skin cache"),
        ("CachedAvatarPreviews", "regenerable avatar cache"),
    ];

    /// <inheritdoc />
    public string GameId => HytaleGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<BackupSet>> DescribeBackupAsync(
        CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var sets = new List<BackupSet>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var instance in document.Instances)
        {
            ct.ThrowIfCancellationRequested();
            var root = instance.UserDataDirectory;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!seen.Add(root))
                continue;

            var items = new List<BackupItem>();
            AddTopLevel(items, root, Generated);

            sets.Add(new BackupSet(
                instance.Id,
                $"Hytale instance {instance.Name}",
                root,
                items)
            {
                RestoreHint = RestoreHint,
            });
        }
        return sets;
    }

    private static void AddTopLevel(
        List<BackupItem> items,
        string root,
        IReadOnlyList<(string Name, string Reason)> generated)
    {
        var excluded = generated.ToDictionary(
            item => item.Name,
            item => item.Reason,
            StringComparer.OrdinalIgnoreCase);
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
