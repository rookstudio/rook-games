using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>The DRG mod library and the profile entries that point into it. Sources are local
/// <c>.pak</c>/<c>.zip</c> files, direct HTTP(S) URLs, or DRG mod.io catalogue links. A mod.io link
/// resolves through the public web API the mod.io site uses, so no account or token is needed, and
/// the mod's declared dependencies are added with it.</summary>
public sealed class DrgMods
{
    private readonly DrgLayout _layout;
    private readonly DrgProfiles _profiles;
    private readonly DrgIntegrator _integrator;
    private readonly DrgModIoClient _modIo;
    private readonly DrgModFetcher _fetcher;
    private readonly IDrgPakCodec? _codec;
    private readonly Func<bool> _isGameRunning;

    /// <summary>Creates the library over a layout, its profiles, the integrator and an HTTP client.
    /// The pak codec defaults to the integrator's seam; without one pak operations fail closed.</summary>
    public DrgMods(
        DrgLayout layout,
        DrgProfiles profiles,
        DrgIntegrator integrator,
        HttpClient http,
        Func<bool>? isGameRunning = null,
        IDrgPakCodec? codec = null,
        IProgress<DrgTransferProgress>? progress = null,
        Func<string, bool, CancellationToken, Task<DrgApplyResult>>? applyOverride = null,
        Func<bool, CancellationToken, Task<DrgUninstallResult>>? uninstallOverride = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _integrator = integrator ?? throw new ArgumentNullException(nameof(integrator));
        _codec = codec ?? integrator.Codec;
        _modIo = new DrgModIoClient(http);
        _fetcher = new DrgModFetcher(_layout, _modIo, http, _codec, progress);
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
        _applyOverride = applyOverride;
        _uninstallOverride = uninstallOverride;
    }

    private readonly Func<string, bool, CancellationToken, Task<DrgApplyResult>>? _applyOverride;
    private readonly Func<bool, CancellationToken, Task<DrgUninstallResult>>? _uninstallOverride;

    /// <summary>The layout these mods belong to.</summary>
    public DrgLayout Layout => _layout;

