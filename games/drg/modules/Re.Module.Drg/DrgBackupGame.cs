using System.Globalization;
using System.Net.Http;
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
    private readonly HttpClient? _http;
    private readonly string? _token;

    internal DrgBackupGame(DrgLayout layout, HttpClient? http = null, string? token = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _http = http;
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
    }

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
        var cache = DrgModIoCache.Load(
            Path.Combine(_layout.CacheRoot, "modio-files.json"), _layout.LauncherRoot);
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

    /// <summary>Re-fetches every remote item into its restored library path and repairs profile
    /// hashes when the archive carried modified bytes.</summary>
    public async Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fetched = 0;
        var warnings = new List<string>();
        var failures = new List<string>();
        var remote = context.Sets
            .SelectMany(set => set.Items)
            .Where(item => item.Class == BackupContentClass.RemoteContent
                && !item.Bundled
                && item.Remote is not null)
            .ToArray();
        if (remote.Length > 0)
        {
            if (_http is null)
            {
                throw new InvalidOperationException(
                    "DRG backup restore needs an HTTP client to re-fetch mod.io content.");
            }
            var client = new DrgModIoClient(_http, _token);
            var fetcher = new DrgModFetcher(_layout, client, _http);
            foreach (var item in remote)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await FetchAsync(item, client, fetcher, ct).ConfigureAwait(false))
                        fetched++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failures.Add($"{item.SourcePath}: {exception.Message}");
                }
            }
        }

        var repaired = RepairProfiles(warnings);
        return new BackupRestoreResult(repaired, fetched, warnings, failures);
    }

    private async Task<bool> FetchAsync(
        BackupRestoreItem item,
        DrgModIoClient client,
        DrgModFetcher fetcher,
        CancellationToken ct)
    {
        var remote = item.Remote
            ?? throw new InvalidOperationException("A remote backup item has no locator.");
        if (File.Exists(item.SourcePath)
            && string.Equals(
                AtomicFile.Sha256File(item.SourcePath), remote.Sha256,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var link = ResolveLocator(remote.Locator)
            ?? throw new InvalidDataException(
                $"Remote locator '{remote.Locator}' has no usable mod.io slug.");
        var resolution = await client.ResolveAsync(link, ct).ConfigureAwait(false);
        if (link.FileId is { } fileId && resolution.Main.FileId != fileId)
        {
            throw new InvalidDataException(
                $"mod.io resolved file {resolution.Main.FileId}, expected {fileId}.");
        }
        using var source = await fetcher.FetchModIoAsync(
                resolution.Main,
                null,
                isDependency: false,
                resolution.Warnings,
                [],
                ct)
            .ConfigureAwait(false);
        var actual = AtomicFile.Sha256File(source.PakPath);
        if (!string.Equals(actual, remote.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Fetched '{source.Name}' has SHA-256 {Prefix(actual)}, expected "
                + $"{Prefix(remote.Sha256)}.");
        }
        var destination = Path.GetFullPath(item.SourcePath);
        if (!PathSafety.IsWithin(_layout.LibraryRoot, destination))
        {
            throw new PathSafetyException(
                $"Remote backup item '{destination}' is outside the mod library "
                + $"'{_layout.LibraryRoot}'.");
        }
        var relative = DrgConfinement.Relative(_layout.LauncherRoot, destination);
        DrgConfinement.CopyFile(_layout.LauncherRoot, relative, source.PakPath, replace: true);
        return true;
    }

    /// <summary>Fixes profile hashes for bytes restored under an older recorded digest and moves
    /// the file to its content-addressed name. Returns how many profile entries changed.</summary>
    private int RepairProfiles(List<string> warnings)
    {
        var repaired = 0;
        var profiles = new DrgProfiles(_layout);
        using var mutation = profiles.Lock();
        foreach (var name in ProfileNames())
        {
            var document = profiles.Read(name);
            var changed = false;
            var mods = new List<DrgProfileMod>(document.Mods.Count);
            foreach (var mod in document.Mods)
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    warnings.Add(
                        $"Profile '{name}' mod '{mod.Name}' has no library file after restore.");
                    mods.Add(mod);
                    continue;
                }
                var actual = AtomicFile.Sha256File(path);
                if (string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    mods.Add(mod);
                    continue;
                }
                var target = _layout.LibraryFile(actual);
                if (!File.Exists(target))
                    DrgConfinement.MoveFile(_layout.LauncherRoot, path, target);
                else
                    DrgConfinement.DeleteFile(_layout.LauncherRoot, path);
                mods.Add(mod with { Sha256 = actual, Size = new FileInfo(target).Length });
                changed = true;
                repaired++;
            }
            if (changed)
                profiles.Save(document with { Mods = mods });
        }
        return repaired;
    }

    private static DrgModIoLink? ResolveLocator(string locator)
    {
        var value = locator.Trim();
        if (value.StartsWith("modio:", StringComparison.OrdinalIgnoreCase))
            value = value["modio:".Length..];
        var parts = value.Split(':');
        if (parts.Length == 2
            && long.TryParse(parts[1].Split('/')[0], out var modId)
            && long.TryParse(parts[1].Contains('/') ? parts[1].Split('/')[1] : null, out var fileId))
        {
            return new DrgModIoLink(parts[0], modId, fileId);
        }
        if (parts.Length == 1 && parts[0].Contains('/'))
        {
            var ids = parts[0].Split('/');
            if (ids.Length == 2
                && long.TryParse(ids[0], out var legacyMod)
                && long.TryParse(ids[1], out var legacyFile))
            {
                return new DrgModIoLink("mod", legacyMod, legacyFile);
            }
        }
        return null;
    }

    private static string Prefix(string hash) => hash[..Math.Min(12, hash.Length)] + "…";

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
        var nameId = DrgModIoLink.TryParse(mod.Url, out var page)
            ? page.NameId
            : "mod";
        var locator = pinned
            ? "modio:" + nameId + ":" + mod.ModIoModId!.Value.ToString(CultureInfo.InvariantCulture)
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


}
