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
    IReadOnlyList<string> Dependencies);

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
                    entry.Dependencies));
                continue;
            }

            result.Add(Local(item));
        }

        return result;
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
        var document = _state.Read(instance.Id);
        var plan = await _resolver.ResolveAsync(
            version, selections, document.Entries, ct).ConfigureAwait(false);
        if (!plan.CanApply)
            throw new HytaleException(Explain(plan));
        var changes = await ApplyAsync(instance, document, plan.Packages, ct).ConfigureAwait(false);
        return new HytaleModsResult(Installed(instance), changes, plan.Warnings)
        {
            Packages = plan.Packages,
        };
    }

    /// <summary>Updates every managed enabled entry to the newest compatible file as one batch.
    /// Local entries and disabled entries are left alone.</summary>
    public async Task<HytaleModsResult> UpdateAsync(
        string? instanceReference,
        bool allowDownload,
        CancellationToken ct = default)
    {
        if (!allowDownload)
        {
            throw new HytaleException(
                "Updating catalog mods downloads files; re-run with --allow-download.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var document = _state.Read(instance.Id);
        var update = await PlanUpdateAsync(instance, document, ct).ConfigureAwait(false);
        if (update.Selections.Count == 0)
            return new HytaleModsResult(Installed(instance), [], update.Warnings);

        var plan = await _resolver.ResolveAsync(
            update.GameVersion, update.Selections, document.Entries, ct).ConfigureAwait(false);
        if (!plan.CanApply)
            throw new HytaleException(Explain(plan));
        var warnings = update.Warnings.Concat(plan.Warnings).ToArray();
        var changes = await ApplyAsync(instance, document, plan.Packages, ct).ConfigureAwait(false);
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
                || string.IsNullOrWhiteSpace(entry.ProjectId)
                || !File.Exists(Path.Combine(mods, entry.FileName)))
            {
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
        Directory.CreateDirectory(mods);
        var document = _state.Read(instance.Id);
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
            var local = scan.FirstOrDefault(item => string.Equals(
                    item.ActualName, fileOrProject.Trim(), StringComparison.Ordinal));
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

        if (!File.Exists(current))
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
        var document = _state.Read(instance.Id);
        var scan = Scan(instance);
        var entries = document.Entries.ToList();
        var index = FindLocked(entries, fileOrProject);
        HytaleContentEntry? entry = index >= 0 ? entries[index] : null;
        var local = entry is null
            ? scan.FirstOrDefault(item => string.Equals(
                item.ActualName, fileOrProject.Trim(), StringComparison.Ordinal))
            : scan.FirstOrDefault(item => string.Equals(
                item.ActualName, CurrentName(entry), StringComparison.Ordinal));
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

    private async Task<IReadOnlyList<HytaleModChange>> ApplyAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        IReadOnlyList<HytaleResolvedMod> packages,
        CancellationToken ct)
    {
        var distinct = packages
            .GroupBy(package => package.Project.Key, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        if (distinct.Length == 0)
            return [];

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
        foreach (var package in distinct)
        {
            ct.ThrowIfCancellationRequested();
            var name = FileName(package.Project, package.File);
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
        }

        Validate(downloads, instance);
        return await StageAsync(instance, document, mods, downloads, ct).ConfigureAwait(false);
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
        try
        {
            if (!string.IsNullOrWhiteSpace(package.File.Sha256))
            {
                return await _content.FetchAsync(
                    new ContentRequest(
                        uri,
                        cache,
                        package.File.Sha256,
                        ExpectedBytes: expected,
                        CacheExtension: extension),
                    ct: ct).ConfigureAwait(false);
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
            throw new HytaleException(
                $"'{package.Project.Title}' failed its SHA-256 check.", exception);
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
        HytaleInstance instance)
    {
        var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifests = new Dictionary<string, HytaleArchiveManifest>(StringComparer.Ordinal);
        foreach (var download in downloads)
        {
            var manifest = HytaleModArchive.TryRead(download.File);
            if (manifest is null)
            {
                throw new HytaleException(
                    $"'{download.Package.Project.Title}' is not a readable Hytale mod archive "
                    + "with a root manifest.json.");
            }

            manifests[download.Package.Project.Key] = manifest;
            if (manifest.Id is not null)
                batch.Add(manifest.Id);
            if (manifest.Name is not null)
                batch.Add(manifest.Name);
            if (manifest.Group is not null)
                batch.Add(manifest.Group);
        }

        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Scan(instance))
        {
            if (item.Manifest is not { } manifest)
                continue;
            if (manifest.Id is not null)
                installed.Add(manifest.Id);
            if (manifest.Name is not null)
                installed.Add(manifest.Name);
            if (manifest.Group is not null)
                installed.Add(manifest.Group);
        }

        foreach (var (key, manifest) in manifests)
        {
            foreach (var dependency in manifest.Dependencies.Keys)
            {
                if (batch.Contains(dependency) || installed.Contains(dependency))
                    continue;
                throw new HytaleException(
                    $"'{manifests[key].Name ?? key}' requires '{dependency}', which is not in "
                    + "this install and not installed in the instance.");
            }
        }
    }

    private async Task<IReadOnlyList<HytaleModChange>> StageAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        string mods,
        IReadOnlyList<(HytaleResolvedMod Package, string File, string Sha256, long Size)> downloads,
        CancellationToken ct)
    {
        var changes = new List<HytaleModChange>();
        var entries = document.Entries.ToList();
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
                DateTimeOffset.UtcNow);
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
        return changes;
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
                && manifest.Dependencies.Keys.Any(targetNames.Contains))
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
                var manifest = HytaleModArchive.TryReadDirectory(path);
                if (manifest is null)
                    continue;
                result.Add(new ScannedMod(path, actual, true, true, manifest));
                continue;
            }

            if (!IsModArchiveName(actual))
                continue;
            var disabled = actual.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            result.Add(new ScannedMod(
                path,
                actual,
                !disabled,
                false,
                HytaleModArchive.TryRead(path)));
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
        var fileName = item.Enabled
            ? item.ActualName
            : item.ActualName[..^".disabled".Length];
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
            item.Manifest?.Dependencies.Keys.ToArray() ?? []);
    }

    private HytaleContentEntry LocalEntry(ScannedMod item)
    {
        var fileName = item.Enabled ? item.ActualName : item.ActualName[..^".disabled".Length];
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
            item.Manifest?.Dependencies.Keys.ToArray() ?? [],
            DateTimeOffset.UtcNow);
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
        Path.GetFileNameWithoutExtension(fileName) + ".disabled";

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
        HytaleArchiveManifest? Manifest);
}
