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

/// <summary>Keeps the previous few Rook-built <c>mods_P.pak</c> files beside the launcher state,
/// so a broken mod update can be reversed without rebuilding. Captures only a pak inspected as
/// Rook's own; foreign paks are never copied into the backup store.</summary>
public static class DrgBackups
{
    /// <summary>The number of retained backups.</summary>
    public const int Keep = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    /// <summary>The backup directory.</summary>
    public static string Root(DrgLayout layout) => Path.Combine(layout.LauncherRoot, "backups");

    /// <summary>Captures the installed pak before a build replaces it. A duplicate of the newest
    /// backup is skipped. Failures are best-effort: a backup must not block an apply.</summary>
    public static void Capture(DrgLayout layout, DrgIntegrationState state)
    {
        if (!state.Installed || state.Kind is not (DrgIntegrationKind.Current or DrgIntegrationKind.Stale)
            || state.Path is not { } path || !File.Exists(path))
            return;
        try
        {
            var directory = Root(layout);
            Directory.CreateDirectory(directory);
            var hash = state.Sha256 ?? AtomicFile.Sha256File(path);
            var existing = List(layout);
            if (existing.FirstOrDefault()?.Sha256 == hash)
                return;
            var id = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfff")
                + "-" + hash[..8];
            var target = Path.Combine(directory, id + ".pak");
            File.Copy(path, target, overwrite: false);
            var document = new DrgBackupDocument(
                id, state.Profile ?? "unknown", hash, new FileInfo(target).Length,
                DateTimeOffset.UtcNow);
            AtomicFile.WriteJson(
                Path.Combine(directory, id + ".json"), document, Json);
            Prune(directory, Keep);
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

    private static void Prune(string directory, int keep)
    {
        var stale = Read(directory)
            .Skip(keep)
            .ToArray();
        foreach (var backup in stale)
        {
            TryDelete(backup.Path);
            TryDelete(Path.ChangeExtension(backup.Path, ".json"));
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    private sealed record DrgBackupDocument(
        string Id,
        string Profile,
        string Sha256,
        long Size,
        DateTimeOffset CreatedAt);
}
