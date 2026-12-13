using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One mod an instance currently has, whether the launcher installed it or the user put
/// it there. A local entry has no source and no project id.</summary>
public sealed record HytaleInstalledMod(
    string Source,
    string ProjectId,
    string FileId,
    string Name,
    string Version,
    string FileName,
    bool Enabled,
    string? Sha256,
    long? SizeBytes,
    bool Managed,
    IReadOnlyList<string> Dependencies)
{
    /// <summary>The catalog project owner, or the manifest author for a local entry.</summary>
    public string? Author { get; init; }

    /// <summary>The catalog release channel, or the manifest release type for a local entry.</summary>
    public string? ReleaseType { get; init; }
}

/// <summary>One file an install or update changed.</summary>
public sealed record HytaleModChange(
    string Action,
    string PackageId,
    string Name,
    string? Version);

/// <summary>What one install or update did, plus the instance's mods after it.</summary>
public sealed record HytaleModsResult(
    IReadOnlyList<HytaleInstalledMod> Mods,
    IReadOnlyList<HytaleModChange> Changes,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The exact dependency closure this operation resolved, empty when no catalog plan
    /// ran. It is the same closure a read-only plan would return, not a replay of the selections.</summary>
    public IReadOnlyList<HytaleResolvedMod> Packages { get; init; } = [];
}

/// <summary>One step of a catalog mod install or update. <see cref="Completed"/> and
/// <see cref="Total"/> count files, while the byte fields carry the transfer size when the
/// catalog publishes one.</summary>
public sealed record HytaleModProgress(
    string Stage,
    string? Item,
    int Completed,
    int Total,
    long CompletedBytes,
    long TotalBytes);

/// <summary>One managed catalog mod that a reconcile would move to a newer published file.</summary>
public sealed record HytaleModUpdateChange(
    string Name,
    string Source,
    string ProjectId,
    string FromFileId,
    string ToFileId,
    string FileName);

/// <summary>The read-only answer to "what would a mod update do": the exact selection set, the
/// per-mod file change and the entries that cannot move. It never downloads or writes.</summary>
public sealed record HytaleModUpdatePlan(
    string InstanceId,
    string InstanceName,
    string GameVersion,
    IReadOnlyList<HytaleModSelection> Selections,
    IReadOnlyList<HytaleModUpdateChange> Changes,
    IReadOnlyList<string> Warnings);

/// <summary>Installs, updates, enables, disables and removes catalog mods in one instance's
/// <c>UserData/Mods</c>. Every change is consented, batched and recorded in the content lock;
/// no game file, save or mod manifest is ever rewritten.</summary>
public sealed class HytaleModsService(HytaleGame game, HytaleCatalogClient catalog)
{
    /// <summary>The most bytes one batch may download.</summary>
    public const long MaxBatchBytes = 512L * 1024 * 1024;

    private readonly HytaleContentState _state = new(game.State);
    private readonly HytaleContentDeployment _deployment = new(game);
    private readonly HytaleModResolver _resolver = new(catalog);
    private readonly ContentFetcher _content = new(catalog.Transport);

    /// <summary>Lists catalog-managed and local mods together.</summary>
    public async Task<IReadOnlyList<HytaleInstalledMod>> InstalledAsync(
        string? instanceReference,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        return Installed(instance);
    }

