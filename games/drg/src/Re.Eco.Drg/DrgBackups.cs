using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>One retained integration pak that can be restored after a bad mod update.</summary>
public sealed record DrgBackup(
    string Id,
    string Profile,
    string Sha256,
    long Size,
    DateTimeOffset CreatedAt,
    string Path);

/// <summary>The result of restoring one backup.</summary>
public sealed record DrgRollbackResult(
    bool Restored,
    string Id,
    string Profile,
    DrgIntegrationState State,
    string Detail);

/// <summary>Keeps the previous <see cref="Keep"/> Rook-built <c>mods_P.pak</c> files beside the
/// launcher state, so a broken mod update can be reversed without rebuilding. Captures only a
/// pak inspected as Rook's own; foreign paks are never copied into the backup store.</summary>
public static class DrgBackups
{
    /// <summary>The number of retained backups.</summary>
    public const int Keep = 3;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    /// <summary>The backup directory.</summary>
    public static string Root(DrgLayout layout) => Path.Combine(layout.LauncherRoot, "backups");

    /// <summary>Captures the installed pak before a build replaces it. A duplicate of the newest
    /// backup is skipped. Failures are best-effort: a backup must not block an apply. A publish
    /// failure caused by a filesystem without hard-link support is reported through
    /// <paramref name="warnings"/> instead of silently stopping backups.</summary>
    public static void Capture(
        DrgLayout layout,
        DrgIntegrationState state,
        ICollection<string>? warnings = null)
    {
        if (!state.Installed || state.Kind is not (DrgIntegrationKind.Current or DrgIntegrationKind.Stale)
            || state.Path is not { } path || !File.Exists(path))
            return;
        try
        {
            var directory = Root(layout);
            var hash = state.Sha256 ?? AtomicFile.Sha256File(path);
            var existing = List(layout);
            if (existing.FirstOrDefault()?.Sha256 == hash)
                return;
            var id = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfff")
                + "-" + hash[..8];
            var target = Path.Combine(directory, id + ".pak");
            var targetJson = Path.Combine(directory, id + ".json");
            var targetRelative = DrgConfinement.Relative(layout.LauncherRoot, target);
            var targetJsonRelative = DrgConfinement.Relative(layout.LauncherRoot, targetJson);
            DrgConfinement.EnsureNoLinks(layout.LauncherRoot, targetRelative);
            DrgConfinement.EnsureNoLinks(layout.LauncherRoot, targetJsonRelative);
            using (var set = DrgConfinement.Files(layout.LauncherRoot))
            {
                using var source = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.SequentialScan);
                set.Write(
                    targetRelative,
                    source,
                    DrgConfinement.ExistingMode(path) ?? DrgConfinement.DefaultMode,
                    replace: false);
                var document = new DrgBackupDocument(
                    id, state.Profile ?? "unknown", hash, new FileInfo(path).Length,
                    DateTimeOffset.UtcNow);
                set.Write(
                    targetJsonRelative,
                    JsonSerializer.SerializeToUtf8Bytes(document, Json),
                    DrgConfinement.ExistingMode(targetJson) ?? DrgConfinement.DefaultMode);
                try
                {
                    set.Commit();
                }
                catch (IOException exception) when (!File.Exists(target))
                {
                    warnings?.Add(
                        "drg.backup.publish-failed: "
                        + $"could not publish '{target}'; the filesystem may not support hard links, "
                        + $"so backups are skipped: {exception.Message}");
                    return;
                }
            }
            DrgConfinement.CopyTimestamp(path, target);
            Prune(layout, Keep);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            // A backup is a safety net, not a reason to refuse a build.
        }
    }

    /// <summary>Lists retained backups newest first.</summary>
    public static IReadOnlyList<DrgBackup> List(DrgLayout layout) =>
        Read(Root(layout));

    private static IReadOnlyList<DrgBackup> Read(string directory)
    {
        if (!Directory.Exists(directory))
            return [];
        var result = new List<DrgBackup>();
        foreach (var sidecar in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var document = JsonSerializer.Deserialize<DrgBackupDocument>(
                    File.ReadAllText(sidecar), Json);
                if (document is null || !PathSafety.TryFileStem(document.Id, 128, out _))
                    continue;
                var pak = Path.Combine(directory, document.Id + ".pak");
                if (!PathSafety.IsWithin(directory, pak) || !File.Exists(pak))
                    continue;
                result.Add(new DrgBackup(
                    document.Id, document.Profile, document.Sha256, document.Size,
                    document.CreatedAt, pak));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                // An unreadable sidecar is ignored; doctor reports the backup count.
            }
        }
        return result.OrderByDescending(backup => backup.CreatedAt).ToArray();
    }

    /// <summary>Returns the newest backup, or the one named by id.</summary>
    public static DrgBackup? Find(DrgLayout layout, string? id)
    {
        var backups = List(layout);
        return id is null
            ? backups.FirstOrDefault()
            : backups.FirstOrDefault(backup =>
                string.Equals(backup.Id, id, StringComparison.Ordinal));
    }

    private static void Prune(DrgLayout layout, int keep)
    {
        var stale = Read(Root(layout))
            .Skip(keep)
            .ToArray();
        foreach (var backup in stale)
        {
            DrgConfinement.TryDeleteFile(layout.LauncherRoot, backup.Path);
            DrgConfinement.TryDeleteFile(
                layout.LauncherRoot, Path.ChangeExtension(backup.Path, ".json"));
        }
    }

    private sealed record DrgBackupDocument(
        string Id,
        string Profile,
        string Sha256,
        long Size,
        DateTimeOffset CreatedAt);
}
