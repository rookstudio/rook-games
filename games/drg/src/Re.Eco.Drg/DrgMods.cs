using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>The DRG mod library and the profile entries that point into it. Sources are local
/// <c>.pak</c>/<c>.zip</c> files, direct HTTP(S) URLs, or DRG mod.io catalogue links. A mod.io link
/// resolves through the public web API the mod.io site uses, so no account or token is needed, and
/// the mod's declared dependencies are added with it.</summary>
public sealed class DrgMods
{
    /// <summary>The largest single download or pak this loader accepts.</summary>
    public const long MaxSourceBytes = 2L * 1024 * 1024 * 1024;

    private readonly DrgLayout _layout;
    private readonly DrgProfiles _profiles;
    private readonly DrgIntegrator _integrator;
    private readonly HttpClient _http;
    private readonly DrgModIoClient _modIo;
    private readonly IProgress<DrgTransferProgress>? _progress;
    private readonly Func<bool> _isGameRunning;

    /// <summary>Creates the library over a layout, its profiles, the integrator and an HTTP client.</summary>
    public DrgMods(
        DrgLayout layout,
        DrgProfiles profiles,
        DrgIntegrator integrator,
        HttpClient http,
        Func<bool>? isGameRunning = null,
        string? modIoToken = null,
        IProgress<DrgTransferProgress>? progress = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _integrator = integrator ?? throw new ArgumentNullException(nameof(integrator));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _modIo = new DrgModIoClient(_http, modIoToken);
        _progress = progress;
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
    }

    /// <summary>The layout these mods belong to.</summary>
    public DrgLayout Layout => _layout;