    /// <summary>Lists the mods of an already-resolved instance.</summary>
    public IReadOnlyList<HytaleInstalledMod> Installed(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var document = _state.Read(instance.Id);
        var scan = Scan(instance);
        var locked = document.Entries
            .GroupBy(CurrentName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var result = new List<HytaleInstalledMod>();
        foreach (var item in scan)
        {
            if (locked.Remove(item.ActualName, out var entry))
            {
                result.Add(new HytaleInstalledMod(
                    entry.Source,
                    entry.ProjectId,
                    entry.FileId,
                    entry.Name,
                    entry.Version,
                    entry.FileName,
                    item.Enabled,
                    entry.Sha256,
                    entry.SizeBytes,
                    true,
                    entry.Dependencies)
                {
                    Author = entry.Author,
                    ReleaseType = entry.ReleaseType,
                });
                continue;
            }

            result.Add(Local(item));
        }

        return result;
    }

    /// <summary>Reads the lock a mutation may act on. Corrupt or newer content names the lock path
    /// and the two read-only commands a person uses to inspect it; it is never an empty intent.</summary>
    private HytaleContentLock ReadIntent(string instanceId)
    {
        var (document, status, detail) = _state.ReadWithStatus(instanceId);
        if (status is not (HytaleContentLockStatus.Corrupt
            or HytaleContentLockStatus.Unsupported))
        {
            return document;
        }

        throw new HytaleException(
            $"{detail ?? "The content lock is unreadable."} Nothing was changed. Inspect it "
            + "with 'rl content status --game eco:hytale --instance " + instanceId
            + "' and list the mods with 'rl hytale mods list " + instanceId + "'.");
    }

    /// <summary>Resolves selections into exact files without downloading or writing.</summary>
    public async Task<HytaleModPlan> PlanAsync(
        string? instanceReference,
        IReadOnlyList<HytaleModSelection> selections,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var document = _state.Read(instance.Id);
        return await _resolver.ResolveAsync(
            HytaleGameVersion.Detect(instance),
            selections,
            document.Entries,
            ct).ConfigureAwait(false);
    }

    /// <summary>Installs one plan's exact files as a batch. Consent is checked before any
    /// network call; a failure leaves no partial mod file and no lock change.</summary>
    public async Task<HytaleModsResult> InstallAsync(
        string? instanceReference,
        IReadOnlyList<HytaleModSelection> selections,
        bool allowDownload,
        IProgress<HytaleModProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        if (!allowDownload)
        {
            throw new HytaleException(
                "Installing catalog mods downloads files; re-run with --allow-download.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var version = HytaleGameVersion.Detect(instance);
        var document = ReadIntent(instance.Id);
        var plan = await _resolver.ResolveAsync(
            version, selections, document.Entries, ct).ConfigureAwait(false);
        if (!plan.CanApply)
            throw new HytaleException(Explain(plan));
        var (changes, leftovers) = await ApplyAsync(instance, document, plan.Packages, progress, ct)
            .ConfigureAwait(false);
        return new HytaleModsResult(
            Installed(instance),
            changes,
            [.. plan.Warnings, .. leftovers])
        {
            Packages = plan.Packages,
        };
    }

    /// <summary>Updates every managed enabled entry to the newest compatible file as one batch.
    /// Local entries and disabled entries are left alone.</summary>
    public async Task<HytaleModsResult> UpdateAsync(
        string? instanceReference,
        bool allowDownload,
        IProgress<HytaleModProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!allowDownload)
        {
            throw new HytaleException(
                "Updating catalog mods downloads files; re-run with --allow-download.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var document = ReadIntent(instance.Id);
        var update = await PlanUpdateAsync(instance, document, ct).ConfigureAwait(false);
        if (update.Selections.Count == 0)
            return new HytaleModsResult(Installed(instance), [], update.Warnings);

        var plan = await _resolver.ResolveAsync(
            update.GameVersion, update.Selections, document.Entries, ct).ConfigureAwait(false);
        if (!plan.CanApply)
            throw new HytaleException(Explain(plan));
        var warnings = update.Warnings.Concat(plan.Warnings).ToList();
        var (changes, leftovers) = await ApplyAsync(instance, document, plan.Packages, progress, ct)
            .ConfigureAwait(false);
        warnings.AddRange(leftovers);
        return new HytaleModsResult(Installed(instance), changes, warnings)
        {
            Packages = plan.Packages,
        };
    }

    /// <summary>Names the managed entries a reconcile would move, without a download, a file write
    /// or a lock change. The platform update check reads this; <see cref="UpdateAsync"/> applies the
    /// same selection set.</summary>
    public async Task<HytaleModUpdatePlan> PlanUpdateAsync(
        string? instanceReference,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var document = _state.Read(instance.Id);
        var plan = await PlanUpdateAsync(instance, document, ct).ConfigureAwait(false);
        return new HytaleModUpdatePlan(
            instance.Id, instance.Name, plan.GameVersion, plan.Selections, plan.Changes,
            plan.Warnings);
    }

    private async Task<HytaleModUpdateDraft> PlanUpdateAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        CancellationToken ct)
    {
        var version = HytaleGameVersion.Detect(instance);
        if (string.IsNullOrWhiteSpace(version))
        {
            return new HytaleModUpdateDraft(
                string.Empty,
                [],
                [],
                ["The instance has no detectable Hytale version; no mod file can be matched."]);
        }

        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        var selections = new List<HytaleModSelection>();
        var changes = new List<HytaleModUpdateChange>();
        var warnings = new List<string>();
        foreach (var entry in document.Entries)
        {
            if (!entry.Enabled
                || string.IsNullOrWhiteSpace(entry.Source)
                || string.IsNullOrWhiteSpace(entry.ProjectId))
            {
                continue;
            }

            if (!File.Exists(Path.Combine(mods, entry.FileName)))
            {
                warnings.Add(
                    $"'{entry.Name}' is recorded in the lock but '{entry.FileName}' is missing "
                    + $"from '{mods}'; it was left alone.");
                continue;
            }

            HytaleCatalogProject project;
            try
            {
                project = await catalog.GetProjectAsync(entry.Source, entry.ProjectId, ct)
                    .ConfigureAwait(false);
            }
            catch (HytaleCatalogException exception) when (exception.Status == 404)
            {
                warnings.Add($"'{entry.Name}' is no longer in {entry.Source}.");
                continue;
            }
            catch (HytaleCatalogException exception)
            {
                warnings.Add(
                    $"Could not check '{entry.Name}' in {entry.Source}: {exception.Message} "
                    + "The other mods still update.");
                continue;
            }

            var file = HytaleModResolver.Select(project, version, null);
            if (file is null)
            {
                warnings.Add($"'{entry.Name}' has no compatible update for Hytale {version}.");
                continue;
            }

            if (string.Equals(file.Id, entry.FileId, StringComparison.Ordinal))
                continue;
            selections.Add(new HytaleModSelection(entry.Source, entry.ProjectId, file.Id));
            changes.Add(new HytaleModUpdateChange(
                entry.Name, entry.Source, entry.ProjectId, entry.FileId, file.Id,
                file.FileName ?? entry.FileName));
        }

        return new HytaleModUpdateDraft(version, selections, changes, warnings);
    }

    private sealed record HytaleModUpdateDraft(
        string GameVersion,
        IReadOnlyList<HytaleModSelection> Selections,
        IReadOnlyList<HytaleModUpdateChange> Changes,
        IReadOnlyList<string> Warnings);

    /// <summary>Renames one mod file between its enabled and disabled names without touching its
    /// content. The lock keeps the original name so the restore is exact.</summary>
    public async Task<HytaleInstalledMod> SetEnabledAsync(
        string? instanceReference,
        string fileOrProject,
        bool enabled,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileOrProject);
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        var document = ReadIntent(instance.Id);
        Directory.CreateDirectory(mods);
        var scan = Scan(instance);
        var entries = document.Entries.ToList();
        var index = FindLocked(entries, fileOrProject);
        HytaleContentEntry entry;
        if (index >= 0)
        {
            entry = entries[index];
        }
        else
        {
            var local = FindScanned(scan, fileOrProject);
            if (local is null)
            {
                throw new HytaleException(
                    $"No mod '{fileOrProject}' in '{mods}'. Run: rl hytale mods list");
            }

            entry = LocalEntry(local);
            index = entries.Count;
            entries.Add(entry);
        }

        ct.ThrowIfCancellationRequested();
        var currentName = CurrentName(entry);
        var targetName = enabled ? entry.FileName : DisabledName(entry.FileName);
        var current = Path.Combine(mods, currentName);
        var target = Path.Combine(mods, targetName);
        if (string.Equals(currentName, targetName, StringComparison.Ordinal))
        {
            return Installed(instance).First(item => string.Equals(
                item.FileName, entry.FileName, StringComparison.Ordinal));
        }

        if (!File.Exists(current) && !Directory.Exists(current))
            throw new HytaleException($"The mod file '{currentName}' is missing from '{mods}'.");
        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new HytaleException(
                $"Cannot rename '{currentName}' to '{targetName}': the target exists.");
        }

        var managed = !string.IsNullOrWhiteSpace(entry.Source)
            && !string.IsNullOrWhiteSpace(entry.ProjectId);
        if (managed)
        {
            await _deployment.AdoptAsync(instance, document, ct).ConfigureAwait(false);
            entries[index] = entry with { Enabled = enabled };
            var updated = document with { Entries = entries };
            await _deployment.ApplyDocumentAsync(instance, updated, request: null, progress: null, ct: ct)
                .ConfigureAwait(false);
            _state.Write(instance.Id, updated);
        }
        else
        {
            if (Directory.Exists(current))
                Directory.Move(current, target);
            else
                File.Move(current, target);
            entries[index] = entry with { Enabled = enabled };
            _state.Write(instance.Id, document with { Entries = entries });
        }

        return Installed(instance).First(item => string.Equals(
            item.FileName, entry.FileName, StringComparison.Ordinal));
    }

    /// <summary>Enables or disables several installed mods after resolving every selector first.
    /// A missing or ambiguous selector changes nothing.</summary>
    public async Task<IReadOnlyList<HytaleInstalledMod>> SetEnabledManyAsync(
        string? instanceReference,
        string mods,
        bool enabled,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var selected = Select(Installed(instance), mods);
        foreach (var mod in selected)
        {
            ct.ThrowIfCancellationRequested();
            await SetEnabledAsync(instance.Id, mod.FileName, enabled, ct).ConfigureAwait(false);
        }

        return Installed(instance);
    }

    /// <summary>Removes several installed mods after resolving every selector first. Dependents
    /// are removed before the mods they require, so a selected pair is not blocked by its own
    /// dependency edge.</summary>
    public async Task<IReadOnlyList<HytaleInstalledMod>> RemoveManyAsync(
        string? instanceReference,
        string mods,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var installed = Installed(instance);
        var selected = Select(installed, mods);
        var ordered = selected
            .OrderByDescending(mod => selected.Count(other => other != mod && DependsOn(other, mod)))
            .ThenBy(mod => mod.FileName, StringComparer.Ordinal)
            .ToArray();
        foreach (var mod in ordered)
        {
            ct.ThrowIfCancellationRequested();
            await RemoveAsync(instance.Id, mod.FileName, ct).ConfigureAwait(false);
        }

        return Installed(instance);
    }

    private static IReadOnlyList<HytaleInstalledMod> Select(
        IReadOnlyList<HytaleInstalledMod> installed,
        string selectors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectors);
        var tokens = selectors.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            throw new HytaleException("Name at least one mod, or use 'all'.");
        if (tokens.Any(token => string.Equals(token, "all", StringComparison.OrdinalIgnoreCase)))
            return installed;
        var selected = new List<HytaleInstalledMod>();
        foreach (var token in tokens)
        {
            var matches = installed.Where(mod => Matches(mod, token)).Distinct().ToArray();
            if (matches.Length == 0)
                throw new HytaleException(
                    $"No mod '{token}' in the instance. Run: rl hytale mods list");
            if (matches.Length > 1)
            {
                throw new HytaleException(
                    $"Mod selector '{token}' is ambiguous; use a file name or source:project id.");
            }
            if (!selected.Contains(matches[0]))
                selected.Add(matches[0]);
        }

        return selected;
    }