    /// <summary>True when a DRG client is visible, so <c>mods_P.pak</c> cannot be rebuilt.</summary>
    public bool IsGameRunning => _isGameRunning();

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
        var codec = DrgPak.RequireCodec(_codec);
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var added = new List<DrgProfileMod>();
        var warnings = new List<string>();
        var names = document.Mods.Select(mod => mod.Name).ToHashSet(StringComparer.Ordinal);
        var modIds = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .GroupBy(mod => mod.ModIoModId!.Value)
            .ToDictionary(group => group.Key, group => group.First().Name);
        var staged = new List<(DrgProfileMod Entry, DrgFetchedSource Fetched)>();
        var adoptions = new List<(string Name, DrgProfileMod Entry)>();
        var fetchedSources = new List<DrgFetchedSource>();
        try
        {
            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                var fetchedList = await _fetcher.FetchAsync(
                    source,
                    allowNetwork,
                    id => modIds.TryGetValue(id, out var existingName) ? existingName : null,
                    active,
                    ct).ConfigureAwait(false);
                fetchedSources.AddRange(fetchedList);
                foreach (var fetched in fetchedList)
                {
                    var info = await DrgPak.InspectAsync(
                        codec, _layout, fetched.PakPath, ct: ct).ConfigureAwait(false);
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
    public async Task<DrgModsViewResult> ListAsync(CancellationToken ct = default)
    {
        var (active, document) = ActiveReadOnly();
        return await ListingAsync(active, document, ct).ConfigureAwait(false);
    }

    /// <summary>Searches the public DRG mod.io catalogue. Discovery metadata only: it downloads
    /// nothing and changes no profile.</summary>
    public Task<IReadOnlyList<DrgModIoHit>> SearchAsync(
        string query,
        int limit,
        int offset,
        CancellationToken ct = default) =>
        _modIo.SearchAsync(query, limit, offset, ct);

    /// <summary>Resolves one mod.io source or catalogue link to its exact file and dependency
    /// closure without downloading or changing a profile.</summary>
    public Task<DrgModIoResolution> ResolveAsync(string source, CancellationToken ct = default)
    {
        if (!DrgModIoLink.TryParse(source, out var link))
        {
            throw new InvalidOperationException(
                $"'{source}' is not a Deep Rock Galactic mod.io catalogue link.");
        }
        return _modIo.ResolveAsync(link, ct);
    }

    /// <summary>Resolves an already-parsed link, including a file pin that has no mod id yet.</summary>
    public Task<DrgModIoResolution> ResolveAsync(
        DrgModIoLink link,
        CancellationToken ct = default) =>
        _modIo.ResolveAsync(link, ct);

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
    public async Task<DrgAuditReport> AuditAsync(
        bool includeBase = false,
        bool deep = false,
        CancellationToken ct = default)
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
        return await DrgAudit.AnalyzeAsync(
            _layout, _codec, document, includeBase, deep, ct).ConfigureAwait(false);
    }

    private (string Active, DrgProfileDocument? Document) ActiveReadOnly()
    {
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        return (active, _profiles.TryRead(active));
    }

    private async Task<DrgModsViewResult> ListingAsync(
        string active,
        DrgProfileDocument? document,
        CancellationToken ct)
    {
        if (document is null)
        {
            return new DrgModsViewResult(
                [], active, await _integrator.InspectAsync(active, ct).ConfigureAwait(false));
        }
        var audit = await DrgAudit.AnalyzeAsync(_layout, _codec, document, ct: ct)
            .ConfigureAwait(false);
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
        return new DrgModsViewResult(
            mods, active, await _integrator.InspectAsync(active, ct).ConfigureAwait(false))
        {
            Audit = audit,
        };
    }

    /// <summary>Enables or disables entries by name. Enabling a mod.io mod also enables the
    /// dependencies recorded on it; disabling never changes other entries.</summary>
    public async Task<DrgModsViewResult> SetEnabledAsync(
        IReadOnlyCollection<string> names,
        bool enabled,
        CancellationToken ct = default)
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
        return await ListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Removes profile entries by name. Library files stay for other profiles.</summary>
    public async Task<DrgModsViewResult> RemoveAsync(
        IReadOnlyCollection<string> names,
        CancellationToken ct = default)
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
        return await ListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Moves the named entries to the front in the given order (first wins conflicts).</summary>
    public async Task<DrgModsViewResult> MoveToFrontAsync(
        IReadOnlyList<string> names,
        CancellationToken ct = default)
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
        return await ListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Re-downloads URL-backed entries of the active profile and updates changed library
    /// content.</summary>
    public async Task<DrgModAddResult> RefreshAsync(
        IReadOnlyCollection<string> names,
        bool allowNetwork,
        CancellationToken ct)
    {
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        if (_profiles.TryRead(active) is null)
            active = _profiles.EnsureDefaultActive();
        return await RefreshAsync(active, names, allowNetwork, ct).ConfigureAwait(false);
    }

    /// <summary>Re-downloads URL-backed entries of one named profile. The named profile is never
    /// activated and no other profile is read or written.</summary>
    public async Task<DrgModAddResult> RefreshAsync(
        string profile,
        IReadOnlyCollection<string> names,
        bool allowNetwork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        using var mutation = _profiles.Lock();
        var codec = DrgPak.RequireCodec(_codec);
        var document = _profiles.Read(profile);
        var wanted = Expand(document, names, profile);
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
                    using var depFetched = await _fetcher.FetchModIoAsync(
                        dependency,
                        null,
                        isDependency: true,
                        [],
                        resolved.DependenciesOf(dependency.ModId),
                        ct).ConfigureAwait(false);
                    var depInfo = await DrgPak.InspectAsync(
                        codec, _layout, depFetched.PakPath, ct: ct).ConfigureAwait(false);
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
                        resolved.DependenciesOf(dependency.ModId));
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
                    var dependencies = resolved.DependenciesOf(resolved.Main.ModId);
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
                ? await _fetcher.FetchUriAsync(mod.Url, allowNetwork, ct).ConfigureAwait(false)
                : await _fetcher.FetchModIoAsync(
                    resolved.Main,
                    null,
                    isDependency: false,
                    resolved.Warnings,
                    resolved.DependenciesOf(resolved.Main.ModId),
                    ct).ConfigureAwait(false);
            var info = await DrgPak.InspectAsync(
                codec, _layout, fetched.PakPath, ct: ct).ConfigureAwait(false);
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
    public Task<DrgModsViewResult> CheckUpdatesAsync(
        bool allowNetwork,
        CancellationToken ct)
    {
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        return CheckUpdatesCoreAsync(active, _profiles.TryRead(active), allowNetwork, ct);
    }

    /// <summary>Compares one named profile's mod.io entries. No other profile is read.</summary>
    public Task<DrgModsViewResult> CheckUpdatesAsync(
        string profile,
        bool allowNetwork,
        CancellationToken ct) =>
        CheckUpdatesCoreAsync(
            profile,
            _profiles.TryRead(profile) ?? throw new InvalidOperationException(
                $"No DRG profile named '{profile}' exists."),
            allowNetwork,
            ct);

    private async Task<DrgModsViewResult> CheckUpdatesCoreAsync(
        string profile,
        DrgProfileDocument? document,
        bool allowNetwork,
        CancellationToken ct)
    {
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
        var listing = await ListingAsync(profile, document, ct).ConfigureAwait(false);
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
                    DrgConfinement.DeleteFile(_layout.LauncherRoot, path);
                    removed.Add(entry);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or PathSafetyException)
                {
                    warnings.Add($"Could not delete '{path}': {exception.Message}");
                }
            }
        }

        if (!dryRun)
        {
            var live = references.Keys.ToHashSet(StringComparer.Ordinal);
            var pruned = DrgModIoCache
                .Load(Path.Combine(_layout.CacheRoot, "modio-files.json"), _layout.LauncherRoot)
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
            throw new DrgGameRunningException(
                "Deep Rock Galactic is running. Close it before installing mods.");
        }
        var active = _profiles.EnsureDefaultActive();
        var document = _profiles.Read(active);
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        if (enabled.Length == 0)
            throw new InvalidOperationException(
                $"Profile '{active}' has no enabled mods. Enable at least one, or use "
                + "'rl drg mods uninstall' to remove the integration.");
        var audit = await DrgAudit.AnalyzeAsync(_layout, _codec, document, ct: ct)
            .ConfigureAwait(false);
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
        var applied = _applyOverride is not null
            ? await _applyOverride(active, force, ct).ConfigureAwait(false)
            : await _integrator.ApplyAsync(active, enabled, force, ct).ConfigureAwait(false);
        var warnings = audit.Issues
            .Where(issue => issue.Severity == DrgIssueSeverity.Warning)
            .Select(issue => issue.Message)
            .Concat(applied.Warnings)
            .ToArray();
        return applied with { Warnings = warnings };
    }

    /// <summary>Lists retained integration backups newest first.</summary>
    public IReadOnlyList<DrgBackup> Backups() => DrgBackups.List(_layout);

    /// <summary>Restores the newest backup, or the one named by id, with the provider runtime file.</summary>
    public async Task<DrgRollbackResult> RollbackAsync(string? id, CancellationToken ct)
    {
        if (_isGameRunning())
        {
            throw new DrgGameRunningException(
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
        var runtime = await _integrator.PlanRuntimeFileAsync(force: false, ct)
            .ConfigureAwait(false);
        using (var files = new AtomicFileSet())
        {
            await files.CopyFromAsync(destination, backup.Path, ct: ct).ConfigureAwait(false);
            if (runtime is { Install: true })
            {
                await files.CopyFromAsync(runtime.Path!, runtime.Source!, ct: ct)
                    .ConfigureAwait(false);
            }
            files.Commit();
        }
        var active = _profiles.ActiveName ?? DrgProfiles.DefaultName;
        return new DrgRollbackResult(
            true,
            backup.Id,
            backup.Profile,
            await _integrator.InspectAsync(active, ct).ConfigureAwait(false),
            $"Restored backup '{backup.Id}' from {backup.CreatedAt:u}.");
    }

    /// <summary>Removes the Rook-built integration pak.</summary>
    public async Task<DrgUninstallResult> UninstallAsync(
        bool force,
        CancellationToken ct = default)
    {
        if (_isGameRunning())
        {
            throw new DrgGameRunningException(
                "Deep Rock Galactic is running. Close it before removing mods.");
        }
        await _integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        return _uninstallOverride is null
            ? await _integrator.UninstallAsync(force, ct).ConfigureAwait(false)
            : await _uninstallOverride(force, ct).ConfigureAwait(false);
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
        IReadOnlyCollection<string> names,
        string profile = DrgProfiles.DefaultName)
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
                throw new InvalidOperationException($"No mod named '{name}' is in profile '{profile}'.");
            wanted.Add(name);
        }
        return wanted;
    }

    private void StoreInLibrary(string source, string sha256)
    {
        var destination = _layout.LibraryFile(sha256);
        if (File.Exists(destination))
            return;
        var relative = DrgConfinement.Relative(_layout.LauncherRoot, destination);
        DrgConfinement.CopyFile(_layout.LauncherRoot, relative, source, replace: true);
    }

    private static string DisambiguateDependencyName(
        IReadOnlySet<string> names,
        string name,
        DrgFetchedSource fetched,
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

    private static string NameFor(string? requested, DrgFetchedSource fetched, string sha256)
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
}