    /// <summary>Adds sources to the active profile. Pak bytes are stored once by SHA-256; every
    /// source is validated before any library blob is written, so a bad second source cannot leave
    /// a half-added profile.</summary>
    public async Task<DrgModAddResult> AddAsync(
        IReadOnlyList<DrgModSource> sources,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
            throw new ArgumentException("At least one mod source is required.", nameof(sources));
        using var mutation = _profiles.Lock();
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var added = new List<DrgProfileMod>();
        var warnings = new List<string>();
        var names = document.Mods.Select(mod => mod.Name).ToHashSet(StringComparer.Ordinal);
        var modIds = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .GroupBy(mod => mod.ModIoModId!.Value)
            .ToDictionary(group => group.Key, group => group.First().Name);
        var staged = new List<(DrgProfileMod Entry, FetchedSource Fetched)>();
        var adoptions = new List<(string Name, DrgProfileMod Entry)>();
        var fetchedSources = new List<FetchedSource>();
        try
        {
            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                var fetchedList = await FetchAsync(
                    source,
                    allowNetwork,
                    id => modIds.TryGetValue(id, out var existingName) ? existingName : null,
                    ct).ConfigureAwait(false);
                fetchedSources.AddRange(fetchedList);
                foreach (var fetched in fetchedList)
                {
                    var info = DrgPak.Inspect(fetched.PakPath);
                    var name = NameFor(
                        fetched.IsDependency ? null : source.Name, fetched, info.Sha256);
                    if (fetched.IsDependency)
                    {
                        if (fetched.ModIo is { } dependency
                            && modIds.TryGetValue(dependency.ModId, out var existing))
                        {
                            warnings.Add(
                                $"Dependency '{existing}' is already in profile '{active}'; skipped.");
                            continue;
                        }
                        if (names.Contains(name))
                        {
                            var existingEntry = document.Mods.FirstOrDefault(mod =>
                                string.Equals(mod.Name, name, StringComparison.Ordinal));
                            if (existingEntry is not null
                                && existingEntry.ModIoModId is null
                                && string.Equals(existingEntry.Sha256, info.Sha256,
                                    StringComparison.Ordinal))
                            {
                                var adopted = existingEntry with
                                {
                                    Enabled = true,
                                    Source = fetched.Url ?? existingEntry.Source,
                                    Url = fetched.Url ?? existingEntry.Url,
                                    ModIoModId = fetched.ModIo?.ModId,
                                    ModIoFileId = fetched.ModIo?.FileId,
                                    ModIoVersion = fetched.ModIo?.Version,
                                    ModIoDependencies = fetched.ModIoDependencies,
                                };
                                adoptions.Add((existingEntry.Name, adopted));
                                if (fetched.ModIo is { } adoptedIdentity)
                                    modIds[adoptedIdentity.ModId] = existingEntry.Name;
                                warnings.Add(
                                    $"Adopted existing pak '{existingEntry.Name}' as the mod.io dependency.");
                                continue;
                            }
                            name = DisambiguateDependencyName(
                                names, name, fetched, info.Sha256);
                        }
                    }
                    else if (fetched.ModIo is { } modIo
                        && modIds.TryGetValue(modIo.ModId, out var existing))
                    {
                        throw new InvalidOperationException(
                            $"mod.io mod '{modIo.Name}' is already in profile '{active}' as "
                            + $"'{existing}'.");
                    }
                    if (!names.Add(name))
                    {
                        throw new InvalidOperationException(
                            $"A mod named '{name}' is already in profile '{active}'. Pass --name to add "
                            + "a second copy under a different name.");
                    }
                    if (fetched.ModIo is { } identity)
                        modIds[identity.ModId] = name;
                    var entry = new DrgProfileMod(
                        name,
                        true,
                        info.Sha256,
                        info.Size,
                        fetched.IsDependency ? fetched.Url ?? source.Value : source.Value,
                        fetched.Url,
                        info.PakVersion,
                        info.MountPoint,
                        info.InitSpacerig,
                        info.InitCave,
                        DateTimeOffset.UtcNow,
                        fetched.ModIo?.ModId,
                        fetched.ModIo?.FileId,
                        fetched.ModIo?.Version,
                        fetched.ModIoDependencies);
                    staged.Add((entry, fetched));
                    warnings.AddRange(fetched.Warnings);
                    warnings.AddRange(info.Warnings ?? []);
                }
            }

            var working = document.Mods.ToList();
            foreach (var (existingName, adopted) in adoptions)
            {
                var index = working.FindIndex(mod =>
                    string.Equals(mod.Name, existingName, StringComparison.Ordinal));
                if (index >= 0)
                    working[index] = adopted;
            }
            foreach (var (entry, fetched) in staged)
            {
                StoreInLibrary(fetched.PakPath, entry.Sha256);
                working.Add(entry);
                added.Add(entry);
            }
            _profiles.Save(document with { Mods = working });
            return new DrgModAddResult(added, warnings);
        }
        finally
        {
            foreach (var fetched in fetchedSources)
                fetched.Dispose();
        }
    }

    /// <summary>Lists the active profile's entries and a fast audit. Read-only: an absent
    /// active-profile pointer is reported, not created.</summary>
    public DrgModsViewResult List()
    {
        var (active, document) = ActiveReadOnly();
        return Listing(active, document);
    }

    /// <summary>Checks every profile entry against its recorded SHA-256. Read-only.</summary>
    public DrgVerifyReport Verify()
    {
        var (_, document) = ActiveReadOnly();
        var entries = new List<DrgVerifyEntry>();
        if (document is null)
            return new DrgVerifyReport(0, 0, entries);
        foreach (var mod in document.Mods)
        {
            var path = _layout.LibraryFile(mod.Sha256);
            if (!File.Exists(path))
            {
                entries.Add(new DrgVerifyEntry(mod.Name, false, "library file is missing"));
                continue;
            }
            try
            {
                var actual = AtomicFile.Sha256File(path);
                entries.Add(string.Equals(actual, mod.Sha256, StringComparison.Ordinal)
                    ? new DrgVerifyEntry(mod.Name, true, "ok")
                    : new DrgVerifyEntry(
                        mod.Name, false, $"SHA-256 is {actual[..12]}…, expected {mod.Sha256[..12]}…"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                entries.Add(new DrgVerifyEntry(mod.Name, false, exception.Message));
            }
        }
        return new DrgVerifyReport(entries.Count, entries.Count(entry => !entry.Ok), entries);
    }

    /// <summary>Audits the active profile without changing it.</summary>
    public DrgAuditReport Audit(bool includeBase = false, bool deep = false, CancellationToken ct = default)
    {
        var (active, document) = ActiveReadOnly();
        if (document is null)
        {
            return new DrgAuditReport(active, [], [], [new DrgIssue(
                "drg-profile-missing",
                DrgIssueSeverity.Info,
                $"No profile named '{active}' exists yet.",
                [],
                Fix: "rl drg profiles create default")]);
        }
        return DrgAudit.Analyze(_layout, document, includeBase, deep, ct);
    }

    private (string Active, DrgProfileDocument? Document) ActiveReadOnly()
    {
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        return (active, _profiles.TryRead(active));
    }

    private DrgModsViewResult Listing(string active, DrgProfileDocument? document)
    {
        if (document is null)
        {
            return new DrgModsViewResult([], active, _integrator.Inspect(active));
        }
        var audit = DrgAudit.Analyze(_layout, document);
        var byName = audit.Mods.ToDictionary(mod => mod.Name, StringComparer.Ordinal);
        var mods = document.Mods
            .Select((mod, index) =>
            {
                byName.TryGetValue(mod.Name, out var found);
                return new DrgInstalledMod(
                    mod.Name,
                    mod.Enabled,
                    index,
                    mod.Size,
                    mod.Sha256,
                    mod.Source,
                    mod.Url,
                    mod.PakVersion,
                    found?.Entries ?? 0,
                    found?.Issues ?? 0,
                    found?.Conflicts ?? 0,
                    found?.HasAssetRegistry ?? false,
                    mod.ModIoModId,
                    mod.ModIoFileId,
                    mod.ModIoVersion,
                    mod.ModIoDependencies);
            })
            .ToArray();
        return new DrgModsViewResult(mods, active, _integrator.Inspect(active))
        {
            Audit = audit,
        };
    }

    /// <summary>Enables or disables entries by name. Enabling a mod.io mod also enables the
    /// dependencies recorded on it; disabling never changes other entries.</summary>
    public DrgModsViewResult SetEnabled(IReadOnlyCollection<string> names, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(names);
        using var mutation = _profiles.Lock();
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = document.Mods
            .Select(mod => wanted.Contains(mod.Name) ? mod with { Enabled = enabled } : mod)
            .ToList();
        if (enabled)
        {
            var byModId = updated
                .Where(mod => mod.ModIoModId is not null)
                .GroupBy(mod => mod.ModIoModId!.Value)
                .ToDictionary(group => group.Key, group => group.First());
            var enabledNames = updated
                .Where(mod => mod.Enabled)
                .Select(mod => mod.Name)
                .ToHashSet(StringComparer.Ordinal);
            var visited = new HashSet<long>();
            var seeds = updated
                .Where(mod => mod.Enabled && wanted.Contains(mod.Name))
                .ToArray();
            foreach (var seed in seeds)
            {
                if (seed.ModIoModId is { } seedId)
                    visited.Add(seedId);
            }
            var queue = new Queue<DrgProfileMod>(seeds);
            while (queue.Count > 0)
            {
                foreach (var dependencyId in queue.Dequeue().Dependencies)
                {
                    if (!byModId.TryGetValue(dependencyId, out var dependency)
                        || !visited.Add(dependencyId))
                    {
                        continue;
                    }
                    enabledNames.Add(dependency.Name);
                    queue.Enqueue(dependency);
                }
            }
            updated = updated
                .Select(mod => enabledNames.Contains(mod.Name) ? mod with { Enabled = true } : mod)
                .ToList();
        }
        _profiles.Save(document with { Mods = updated });
        return List();
    }

    /// <summary>Removes profile entries by name. Library files stay for other profiles.</summary>
    public DrgModsViewResult Remove(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        using var mutation = _profiles.Lock();
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = document.Mods.Where(mod => !wanted.Contains(mod.Name)).ToList();
        if (updated.Count == document.Mods.Count)
            throw new InvalidOperationException("None of the named mods are in the active profile.");
        _profiles.Save(document with { Mods = updated });
        return List();
    }

    /// <summary>Moves the named entries to the front in the given order (first wins conflicts).</summary>
    public DrgModsViewResult MoveToFront(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
            throw new InvalidOperationException("No mods were named.");
        if (names.Any(name => string.Equals(name, "all", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("'all' is not a load order; name the mods explicitly.");
        using var mutation = _profiles.Lock();
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var ordered = new List<DrgProfileMod>(document.Mods.Count);
        foreach (var name in names)
        {
            var entry = document.Mods.FirstOrDefault(mod => string.Equals(
                mod.Name, name, StringComparison.Ordinal));
            if (entry is not null && !ordered.Any(existing => existing.Name == entry.Name))
                ordered.Add(entry);
        }
        ordered.AddRange(document.Mods.Where(mod => !wanted.Contains(mod.Name)));
        _profiles.Save(document with { Mods = ordered });
        return List();
    }

    /// <summary>Re-downloads URL-backed entries and updates changed library content.</summary>
    public async Task<DrgModAddResult> RefreshAsync(
        IReadOnlyCollection<string> names,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        using var mutation = _profiles.Lock();
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var wanted = Expand(document, names);
        var updated = new List<DrgProfileMod>();
        var unchanged = new List<string>();
        var warnings = new List<string>();
        var working = document.Mods.ToList();
        for (var index = 0; index < working.Count; index++)
        {
            var mod = working[index];
            if (!wanted.Contains(mod.Name))
                continue;
            if (string.IsNullOrWhiteSpace(mod.Url))
            {
                warnings.Add($"'{mod.Name}' is a local pak and has no URL to update.");
                unchanged.Add(mod.Name);
                continue;
            }
            if (!Uri.TryCreate(mod.Url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                warnings.Add($"'{mod.Name}' has no usable URL; it was not updated.");
                continue;
            }
            DrgModIoResolution? resolved = null;
            if (DrgModIoLink.TryParse(mod.Url, out var link))
            {
                if (!allowNetwork)
                {
                    throw new InvalidOperationException(
                        "Downloading a mod requires --allow-network.");
                }
                resolved = await _modIo.ResolveAsync(link, ct).ConfigureAwait(false);
                foreach (var dependency in resolved.Dependencies)
                {
                    if (working.Any(existing => existing.ModIoModId == dependency.ModId))
                        continue;
                    ct.ThrowIfCancellationRequested();
                    using var depFetched = await FetchModIoAsync(
                        dependency,
                        null,
                        isDependency: true,
                        [],
                        DirectDependencies(resolved, dependency.ModId),
                        ct).ConfigureAwait(false);
                    var depInfo = DrgPak.Inspect(depFetched.PakPath);
                    var depName = NameFor(null, depFetched, depInfo.Sha256);
                    if (working.Any(existing => existing.Name == depName))
                    {
                        depName = DisambiguateDependencyName(
                            working.Select(existing => existing.Name)
                                .ToHashSet(StringComparer.Ordinal),
                            depName,
                            depFetched,
                            depInfo.Sha256);
                    }
                    var shouldEnable = mod.Enabled
                        || working.Any(existing => existing.Enabled
                            && existing.Dependencies.Contains(dependency.ModId));
                    StoreInLibrary(depFetched.PakPath, depInfo.Sha256);
                    var depEntry = new DrgProfileMod(
                        depName,
                        shouldEnable,
                        depInfo.Sha256,
                        depInfo.Size,
                        depFetched.Url ?? dependency.PageUrl,
                        depFetched.Url,
                        depInfo.PakVersion,
                        depInfo.MountPoint,
                        depInfo.InitSpacerig,
                        depInfo.InitCave,
                        DateTimeOffset.UtcNow,
                        dependency.ModId,
                        dependency.FileId,
                        dependency.Version,
                        DirectDependencies(resolved, dependency.ModId));
                    working.Add(depEntry);
                    updated.Add(depEntry);
                    warnings.AddRange(depFetched.Warnings);
                    warnings.Add($"Installed dependency '{depName}'.");
                }
                var library = _layout.LibraryFile(mod.Sha256);
                if (mod.ModIoFileId == resolved.Main.FileId
                    && File.Exists(library)
                    && new FileInfo(library).Length == mod.Size)
                {
                    warnings.AddRange(resolved.Warnings);
                    var dependencies = DirectDependencies(resolved, resolved.Main.ModId);
                    if (!dependencies.SequenceEqual(mod.Dependencies)
                        || !string.Equals(mod.ModIoVersion, resolved.Main.Version,
                            StringComparison.Ordinal))
                    {
                        working[index] = mod with
                        {
                            ModIoModId = resolved.Main.ModId,
                            ModIoFileId = resolved.Main.FileId,
                            ModIoVersion = resolved.Main.Version,
                            ModIoDependencies = dependencies,
                        };
                    }
                    unchanged.Add(mod.Name);
                    continue;
                }
            }
            using var fetched = resolved is null
                ? await FetchUriAsync(mod.Url, allowNetwork, ct).ConfigureAwait(false)
                : await FetchModIoAsync(
                    resolved.Main,
                    null,
                    isDependency: false,
                    resolved.Warnings,
                    DirectDependencies(resolved, resolved.Main.ModId),
                    ct).ConfigureAwait(false);
            var info = DrgPak.Inspect(fetched.PakPath);
            warnings.AddRange(fetched.Warnings);
            warnings.AddRange(info.Warnings ?? []);
            if (string.Equals(info.Sha256, mod.Sha256, StringComparison.Ordinal))
            {
                if (fetched.ModIo is { } current)
                {
                    working[index] = mod with
                    {
                        ModIoModId = current.ModId,
                        ModIoFileId = current.FileId,
                        ModIoVersion = current.Version,
                        ModIoDependencies = fetched.ModIoDependencies,
                    };
                }
                unchanged.Add(mod.Name);
                continue;
            }
            StoreInLibrary(fetched.PakPath, info.Sha256);
            var replacement = mod with
            {
                Sha256 = info.Sha256,
                Size = info.Size,
                PakVersion = info.PakVersion,
                MountPoint = info.MountPoint,
                InitSpacerig = info.InitSpacerig,
                InitCave = info.InitCave,
                AddedAt = DateTimeOffset.UtcNow,
                ModIoModId = fetched.ModIo?.ModId ?? mod.ModIoModId,
                ModIoFileId = fetched.ModIo?.FileId ?? mod.ModIoFileId,
                ModIoVersion = fetched.ModIo?.Version ?? mod.ModIoVersion,
                ModIoDependencies = fetched.ModIo is not null
                    ? fetched.ModIoDependencies
                    : mod.ModIoDependencies,
            };
            working[index] = replacement;
            updated.Add(replacement);
        }
        _profiles.Save(document with { Mods = working });
        return new DrgModAddResult(updated, warnings) { Unchanged = unchanged };
    }

    /// <summary>Compares every mod.io-backed entry with its catalogue file without downloading
    /// content. A pinned <c>#&lt;mod&gt;/&lt;file&gt;</c> link is compared with that pinned file.</summary>
    public async Task<DrgModsViewResult> CheckUpdatesAsync(
        bool allowNetwork,
        CancellationToken ct)
    {
        var (active, document) = ActiveReadOnly();
        var entries = new List<DrgModIoUpdateEntry>();
        var warnings = new List<string>();
        if (document is not null)
        {
            var modIoMods = document.Mods
                .Where(mod => DrgModIoLink.TryParse(mod.Url, out _))
                .ToArray();
            if (modIoMods.Length > 0 && !allowNetwork)
            {
                throw new InvalidOperationException(
                    "Checking mod.io updates requires --allow-network.");
            }
            foreach (var mod in modIoMods)
            {
                ct.ThrowIfCancellationRequested();
                DrgModIoLink.TryParse(mod.Url!, out var link);
                try
                {
                    var resolved = await _modIo.ResolveAsync(link, ct).ConfigureAwait(false);
                    warnings.AddRange(resolved.Warnings);
                    var latest = resolved.Main;
                    var available = mod.ModIoFileId != latest.FileId;
                    entries.Add(new DrgModIoUpdateEntry(
                        mod.Name,
                        available,
                        mod.ModIoFileId,
                        latest.FileId,
                        mod.ModIoVersion,
                        latest.Version,
                        mod.ModIoFileId is null
                            ? "no mod.io file id recorded yet; run: rl drg mods update " + mod.Name
                            : available
                                ? "a different mod.io file is published; run: rl drg mods update "
                                  + mod.Name
                                : "up to date"));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    warnings.Add($"{mod.Name}: {exception.Message}");
                }
            }
        }
        var listing = Listing(active, document);
        return listing with
        {
            Updates = new DrgModIoUpdateReport(
                entries.Count,
                entries.Count(entry => entry.UpdateAvailable),
                entries,
                warnings),
        };
    }

    /// <summary>Removes library paks that no profile references and prunes the mod.io file cache.
    /// A profile that cannot be read aborts the pass: deleting a blob a malformed profile still
    /// references would be unrecoverable.</summary>
    public DrgGcReport Gc(bool dryRun)
    {
        using var mutation = _profiles.Lock();
        var references = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var summary in _profiles.List())
        {
            DrgProfileDocument document;
            try
            {
                document = _profiles.Read(summary.Name);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or System.Text.Json.JsonException)
            {
                throw new InvalidOperationException(
                    $"Profile '{summary.Name}' cannot be read; refusing to delete library files. "
                    + exception.Message);
            }
            foreach (var mod in document.Mods)
            {
                if (!references.TryGetValue(mod.Sha256, out var profiles))
                    references[mod.Sha256] = profiles = [];
                profiles.Add(summary.Name);
            }
        }

        var files = new List<DrgGcFile>();
        var removed = new List<DrgGcFile>();
        var warnings = new List<string>();
        var orphanedBytes = 0L;
        if (Directory.Exists(_layout.LibraryRoot))
        {
            foreach (var path in Directory.EnumerateFiles(_layout.LibraryRoot, "*.pak")
                .OrderBy(path => path, StringComparer.Ordinal))
            {
                var sha256 = Path.GetFileNameWithoutExtension(path);
                if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
                {
                    warnings.Add($"Skipped unrecognized library file '{path}'.");
                    continue;
                }
                var size = new FileInfo(path).Length;
                var profiles = references.TryGetValue(sha256, out var owners)
                    ? owners
                    : [];
                var entry = new DrgGcFile(sha256, size, profiles);
                files.Add(entry);
                if (profiles.Count > 0)
                    continue;
                orphanedBytes += size;
                if (dryRun)
                {
                    removed.Add(entry);
                    continue;
                }
                try
                {
                    File.Delete(path);
                    removed.Add(entry);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                    warnings.Add($"Could not delete '{path}': {exception.Message}");
                }
            }
        }

        if (!dryRun)
        {
            var live = references.Keys.ToHashSet(StringComparer.Ordinal);
            var pruned = DrgModIoCache
                .Load(Path.Combine(_layout.CacheRoot, "modio-files.json"))
                .Prune(live);
            if (pruned > 0)
                warnings.Add($"Pruned {pruned} stale mod.io cache entry/entries.");
        }

        var orphaned = files.Count(file => file.Profiles.Count == 0);
        return new DrgGcReport(
            files.Count,
            files.Count - orphaned,
            orphaned,
            orphanedBytes,
            dryRun,
            removed,
            warnings);
    }

    /// <summary>Builds and installs the active profile as <c>mods_P.pak</c>.</summary>
    public async Task<DrgApplyResult> ApplyAsync(bool force, CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Deep Rock Galactic is running. Close it before installing mods.");
        }
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new InvalidOperationException(
                $"Profile '{active}' has no enabled mods. Enable at least one, or use "
                + "'rl drg mods uninstall' to remove the integration.");
        var audit = DrgAudit.Analyze(_layout, document);
        if (audit.ErrorCount > 0)
        {
            throw new InvalidOperationException(
                $"Profile '{active}' has {audit.ErrorCount} audit error(s): "
                + string.Join("; ", audit.Issues
                    .Where(issue => issue.Severity == DrgIssueSeverity.Error)
                    .Select(issue => issue.Message))
                + " Run: rl drg mods lint");
        }
        foreach (var mod in enabled)
        {
            if (!File.Exists(_layout.LibraryFile(mod.Sha256)))
            {
                throw new InvalidOperationException(
                    $"The library file for '{mod.Name}' is missing. Re-add the mod or run "
                    + "'rl drg mods update --allow-network'.");
            }
        }
        var applied = await _integrator.ApplyAsync(active, enabled, force, ct).ConfigureAwait(false);
        var warnings = audit.Issues
            .Where(issue => issue.Severity == DrgIssueSeverity.Warning)
            .Select(issue => issue.Message)
            .Concat(applied.Warnings)
            .ToArray();
        return applied with { Warnings = warnings };
    }

    /// <summary>Lists retained integration backups newest first.</summary>
    public IReadOnlyList<DrgBackup> Backups() => DrgBackups.List(_layout);

    /// <summary>Restores the newest backup, or the one named by id, with Rook's bundled hook.</summary>
    public async Task<DrgRollbackResult> RollbackAsync(string? id, CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Deep Rock Galactic is running. Close it before restoring a backup.");
        }
        using var mutation = _profiles.Lock();
        var backup = DrgBackups.Find(_layout, id)
            ?? throw new InvalidOperationException(
                id is null ? "No integration backups are available." : $"No backup '{id}' exists.");
        var destination = _layout.ModsPak
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        var actual = AtomicFile.Sha256File(backup.Path);
        if (!string.Equals(actual, backup.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException($"Backup '{backup.Id}' is corrupt.");
        var hook = DrgMintHook.Plan(_layout, force: false);
        using (var files = new AtomicFileSet())
        {
            await files.CopyFromAsync(destination, backup.Path, ct: ct).ConfigureAwait(false);
            if (hook.Install)
                await files.WriteAsync(hook.Path, hook.Payload, ct: ct).ConfigureAwait(false);
            files.Commit();
        }
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        return new DrgRollbackResult(
            true,
            backup.Id,
            backup.Profile,
            _integrator.Inspect(active),
            $"Restored backup '{backup.Id}' from {backup.CreatedAt:u}.");
    }

    /// <summary>Removes the Rook-built integration pak.</summary>
    public DrgUninstallResult Uninstall(bool force)
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Deep Rock Galactic is running. Close it before removing mods.");
        }
        return _integrator.Uninstall(force);
    }

    /// <summary>Reads the active profile and returns the enabled entries paired with their files.</summary>
    public IReadOnlyList<(DrgProfileMod Mod, string Path)> EnabledFiles(string profile)
    {
        var document = _profiles.Read(profile);
        return document.Mods
            .Where(mod => mod.Enabled)
            .Select(mod =>
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException(
                        $"The library file for '{mod.Name}' is missing ({path}).");
                }
                return (mod, path);
            })
            .ToArray();
    }

    private static HashSet<string> Expand(
        DrgProfileDocument document,
        IReadOnlyCollection<string> names)
    {
        if (names.Count == 0)
            throw new InvalidOperationException("No mods were named.");
        var all = document.Mods.Select(mod => mod.Name).ToArray();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
            {
                wanted.UnionWith(all);
                continue;
            }
            if (!all.Contains(name, StringComparer.Ordinal))
                throw new InvalidOperationException($"No mod named '{name}' is in the active profile.");
            wanted.Add(name);
        }
        return wanted;
    }

    private async Task<IReadOnlyList<FetchedSource>> FetchAsync(
        DrgModSource source,
        bool allowNetwork,
        Func<long, string?> existingMod,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var value = source.Value.Trim();
        if (value.Length == 0)
            throw new ArgumentException("A mod source cannot be empty.", nameof(source));
        if (DrgModIoLink.TryParse(value, out var modIo))
        {
            if (!allowNetwork)
            {
                throw new InvalidOperationException(
                    "Downloading a mod requires --allow-network.");
            }
            var resolved = await _modIo.ResolveAsync(modIo, ct).ConfigureAwait(false);
            if (existingMod(resolved.Main.ModId) is { } existing)
            {
                throw new InvalidOperationException(
                    $"mod.io mod '{resolved.Main.Name}' is already in profile '{_profiles.ActiveName ?? DrgProfiles.DefaultName}' as "
                    + $"'{existing}'.");
            }
            var fetched = new List<FetchedSource>(resolved.Dependencies.Count + 1);
            try
            {
                fetched.Add(await FetchModIoAsync(
                    resolved.Main,
                    source.Name,
                    isDependency: false,
                    resolved.Warnings,
                    DirectDependencies(resolved, resolved.Main.ModId),
                    ct).ConfigureAwait(false));
                foreach (var dependency in resolved.Dependencies)
                {
                    fetched.Add(await FetchModIoAsync(
                        dependency,
                        null,
                        isDependency: true,
                        [],
                        DirectDependencies(resolved, dependency.ModId),
                        ct).ConfigureAwait(false));
                }
                return fetched;
            }
            catch
            {
                foreach (var item in fetched)
                    item.Dispose();
                throw;
            }
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            if (DrgModIoLink.IsHost(uri))
            {
                throw new InvalidOperationException(
                    "Only Deep Rock Galactic mod.io catalogue links are supported; the link must "
                    + "look like https://mod.io/g/drg/m/<slug>.");
            }
            return [await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false)];
        }
        var path = Path.GetFullPath(value);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Mod source '{value}' does not exist.", path);
        if (new FileInfo(path).Length > MaxSourceBytes)
            throw new InvalidOperationException($"Mod source '{value}' is larger than 2 GiB.");
        return [await MaterializeAsync(path, null, ct).ConfigureAwait(false)];
    }

    private async Task<FetchedSource> FetchUriAsync(
        string value,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (DrgModIoLink.TryParse(value, out var modIo))
        {
            if (!allowNetwork)
            {
                throw new InvalidOperationException(
                    "Downloading a mod requires --allow-network.");
            }
            var resolved = await _modIo.ResolveAsync(modIo, ct).ConfigureAwait(false);
            return await FetchModIoAsync(
                resolved.Main,
                null,
                isDependency: false,
                resolved.Warnings,
                DirectDependencies(resolved, resolved.Main.ModId),
                ct).ConfigureAwait(false);
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || DrgModIoLink.IsHost(uri))
        {
            throw new InvalidOperationException($"'{value}' is not a usable download URL.");
        }
        return await FetchUrlAsync(uri, allowNetwork, ct).ConfigureAwait(false);
    }

    private static IReadOnlyList<long> DirectDependencies(
        DrgModIoResolution resolved,
        long modId) =>
        resolved.DependencyGraph.TryGetValue(modId, out var direct) ? direct : [];

    private async Task<FetchedSource> FetchModIoAsync(
        DrgModIoFile file,
        string? requestedName,
        bool isDependency,
        IReadOnlyList<string> extraWarnings,
        IReadOnlyList<long> dependencies,
        CancellationToken ct)
    {
        if (file.Size > MaxSourceBytes)
            throw new InvalidOperationException($"'{file.ProfileName}' is larger than 2 GiB.");
        Directory.CreateDirectory(_layout.CacheRoot);
        var temporary = Path.Combine(_layout.CacheRoot, "download-" + Guid.NewGuid().ToString("n"));
        var warnings = new List<string>(extraWarnings);
        var cache = DrgModIoCache.Load(Path.Combine(_layout.CacheRoot, "modio-files.json"));
        if (cache.Find(file.ModId, file.FileId) is { } cached)
        {
            var cachedPath = _layout.LibraryFile(cached.Sha256);
            if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length == cached.Size)
            {
                return new FetchedSource(
                    cachedPath,
                    file.PageUrl,
                    file.FileName,
                    warnings,
                    requestedName ?? file.ProfileName,
                    isDependency,
                    file,
                    dependencies,
                    ownsPath: false);
            }
        }
        try
        {
            await DownloadAsync(
                new Uri(file.DownloadUrl), temporary, file.ProfileName, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(file.Md5))
            {
                await using var stream = new FileStream(
                    temporary, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var actual = Convert.ToHexString(
                    await MD5.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
                if (!string.Equals(actual, file.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"mod.io file '{file.FileName}' failed its MD5 check "
                        + $"(expected {file.Md5}, got {actual}).");
                }
            }
            var materialized = await MaterializeAsync(
                temporary,
                file.PageUrl,
                ct,
                file.FileName,
                warnings,
                requestedName ?? file.ProfileName,
                isDependency,
                file,
                dependencies).ConfigureAwait(false);
            try
            {
                var info = DrgPak.Inspect(materialized.PakPath);
                cache.Record(file, info.Sha256, info.Size);
            }
            catch (Exception exception) when (exception is DrgPakException
                or IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                // Add/update inspects the same pak and reports the failure with its own context.
            }
            return materialized;
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task<FetchedSource> FetchUrlAsync(
        Uri uri,
        bool allowNetwork,
        CancellationToken ct)
    {
        if (!allowNetwork)
            throw new InvalidOperationException("Downloading a mod requires --allow-network.");
        Directory.CreateDirectory(_layout.CacheRoot);
        var temporary = Path.Combine(_layout.CacheRoot, "download-" + Guid.NewGuid().ToString("n"));
        var warnings = new List<string>();
        try
        {
            await DownloadAsync(uri, temporary, Path.GetFileName(uri.LocalPath), ct)
                .ConfigureAwait(false);
            return await MaterializeAsync(
                temporary,
                uri.ToString(),
                ct,
                Path.GetFileName(uri.LocalPath),
                warnings).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task DownloadAsync(
        Uri uri,
        string destination,
        string item,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Rook", "1.0"));
            var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (DrgHttpRetry.ShouldRetry(response, attempt))
            {
                var delay = DrgHttpRetry.Delay(response, attempt);
                response.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }
            using (response)
            {
                await WriteDownloadAsync(response, uri, destination, item, ct)
                    .ConfigureAwait(false);
            }
            return;
        }
    }

    private async Task WriteDownloadAsync(
        HttpResponseMessage response,
        Uri uri,
        string destination,
        string item,
        CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} from {uri}.");
        }
        if (response.Content.Headers.ContentLength is > MaxSourceBytes)
            throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
        var expected = response.Content.Headers.ContentLength ?? 0;
        long reported = 0;
        _progress?.Report(new DrgTransferProgress("drg.mod.download", item, 0, expected));
        long total = 0;
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxSourceBytes)
                    throw new InvalidOperationException($"'{uri}' is larger than 2 GiB.");
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                if (_progress is not null
                    && (total - reported >= 1024 * 1024 || (expected > 0 && total >= expected)))
                {
                    _progress.Report(new DrgTransferProgress(
                        "drg.mod.download", item, total, expected));
                    reported = total;
                }
            }
        }
        _progress?.Report(new DrgTransferProgress("drg.mod.download", item, total, expected));
    }

    private async Task<FetchedSource> MaterializeAsync(
        string path,
        string? url,
        CancellationToken ct,
        string? downloadedName = null,
        List<string>? warnings = null,
        string? displayName = null,
        bool isDependency = false,
        DrgModIoFile? modIo = null,
        IReadOnlyList<long>? modIoDependencies = null)
    {
        warnings ??= [];
        Directory.CreateDirectory(_layout.CacheRoot);
        var limits = new ArchiveLimits
        {
            MaxTotalBytes = MaxSourceBytes,
            MaxEntryBytes = MaxSourceBytes,
        };
        if (await IsZipAsync(path, ct).ConfigureAwait(false))
        {
            IReadOnlyList<ArchiveEntryInfo> entries;
            try
            {
                entries = await Archives.ListAsync(path, limits, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            var paks = entries.Where(entry => !entry.IsDirectory
                && entry.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (paks.Length == 0)
                throw new InvalidDataException("The zip archive contains no .pak file.");
            if (paks.Length > 1)
                warnings.Add($"The zip archive contains {paks.Length} paks; using '{paks[0].Path}'.");
            var scratch = Path.Combine(_layout.CacheRoot, "extract-" + Guid.NewGuid().ToString("n"));
            var temporary = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
            try
            {
                await Archives.ExtractAsync(path, scratch, limits, ct: ct).ConfigureAwait(false);
                var relative = paks[0].Path
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar);
                var extracted = Path.Combine(scratch, relative);
                if (!File.Exists(extracted))
                    throw new InvalidDataException(
                        $"The archive entry '{paks[0].Path}' was not extracted.");
                File.Move(extracted, temporary);
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            finally
            {
                TryDeleteDirectory(scratch);
            }
            return new FetchedSource(
                temporary,
                url,
                Path.GetFileNameWithoutExtension(downloadedName ?? path) + ".pak",
                warnings,
                displayName,
                isDependency,
                modIo,
                modIoDependencies);
        }
        var copy = Path.Combine(_layout.CacheRoot, "source-" + Guid.NewGuid().ToString("n") + ".pak");
        try
        {
            await CopyAsync(path, copy, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(copy);
            throw;
        }
        return new FetchedSource(
            copy,
            url,
            downloadedName ?? Path.GetFileName(path),
            warnings,
            displayName,
            isDependency,
            modIo,
            modIoDependencies);
    }

    private void StoreInLibrary(string source, string sha256)
    {
        Directory.CreateDirectory(_layout.LibraryRoot);
        var destination = _layout.LibraryFile(sha256);
        if (File.Exists(destination))
            return;
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("n");
        try
        {
            File.Copy(source, temporary);
            try
            {
                File.Move(temporary, destination);
            }
            catch (IOException) when (File.Exists(destination))
            {
                // Another process stored the same content first; the library is content-addressed.
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static string DisambiguateDependencyName(
        IReadOnlySet<string> names,
        string name,
        FetchedSource fetched,
        string sha256)
    {
        for (var index = 1; ; index++)
        {
            var suffix = index == 1 ? " (mod.io)" : $" (mod.io {index})";
            var stem = name.Length + suffix.Length > 80
                ? name[..(80 - suffix.Length)].TrimEnd()
                : name;
            var candidate = stem + suffix;
            if (!names.Contains(candidate))
                return NameFor(candidate, fetched, sha256);
        }
    }

    private static string NameFor(string? requested, FetchedSource fetched, string sha256)
    {
        var name = requested;
        if (string.IsNullOrWhiteSpace(name))
            name = fetched.DisplayName;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileNameWithoutExtension(fetched.Name);
            if (string.IsNullOrWhiteSpace(name))
                name = "mod-" + sha256[..12];
        }
        name = name.Trim();
        if (!PathSafety.TryFileStem(name, 80, out var reason))
            throw new InvalidOperationException($"Invalid mod name '{name}': {reason}");
        if (name.Contains(',', StringComparison.Ordinal))
            throw new InvalidOperationException(
                "A mod name cannot contain a comma; the command grammar uses it as a separator.");
        if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("'all' is reserved for profile commands.");
        return name;
    }

    private static async Task<bool> IsZipAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var header = new byte[2];
        var read = await stream.ReadAsync(header, ct).ConfigureAwait(false);
        return read == 2 && header[0] == 0x50 && header[1] == 0x4B;
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await input.CopyToAsync(output, 81920, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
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
            // Best effort; the download result is the useful diagnostic.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; cache cleanup must not mask the source result.
        }
    }

    private sealed class FetchedSource(
        string pakPath,
        string? url,
        string name,
        IReadOnlyList<string> warnings,
        string? displayName = null,
        bool isDependency = false,
        DrgModIoFile? modIo = null,
        IReadOnlyList<long>? modIoDependencies = null,
        bool ownsPath = true) : IDisposable
    {
        public string PakPath { get; } = pakPath;

        public string? Url { get; } = url;

        public string Name { get; } = name;

        public string? DisplayName { get; } = displayName;

        public bool IsDependency { get; } = isDependency;

        public DrgModIoFile? ModIo { get; } = modIo;

        public IReadOnlyList<long> ModIoDependencies { get; } = modIoDependencies ?? [];

        public IReadOnlyList<string> Warnings { get; } = warnings;

        public void Dispose()
        {
            if (ownsPath)
                TryDelete(PakPath);
        }
    }
}