    private static bool Matches(HytaleInstalledMod mod, string token) =>
        string.Equals(mod.FileName, token, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mod.ProjectId, token, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mod.Name, token, StringComparison.OrdinalIgnoreCase)
        || string.Equals($"{mod.Source}:{mod.ProjectId}", token, StringComparison.OrdinalIgnoreCase);

    private static bool DependsOn(HytaleInstalledMod mod, HytaleInstalledMod target) =>
        mod.Dependencies.Any(dependency =>
            string.Equals(dependency, target.ProjectId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependency, target.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependency, target.FileName, StringComparison.OrdinalIgnoreCase)
            || dependency.EndsWith(":" + target.Name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(dependency, $"{target.Source}:{target.ProjectId}",
                StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes one mod file. A project another installed mod still requires is refused
    /// before anything is deleted.</summary>
    public async Task<bool> RemoveAsync(
        string? instanceReference,
        string fileOrProject,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileOrProject);
        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        var document = ReadIntent(instance.Id);
        var scan = Scan(instance);
        var entries = document.Entries.ToList();
        var index = FindLocked(entries, fileOrProject);
        HytaleContentEntry? entry = index >= 0 ? entries[index] : null;
        var local = entry is null
            ? FindScanned(scan, fileOrProject)
            : FindScanned(scan, CurrentName(entry));
        if (entry is null && local is null)
            throw new HytaleException($"No mod '{fileOrProject}' in '{mods}'.");

        var targetKey = entry?.Key ?? LocalKey(local!);
        var required = RequiredBy(entries, scan, targetKey, entry, local);
        if (required is not null)
        {
            throw new HytaleException(
                $"'{required}' requires '{targetKey}'; remove that mod first.");
        }

        ct.ThrowIfCancellationRequested();
        var name = entry is null ? local!.ActualName : CurrentName(entry);
        var path = Path.Combine(mods, name);
        if (!File.Exists(path) && !Directory.Exists(path))
            throw new HytaleException($"The mod file '{name}' is missing from '{mods}'.");

        var managed = entry is not null
            && !string.IsNullOrWhiteSpace(entry.Source)
            && !string.IsNullOrWhiteSpace(entry.ProjectId);
        if (managed)
        {
            await _deployment.AdoptAsync(instance, document, ct).ConfigureAwait(false);
            entries.RemoveAt(index);
            var updated = document with { Entries = entries };
            await _deployment.ApplyDocumentAsync(instance, updated, request: null, progress: null, ct: ct)
                .ConfigureAwait(false);
            _state.Write(instance.Id, updated);
            return true;
        }

        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);

        if (entry is not null)
        {
            entries.RemoveAt(index);
            _state.Write(instance.Id, document with { Entries = entries });
        }

        return true;
    }

    private async Task<(IReadOnlyList<HytaleModChange> Changes, IReadOnlyList<string> Warnings)>
        ApplyAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        IReadOnlyList<HytaleResolvedMod> packages,
        IProgress<HytaleModProgress>? progress,
        CancellationToken ct)
    {
        var distinct = packages
            .GroupBy(package => package.Project.Key, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        if (distinct.Length == 0)
            return ([], []);

        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        Directory.CreateDirectory(mods);
        var knownBytes = distinct.Sum(package => Math.Max(0, package.File.SizeBytes));
        if (knownBytes > MaxBatchBytes)
        {
            throw new HytaleException(
                $"The batch is larger than the {MaxBatchBytes} byte limit.");
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var package in distinct)
        {
            var name = FileName(package.Project, package.File);
            if (names.TryGetValue(name, out var owner)
                && !string.Equals(owner, package.Project.Key, StringComparison.Ordinal))
            {
                throw new HytaleException(
                    $"Both '{owner}' and '{package.Project.Key}' install '{name}'.");
            }

            names[name] = package.Project.Key;
        }

        var cache = Path.Combine(game.State.Root, "cache", "mods");
        Directory.CreateDirectory(cache);
        var downloads = new List<(HytaleResolvedMod Package, string File, string Sha256, long Size)>();
        long downloadedBytes = 0;
        progress?.Report(new HytaleModProgress(
            "download", null, 0, distinct.Length, 0, knownBytes));
        for (var index = 0; index < distinct.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var package = distinct[index];
            var name = FileName(package.Project, package.File);
            progress?.Report(new HytaleModProgress(
                "download", BatchName(package), index, distinct.Length, downloadedBytes, knownBytes));
            var downloaded = await DownloadModAsync(package, name, cache, ct).ConfigureAwait(false);
            downloadedBytes += downloaded.Bytes;
            if (downloadedBytes > MaxBatchBytes)
            {
                throw new HytaleException(
                    $"The batch exceeded the {MaxBatchBytes} byte limit.");
            }

            downloads.Add((
                package,
                downloaded.Path,
                downloaded.Checksum,
                downloaded.Bytes));
            progress?.Report(new HytaleModProgress(
                "download",
                BatchName(package),
                index + 1,
                distinct.Length,
                downloadedBytes,
                knownBytes));
        }

        Validate(downloads, instance, document);
        progress?.Report(new HytaleModProgress(
            "write", null, 0, distinct.Length, downloadedBytes, knownBytes));
        var staged = await StageAsync(instance, document, mods, downloads, ct)
            .ConfigureAwait(false);
        progress?.Report(new HytaleModProgress(
            "write", null, distinct.Length, distinct.Length, downloadedBytes, knownBytes));
        return staged;
    }

    private async Task<VerifiedContent> DownloadModAsync(
        HytaleResolvedMod package,
        string name,
        string cache,
        CancellationToken ct)
    {
        var url = package.File.DownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new HytaleException(
                $"'{package.Project.Title}' file '{package.File.Id}' has no download URL.");
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new HytaleException(
                $"'{package.Project.Title}' file '{package.File.Id}' has an invalid download URL.");
        }

        var expected = package.File.SizeBytes > 0 ? package.File.SizeBytes : (long?)null;
        var extension = Path.GetExtension(name);
        var sha256 = package.File.Sha256;
        try
        {
            if (!string.IsNullOrWhiteSpace(sha256))
            {
                return await _content.FetchAsync(
                    new ContentRequest(
                        uri,
                        cache,
                        sha256,
                        ExpectedBytes: expected,
                        CacheExtension: extension),
                    ct: ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(package.File.Sha1))
            {
                // CurseForge publishes only SHA-1 for some files. Verify that digest, then record
                // the SHA-256 of the verified bytes so the lock field stays truthful.
                var verified = await _content.FetchAsync(
                    new ContentRequest(
                        uri,
                        cache,
                        package.File.Sha1,
                        Algorithm: "sha1",
                        ExpectedBytes: expected,
                        CacheExtension: extension),
                    ct: ct).ConfigureAwait(false);
                var actual = await AtomicFile.Sha256Async(verified.Path, ct).ConfigureAwait(false);
                return new VerifiedContent(verified.Path, verified.Bytes, "sha256", actual);
            }

            // Catalogs that publish no digest still get a content lock entry: the fetcher records
            // the observed bytes and re-verifies them before cache reuse.
            return await _content.FetchObservedAsync(
                new ObservedContentRequest(
                    uri,
                    cache,
                    MaxBatchBytes,
                    ExpectedBytes: expected,
                    CacheExtension: extension),
                ct: ct).ConfigureAwait(false);
        }
        catch (ContentException exception) when (
            exception.Code is "content.invalid-hash" or "content.checksum-mismatch")
        {
            var algorithm = string.IsNullOrWhiteSpace(sha256) ? "SHA-1" : "SHA-256";
            throw new HytaleException(
                $"'{package.Project.Title}' failed its {algorithm} check.", exception);
        }
        catch (ContentException exception)
        {
            throw new HytaleException(
                $"'{package.Project.Title}' could not be downloaded: {exception.Message}",
                exception);
        }
    }

    private void Validate(
        IReadOnlyList<(HytaleResolvedMod Package, string File, string Sha256, long Size)> downloads,
        HytaleInstance instance,
        HytaleContentLock document)
    {
        var manifests = new Dictionary<string, ModManifest>(StringComparer.Ordinal);
        var batchAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var download in downloads)
        {
            var manifest = ModManifestReader.TryReadArchive(download.File);
            if (manifest is null)
            {
                throw new HytaleException(
                    $"'{download.Package.Project.Title}' is not a readable Hytale mod archive "
                    + "with a root manifest.json.");
            }

            manifests[download.Package.Project.Key] = manifest;
            if (manifest.Id is { } id && !batchIds.TryAdd(id, BatchName(download.Package)))
            {
                throw new HytaleException(
                    $"'{batchIds[id]}' and '{BatchName(download.Package)}' both declare the "
                    + $"manifest id '{id}'.");
            }

            batchAliases.UnionWith(Aliases(manifest));
        }

        // A scan still sees the file this batch replaces (an update or a re-enable), so its own
        // manifest id must not read as a duplicate or as a second enabled provider.
        var batchKeys = downloads
            .Select(download => download.Package.Project.Key)
            .ToHashSet(StringComparer.Ordinal);
        var replacing = document.Entries
            .Where(entry => batchKeys.Contains(entry.Key))
            .Select(CurrentName)
            .ToHashSet(StringComparer.Ordinal);

        var installedEnabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedDisabled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Scan(instance))
        {
            if (item.Manifest is not { } manifest)
                continue;
            if (!item.Enabled)
            {
                foreach (var alias in Aliases(manifest))
                    installedDisabled.TryAdd(alias, item.ActualName);
                continue;
            }

            installedEnabled.UnionWith(Aliases(manifest));
            if (!replacing.Contains(item.ActualName)
                && manifest.Id is { } installedId
                && batchIds.TryGetValue(installedId, out var batchOwner))
            {
                throw new HytaleException(
                    $"'{batchOwner}' and '{manifest.Name ?? item.ActualName}' both declare the "
                    + $"manifest id '{installedId}'; remove one first.");
            }
        }

