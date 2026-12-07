using System.Globalization;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>Classifies Deep Rock Galactic's launcher state for a platform backup. Profiles and the
/// mod library live under one launcher root; paks whose mod.io identity and digest are known travel
/// as remote content, and everything else is local. The provider reads local state only and never
/// writes.</summary>
internal sealed class DrgBackupGame
{
    /// <summary>The single backup set's id.</summary>
    internal const string SetId = "state";

    /// <summary>The display name shown by the platform.</summary>
    internal const string SetName = "DRG profiles and mod library";

    /// <summary>One command that finishes a restore by rebuilding the installed mod pak.</summary>
    internal const string RestoreHint = "rl drg mods apply --allow-write";

    private readonly DrgLayout _layout;

    internal DrgBackupGame(DrgLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <summary>Builds the backup set from the current profile documents. An unreadable profile
    /// throws so the platform refuses a backup that would silently omit state.</summary>
    internal IReadOnlyList<BackupSet> Describe()
    {
        if (!Directory.Exists(_layout.LauncherRoot))
            return [];

        var names = ProfileNames();
        if (names.Count == 0)
            return [];

        var profiles = new DrgProfiles(_layout);
        var cache = DrgModIoCache.Load(Path.Combine(_layout.CacheRoot, "modio-files.json"));
        var items = new List<BackupItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new List<string>();

        foreach (var name in names)
        {
            var document = profiles.Read(name);
            foreach (var mod in document.Mods)
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!seen.Add(path))
                    continue;
                items.Add(Classify(name, mod, path, cache, warnings));
            }
        }

        foreach (var name in names)
            AddIfPresent(items, _layout.ProfileFile(name), BackupContentClass.Metadata);
        AddIfPresent(items, _layout.ActiveProfileFile, BackupContentClass.Metadata);
        AddIfPresent(
            items,
            Path.Combine(_layout.CacheRoot, "modio-files.json"),
            BackupContentClass.Metadata);

        AddExcluded(items, _layout.BuildRoot, "derived integration paks rebuilt from profiles");
        AddExcluded(items, DrgBackups.Root(_layout), "rollback copies of a previous mods_P.pak");

        return
        [
            new BackupSet(SetId, SetName, _layout.LauncherRoot, items)
            {
                RestoreHint = RestoreHint,
                Warnings = warnings,
            },
        ];
    }

    private IReadOnlyList<string> ProfileNames()
    {
        if (!Directory.Exists(_layout.ProfilesRoot))
            return [];
        var names = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(_layout.ProfilesRoot)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (PathSafety.TryFileStem(name, 64, out _)
                && File.Exists(_layout.ProfileFile(name)))
            {
                names.Add(name);
            }
        }
        return names;
    }

    private static BackupItem Classify(
        string profile,
        DrgProfileMod mod,
        string path,
        DrgModIoCache cache,
        List<string> warnings)
    {
        var pinned = mod.ModIoModId is not null && mod.ModIoFileId is not null;
        var locator = pinned
            ? "modio:" + mod.ModIoModId!.Value.ToString(CultureInfo.InvariantCulture)
                + "/" + mod.ModIoFileId!.Value.ToString(CultureInfo.InvariantCulture)
            : null;

        if (!File.Exists(path))
        {
            if (pinned)
            {
                return new BackupItem(
                    path,
                    BackupContentClass.RemoteContent,
                    $"not present locally; re-fetch {locator} at restore",
                    new BackupRemoteArtifact(locator!, mod.Sha256));
            }
            throw new FileNotFoundException(
                $"Profile '{profile}' mod '{mod.Name}' is missing from the library.", path);
        }

        var actual = AtomicFile.Sha256File(path);
        if (!string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Profile '{profile}' mod '{mod.Name}' differs from its recorded digest "
                + $"(expected {Prefix(mod.Sha256)}, actual {Prefix(actual)}); after restore run "
                + $"`{RestoreHint}` and repair the profile if needed.");
            return new BackupItem(
                path,
                BackupContentClass.LocalContent,
                $"content differs from the recorded digest (expected {Prefix(mod.Sha256)}, "
                + $"actual {Prefix(actual)})");
        }

        if (!pinned)
        {
            return new BackupItem(
                path,
                BackupContentClass.LocalContent,
                "no mod.io identity; the pak is not reproducible from a publisher");
        }

        if (cache.Find(mod.ModIoModId!.Value, mod.ModIoFileId!.Value) is not { } cached)
        {
            warnings.Add(
                $"Profile '{profile}' mod '{mod.Name}' is pinned to {locator}, but the mod.io cache "
                + "has no entry for it; a restore will re-fetch it and may need the catalogue.");
            return new BackupItem(
                path,
                BackupContentClass.RemoteContent,
                "mod.io cache entry is missing; re-fetch the pinned artifact",
                new BackupRemoteArtifact(locator!, actual));
        }

        if (!string.Equals(cached.Sha256, actual, StringComparison.OrdinalIgnoreCase))
        {
            return new BackupItem(
                path,
                BackupContentClass.LocalContent,
                $"mod.io cache maps {locator} to {Prefix(cached.Sha256)} but the library file is "
                + $"{Prefix(actual)}");
        }

        return new BackupItem(
            path,
            BackupContentClass.RemoteContent,
            Remote: new BackupRemoteArtifact(locator!, actual));
    }

    private static void AddIfPresent(
        List<BackupItem> items,
        string path,
        BackupContentClass contentClass)
    {
        if (File.Exists(path))
            items.Add(new BackupItem(path, contentClass));
    }

    private static void AddExcluded(List<BackupItem> items, string path, string reason) =>
        items.Add(new BackupItem(path, BackupContentClass.Excluded, reason));

    private static string Prefix(string hash) => hash[..Math.Min(12, hash.Length)] + "…";
}