        foreach (var (key, manifest) in manifests)
        {
            foreach (var dependency in manifest.DependencyIds)
            {
                if (batchAliases.Contains(dependency) || installedEnabled.Contains(dependency))
                    continue;
                if (installedDisabled.TryGetValue(dependency, out var disabled))
                {
                    throw new HytaleException(
                        $"'{manifest.Name ?? key}' requires '{dependency}', which is installed "
                        + $"but disabled as '{disabled}'. Enable it with: "
                        + $"rl hytale mods enable {disabled} --yes");
                }

                throw new HytaleException(
                    $"'{manifest.Name ?? key}' requires '{dependency}', which is not in "
                    + "this install and not installed in the instance.");
            }
        }
    }

    private static string BatchName(HytaleResolvedMod package) =>
        $"{package.Project.Title} ({package.Project.Key})";

    private static IEnumerable<string> Aliases(ModManifest manifest)
    {
        if (manifest.Id is not null)
            yield return manifest.Id;
        if (manifest.Name is not null)
            yield return manifest.Name;
        if (manifest.Group is not null)
            yield return manifest.Group;
    }

    private async Task<(IReadOnlyList<HytaleModChange> Changes, IReadOnlyList<string> Warnings)>
        StageAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        string mods,
        IReadOnlyList<(HytaleResolvedMod Package, string File, string Sha256, long Size)> downloads,
        CancellationToken ct)
    {
        var changes = new List<HytaleModChange>();
        var entries = document.Entries.ToList();
        var destinations = downloads
            .Select(download => FileName(download.Package.Project, download.Package.File))
            .ToHashSet(StringComparer.Ordinal);
        var stale = new List<string>();
        foreach (var download in downloads)
        {
            var package = download.Package;
            var name = FileName(package.Project, package.File);
            var destination = Path.Combine(mods, name);
            if (!PathSafety.IsWithin(mods, destination))
                throw new HytaleException($"'{name}' escapes '{mods}'.");
            var previous = entries.FirstOrDefault(entry =>
                string.Equals(entry.Source, package.Project.Source, StringComparison.Ordinal)
                && string.Equals(entry.ProjectId, package.Project.Id, StringComparison.Ordinal));
            if (previous is not null)
            {
                var previousName = CurrentName(previous);
                if (!string.Equals(previousName, name, StringComparison.Ordinal))
                    stale.Add(previousName);
            }
            var owner = entries.FirstOrDefault(entry => string.Equals(
                entry.FileName, name, StringComparison.Ordinal));
            if ((File.Exists(destination) || Directory.Exists(destination))
                && (owner is null
                    || !string.Equals(owner.Source, package.Project.Source, StringComparison.Ordinal)
                    || !string.Equals(owner.ProjectId, package.Project.Id, StringComparison.Ordinal)))
            {
                throw new HytaleException(
                    $"Cannot install '{name}' from '{package.Project.Key}': the name is already "
                    + "used by another mod.");
            }

            changes.Add(new HytaleModChange(
                previous is null ? "added" : "updated",
                package.Project.Key,
                package.Project.Title,
                package.File.Version));
            var entry = new HytaleContentEntry(
                package.Project.Source,
                package.Project.Id,
                package.File.Id,
                package.Project.Title,
                package.File.Version,
                name,
                true,
                download.Sha256,
                download.Size,
                package.File.Dependencies
                    .Where(dependency => dependency.Kind == HytaleDependencyKind.Required)
                    .Select(dependency => $"{package.Project.Source}:{dependency.ProjectId}")
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                DateTimeOffset.UtcNow,
                package.Project.Owner,
                package.File.ReleaseChannel);
            entries.RemoveAll(candidate =>
                (string.Equals(candidate.Source, entry.Source, StringComparison.Ordinal)
                    && string.Equals(candidate.ProjectId, entry.ProjectId, StringComparison.Ordinal))
                || string.Equals(candidate.FileName, entry.FileName, StringComparison.Ordinal));
            entries.Add(entry);
        }

        var updated = document with { Entries = entries };
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Source)
                || string.IsNullOrWhiteSpace(entry.ProjectId))
            {
                continue;
            }
            var source = Path.Combine(
                game.State.Root, "cache", "mods", "sha256-" + entry.Sha256
                + Path.GetExtension(entry.FileName).ToLowerInvariant());
            var download = downloads.FirstOrDefault(item => string.Equals(
                item.Package.Project.Source, entry.Source, StringComparison.Ordinal)
                && string.Equals(item.Package.Project.Id, entry.ProjectId, StringComparison.Ordinal));
            if (download.Package is not null && !File.Exists(source))
            {
                await _deployment.CanonicalizeAsync(
                        download.File, entry.Sha256, entry.FileName, ct)
                    .ConfigureAwait(false);
            }
        }
        await _deployment.ApplyDocumentAsync(instance, updated, request: null, progress: null, ct: ct)
            .ConfigureAwait(false);
        _state.Write(instance.Id, updated);
        var warnings = new List<string>();
        foreach (var staleName in stale.Distinct(StringComparer.Ordinal))
        {
            if (destinations.Contains(staleName))
                continue;
            var stalePath = Path.Combine(mods, staleName);
            if (!PathSafety.IsWithin(mods, stalePath))
                continue;
            if (!File.Exists(stalePath) && !Directory.Exists(stalePath))
                continue;

            // The deployment engine only removes a file its journal owns. An old name it does
            // not own is left in place and reported; deleting it here would be a second writer
            // outside the journal, which an interrupted apply cannot recover.
            warnings.Add(
                $"The previous mod file '{staleName}' was left in '{mods}': the deployment "
                + "journal does not own it, so the launcher did not delete it. Remove it "
                + "manually if the old version should not stay beside the new one.");
        }

        return (changes, warnings);
    }

    private string? RequiredBy(
        IReadOnlyList<HytaleContentEntry> entries,
        IReadOnlyList<ScannedMod> scan,
        string targetKey,
        HytaleContentEntry? entry,
        ScannedMod? local)
    {
        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { targetKey };
        if (entry is not null)
        {
            targetNames.Add(entry.FileName);
            targetNames.Add(entry.Name);
        }
        else if (local?.Manifest is { } manifest)
        {
            if (manifest.Id is not null)
                targetNames.Add(manifest.Id);
            if (manifest.Name is not null)
                targetNames.Add(manifest.Name);
        }

        var current = entry?.Key ?? (local is null ? string.Empty : LocalKey(local));
        foreach (var other in entries)
        {
            if (string.Equals(other.Key, current, StringComparison.Ordinal))
                continue;
            if (other.Dependencies.Any(targetNames.Contains))
                return other.Name;
        }

        foreach (var other in scan)
        {
            if (string.Equals(LocalKey(other), current, StringComparison.Ordinal))
                continue;
            if (other.Manifest is { } manifest
                && manifest.DependencyIds.Any(targetNames.Contains))
            {
                return manifest.Name ?? other.ActualName;
            }
        }

        return null;
    }

    private static string Explain(HytaleModPlan plan) =>
        "The plan has conflicts: "
        + string.Join(" ", plan.Conflicts.Select(conflict => conflict.Message));

    private static IReadOnlyList<ScannedMod> Scan(HytaleInstance instance)
    {
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        if (!Directory.Exists(mods))
            return [];
        var result = new List<ScannedMod>();
        foreach (var path in Directory.EnumerateFileSystemEntries(mods).Order(StringComparer.Ordinal))
        {
            var actual = Path.GetFileName(path);
            var directory = Directory.Exists(path);
            if (directory)
            {
                var manifest = ModManifestReader.TryReadDirectory(path);
                if (manifest is null)
                    continue;
                var disabled = actual.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                result.Add(new ScannedMod(path, actual, !disabled, true, manifest));
                continue;
            }

            if (!IsModArchiveName(actual))
                continue;
            var disabledArchive = actual.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            result.Add(new ScannedMod(
                path,
                actual,
                !disabledArchive,
                false,
                ModManifestReader.TryReadArchive(path)));
        }

        return result;
    }

    private static bool IsModArchiveName(string name)
    {
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            return name.Length > ".disabled".Length;
        var extension = Path.GetExtension(name);
        return string.Equals(extension, ".jar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static HytaleInstalledMod Local(ScannedMod item)
    {
        var fileName = LogicalName(item);
        return new HytaleInstalledMod(
            string.Empty,
            string.Empty,
            string.Empty,
            item.Manifest?.Name ?? Path.GetFileNameWithoutExtension(fileName),
            item.Manifest?.Version ?? string.Empty,
            fileName,
            item.Enabled,
            null,
            item.IsDirectory ? null : new FileInfo(item.Path).Length,
            false,
            item.Manifest?.DependencyIds.ToArray() ?? [])
        {
            Author = item.Manifest?.Author,
            ReleaseType = item.Manifest?.ReleaseType,
        };
    }

    private HytaleContentEntry LocalEntry(ScannedMod item)
    {
        var fileName = LogicalName(item);
        return new HytaleContentEntry(
            string.Empty,
            string.Empty,
            string.Empty,
            item.Manifest?.Name ?? Path.GetFileNameWithoutExtension(fileName),
            item.Manifest?.Version ?? string.Empty,
            fileName,
            item.Enabled,
            string.Empty,
            item.IsDirectory ? 0 : new FileInfo(item.Path).Length,
            item.Manifest?.DependencyIds.ToArray() ?? [],
            DateTimeOffset.UtcNow,
            item.Manifest?.Author,
            item.Manifest?.ReleaseType);
    }

    private static int FindLocked(List<HytaleContentEntry> entries, string value)
    {
        var trimmed = value.Trim();
        return entries.FindIndex(entry =>
            string.Equals(entry.Key, trimmed, StringComparison.Ordinal)
            || string.Equals(entry.ProjectId, trimmed, StringComparison.Ordinal)
            || string.Equals(entry.FileName, trimmed, StringComparison.Ordinal)
            || string.Equals(CurrentName(entry), trimmed, StringComparison.Ordinal));
    }

    private static string LocalKey(ScannedMod item) =>
        item.Manifest?.Id
        ?? item.Manifest?.Name
        ?? Path.GetFileNameWithoutExtension(item.ActualName);

    private static string CurrentName(HytaleContentEntry entry) =>
        entry.Enabled ? entry.FileName : DisabledName(entry.FileName);

    private static string DisabledName(string fileName) =>
        fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? fileName
            : fileName + ".disabled";

    private static string LogicalName(ScannedMod item) =>
        item.Enabled ? item.ActualName : item.ActualName[..^".disabled".Length];

    private static ScannedMod? FindScanned(IReadOnlyList<ScannedMod> scan, string value)
    {
        var trimmed = value.Trim();
        return scan.FirstOrDefault(item => string.Equals(
                item.ActualName, trimmed, StringComparison.Ordinal))
            ?? scan.FirstOrDefault(item => !item.Enabled && string.Equals(
                LogicalName(item), trimmed, StringComparison.Ordinal))
            ?? scan.FirstOrDefault(item => string.Equals(
                DisabledName(LogicalName(item)), trimmed, StringComparison.Ordinal));
    }

    private static string FileName(HytaleCatalogProject project, HytaleCatalogFile file)
    {
        var candidate = file.FileName;
        if (string.IsNullOrWhiteSpace(candidate)
            && Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var uri))
        {
            candidate = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        }

        if (string.IsNullOrWhiteSpace(candidate))
            candidate = $"{project.Slug}-{file.Id}.jar";
        candidate = candidate.Trim();
        if (!PathSafety.TryFileStem(candidate, 200, out var reason))
        {
            throw new HytaleException(
                $"Catalog file name '{candidate}' is unsafe: {reason}.");
        }

        var extension = Path.GetExtension(candidate);
        if (!string.Equals(extension, ".jar", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new HytaleException(
                $"Catalog file '{candidate}' is not a .jar or .zip mod archive.");
        }

        return candidate;
    }

    private sealed record ScannedMod(
        string Path,
        string ActualName,
        bool Enabled,
        bool IsDirectory,
        ModManifest? Manifest);
}
