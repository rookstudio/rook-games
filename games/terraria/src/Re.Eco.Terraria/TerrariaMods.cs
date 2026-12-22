using Re.GameKit;
using System.Globalization;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>Reads and writes the mods tModLoader loads. Workshop files stay under Steam's content
/// directory; the only file this launcher owns is <c>Mods/enabled.json</c>. Installing a named mod
/// asks the host to hand the Workshop download request to the Steam client, waits for the content
/// to settle, then adds its internal name and resolved dependencies to that list.</summary>
public sealed class TerrariaMods(
    TerrariaLayout layout,
    SteamEnvironment? environment,
    IExternalHandoff? handoff,
    TerrariaModCatalog? catalog,
    Func<bool>? isGameRunning = null,
    TimeSpan? downloadTimeout = null,
    ITerrariaModFileApply? apply = null,
    IProcessQuery? processes = null,
    Func<string?>? installedTModLoaderVersion = null)
{
    private readonly TimeSpan _downloadTimeout = downloadTimeout ?? TimeSpan.FromMinutes(3);
    private readonly Func<bool> _isGameRunning = isGameRunning
        ?? (() => TerrariaProcess.IsRunning(processes));
    private readonly Func<string?> _installedVersion = installedTModLoaderVersion
        ?? (() => environment?.FindApp(TerrariaSteam.TModLoaderAppId) is { } app
            ? TerrariaInstallProbe.InstalledBuild(app.InstallDirectory)
            : null);
    private IReadOnlyList<TerrariaModIssue> _lastIssues = [];

    /// <summary>Issues from the most recent listing, so a product surface can show skipped or
    /// ambiguous files without hiding the valid mods.</summary>
    public IReadOnlyList<TerrariaModIssue> LastIssues => _lastIssues;

    /// <summary>Lists one row per internal mod name, preferring the Workshop copy with the highest
    /// version and reporting whether <c>enabled.json</c> contains it.</summary>
    public async Task<IReadOnlyList<TerrariaMod>> ListAsync(CancellationToken ct) =>
        (await ListWithIssuesAsync(ct).ConfigureAwait(false)).Mods;

    /// <summary>Lists valid mods and the malformed/ambiguous files that were skipped.</summary>
    public async Task<TerrariaModsView> ListWithIssuesAsync(CancellationToken ct)
    {
        var issues = new List<TerrariaModIssue>();
        var enabled = await ReadEnabledAsync(ct).ConfigureAwait(false);
        var installed = _installedVersion();
        var discovered = new Dictionary<string, TerrariaMod>(StringComparer.OrdinalIgnoreCase);

        foreach (var content in environment?.WorkshopContents(TerrariaSteam.TModLoaderAppId) ?? [])
        {
            foreach (var item in SafeDirectories(content))
            {
                if (!ulong.TryParse(
                    Path.GetFileName(item), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var workshopId))
                {
                    continue;
                }
                foreach (var file in TmodCandidates(item))
                {
                    if (!TerrariaTmodFile.TryRead(file, out var metadata) || metadata is null)
                    {
                        issues.Add(new TerrariaModIssue(
                            file, "The file is not a readable .tmod archive."));
                        continue;
                    }

                    // tModLoader offers only archives from the installed release stream and no
                    // newer loader build. A skipped build is evidence, not a mod row.
                    var nameError = TerrariaModName.Validate(metadata.Name);
                    if (nameError is not null)
                    {
                        issues.Add(new TerrariaModIssue(file, nameError));
                        continue;
                    }
                    if (!TerrariaTmodFile.IsSelectable(metadata, installed))
                    {
                        issues.Add(new TerrariaModIssue(
                            file,
                            $"'{metadata.Name}' targets tModLoader {metadata.TModLoaderVersion}, "
                            + $"which {installed} cannot load."));
                        continue;
                    }

                    AddPreferred(discovered, new TerrariaMod(
                        metadata.Name,
                        metadata.Name,
                        metadata.Version,
                        enabled.Contains(metadata.Name),
                        "workshop",
                        workshopId,
                        file), issues);
                }
            }
        }

        foreach (var file in TmodCandidates(layout.Mods))
        {
            if (!TerrariaTmodFile.TryRead(file, out var metadata) || metadata is null)
            {
                issues.Add(new TerrariaModIssue(
                    file, "The file is not a readable .tmod archive."));
                continue;
            }
            var nameError = TerrariaModName.Validate(metadata.Name);
            if (nameError is not null)
            {
                issues.Add(new TerrariaModIssue(file, nameError));
                continue;
            }
            if (!TerrariaTmodFile.IsSelectable(metadata, installed))
            {
                issues.Add(new TerrariaModIssue(
                    file,
                    $"'{metadata.Name}' targets tModLoader {metadata.TModLoaderVersion}, "
                    + $"which {installed} cannot load."));
                continue;
            }
            AddPreferred(discovered, new TerrariaMod(
                metadata.Name, metadata.Name, metadata.Version,
                enabled.Contains(metadata.Name), "local", null, file), issues);
        }

        _lastIssues = issues;
        return new TerrariaModsView(
            discovered.Values
                .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray())
        {
            Issues = issues,
        };
    }

    /// <summary>Enables or disables one installed mod. Returns false when no mod has that internal
    /// name, so a typo is a visible failure rather than a silent no-op.</summary>
    public async Task<bool> SetEnabledAsync(string name, bool enabled, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (TerrariaModName.Validate(name) is not null)
            return false;
        RefuseWhileRunning();
        var mods = await ListAsync(ct).ConfigureAwait(false);
        var mod = mods.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        if (mod is null)
            return false;

        var set = await ReadEnabledAsync(ct).ConfigureAwait(false);
        if (enabled)
            set.Add(mod.Name);
        else
            set.Remove(mod.Name);
        await WriteEnabledAsync(set, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Resolves names/ids, downloads missing Workshop items through Steam, waits for the
    /// content to settle, and enables the requested mods plus their dependencies.</summary>
    public async Task<TerrariaModInstallResult> InstallAsync(
        IReadOnlyList<string> specs,
        bool force,
        IProgress<TerrariaProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(specs);
        if (specs.Count == 0)
            throw new ArgumentException("At least one mod id or name is required.", nameof(specs));
        if (environment is null || handoff is null)
            throw new InvalidOperationException(
                "Steam was not found. Terraria mods are installed through the Steam client.");
        if (string.IsNullOrWhiteSpace(environment.Executable))
            throw new InvalidOperationException("The Steam client executable is unavailable.");

        var requested = new List<TerrariaModInfo>();
        var dependencies = new List<TerrariaModInfo>();
        var warnings = new List<string>();
        var directWorkshopIds = new List<ulong>();
        foreach (var raw in specs)
        {
            var spec = raw.Trim();
            if (string.IsNullOrWhiteSpace(spec))
                continue;
            if (ulong.TryParse(spec, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                directWorkshopIds.Add(id);
                if (catalog is not null
                    && await catalog.FindAsync(spec, ct).ConfigureAwait(false) is { } info)
                {
                    Merge(requested, info);
                    if (info.References.Count > 0)
                    {
                        var (closure, idWarnings) = await catalog
                            .ResolveClosureAsync(info.InternalName, ct)
                            .ConfigureAwait(false);
                        warnings.AddRange(idWarnings);
                        foreach (var dependency in closure.Skip(1))
                            Merge(dependencies, dependency);
                    }
                }
                continue;
            }

            if (catalog is null)
                throw new InvalidOperationException(
                    $"Cannot resolve mod name '{spec}' without the public mod catalog. "
                    + "Pass its Steam Workshop id instead.");
            var (mods, closureWarnings) = await catalog.ResolveClosureAsync(spec, ct)
                .ConfigureAwait(false);
            warnings.AddRange(closureWarnings);
            if (mods.Count == 0)
                throw new InvalidOperationException($"No tModLoader mod matched '{spec}'.");
            Merge(requested, mods[0]);
            foreach (var dependency in mods.Skip(1))
                Merge(dependencies, dependency);
        }

        if (requested.Count == 0 && directWorkshopIds.Count == 0)
            throw new ArgumentException("No mod id or name was provided.", nameof(specs));

        // Names in the requested list are already resolved; numeric ids may only be resolvable
        // after download, so keep them in the download request and discover their names from the
        // .tmod files.
        var known = requested.Concat(dependencies).ToArray();
        var ids = directWorkshopIds
            .Concat(known.Select(mod => mod.WorkshopId))
            .Distinct()
            .ToArray();
        var before = ids.ToDictionary(id => id, Fingerprint);
        // A directory can exist while its .tmod files are partial or absent. Use the
        // same settled fingerprint that gates enabling, so a cancel-then-retry requeues the item.
        var missing = ids
            .Where(id => force || Fingerprint(id) is null)
            .ToArray();

        SteamCommandResult steamResult;
        if (missing.Length == 0)
        {
            steamResult = new SteamCommandResult(
                true, 0, string.Empty, "The requested Workshop content is already installed.");
        }
        else
        {
            progress?.Report(new TerrariaProgress("Queuing Steam Workshop downloads", 0.05));
            var raw = await handoff.HandoffAsync(
                TerrariaSteamHandoff.DownloadWorkshop(
                    environment,
                    TerrariaSteam.TModLoaderAppId,
                    missing),
                ct).ConfigureAwait(false);
            steamResult = TerrariaSteamHandoff.ToSteamCommandResult(raw);
            if (!steamResult.AwaitingSteam)
            {
                throw new InvalidOperationException(
                    "Steam did not accept the Workshop download request: "
                    + (string.IsNullOrWhiteSpace(steamResult.Error)
                        ? steamResult.Output
                        : steamResult.Error));
            }

            for (var index = 0; index < missing.Length; index++)
            {
                var id = missing[index];
                var start = 0.05 + (0.9 * index / Math.Max(1, missing.Length));
                await WaitForDownloadAsync(
                    id,
                    before[id],
                    progress,
                    start,
                    0.9 / Math.Max(1, missing.Length),
                    ct).ConfigureAwait(false);
                if (catalog is not null && !known.Any(mod => mod.WorkshopId == id))
                {
                    var info = await catalog.FindAsync(
                        id.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                    if (info is not null)
                        Merge(requested, info);
                }
            }
        }

        // A numeric id with an unavailable catalog still gets enabled from the downloaded archive.
        // An item that settled without one compatible archive is a failure, not an empty success.
        var installedBuild = _installedVersion();
        var unresolvedIds = new List<ulong>();
        foreach (var id in ids)
        {
            var item = environment?.WorkshopItem(TerrariaSteam.TModLoaderAppId, id);
            if (item is null)
            {
                unresolvedIds.Add(id);
                continue;
            }
            if (requested.Any(mod => mod.WorkshopId == id)
                || dependencies.Any(mod => mod.WorkshopId == id))
            {
                continue;
            }

            var usable = 0;
            foreach (var archive in TmodArchives(item))
            {
                if (TerrariaModName.Validate(archive.Metadata.Name) is not null
                    || !TerrariaTmodFile.IsSelectable(archive.Metadata, installedBuild))
                {
                    continue;
                }
                usable++;
                if (requested.Concat(dependencies).Any(mod => string.Equals(
                        mod.InternalName,
                        archive.Metadata.Name,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                requested.Add(new TerrariaModInfo(
                    id,
                    archive.Metadata.Name,
                    archive.Metadata.Name,
                    archive.Metadata.Version,
                    []));
            }
            if (usable == 0)
                unresolvedIds.Add(id);
        }

        RefuseWhileRunning();
        if (unresolvedIds.Count > 0)
        {
            throw new InvalidOperationException(
                "Steam did not provide settled content compatible with this install for: "
                + string.Join(", ", unresolvedIds)
                + ". Nothing was enabled; retry after Steam finishes the download.");
        }

        var unresolved = requested.Concat(dependencies)
            .Where(mod => !HasSettledFile(mod, installedBuild))
            .ToArray();
        if (unresolved.Length > 0)
        {
            throw new InvalidOperationException(
                "Steam did not provide settled content for: "
                + string.Join(", ", unresolved.Select(mod => mod.InternalName))
                + ". Nothing was enabled; retry after Steam finishes the download.");
        }

        var enabled = await ReadEnabledAsync(ct).ConfigureAwait(false);
        foreach (var mod in requested.Concat(dependencies))
            enabled.Add(mod.EnabledName);
        await WriteEnabledAsync(enabled, ct).ConfigureAwait(false);
        progress?.Report(new TerrariaProgress("Mods enabled in tModLoader", 1.0));

        return new TerrariaModInstallResult(
            requested, dependencies, enabled.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            warnings, steamResult);
    }

    /// <summary>Re-downloads every installed Workshop mod and enables it again. This is an
    /// explicit refresh, not a subscription: Steam does not auto-update items downloaded through
    /// <c>workshop_download_item</c>, so the user chooses when to refresh.</summary>
    public async Task<TerrariaModInstallResult> UpdateAsync(
        IProgress<TerrariaProgress>? progress,
        CancellationToken ct)
    {
        var installed = await ListAsync(ct).ConfigureAwait(false);
        var workshop = installed
            .Where(mod => mod.WorkshopId is not null)
            .Select(mod => mod.WorkshopId!.Value.ToString(CultureInfo.InvariantCulture))
            .Distinct()
            .ToArray();
        if (workshop.Length == 0)
            throw new InvalidOperationException(
                "No Workshop-installed mods were found; nothing to update.");
        return await InstallAsync(workshop, force: true, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Refuses a mod-set edit while the game owns the same file. The caller sees an
    /// actionable error instead of a write that tModLoader overwrites on exit.</summary>
    private void RefuseWhileRunning()
    {
        if (_isGameRunning())
            throw new InvalidOperationException(
                "tModLoader is running. Close it before changing enabled mods, then run the "
                + "command again.");
    }

    /// <summary>Reads <c>enabled.json</c>. A missing file is an empty set: tModLoader uses the same
    /// meaning on first launch.</summary>
    public Task<HashSet<string>> ReadEnabledAsync(CancellationToken ct) =>
        TerrariaEnabledFile.ReadAsync(layout.EnabledFile, ct);

    /// <summary>Writes a stable, sorted <c>enabled.json</c>; tModLoader rewrites it itself on exit,
    /// so the format only has to stay readable by both sides. When the build wired a kernel apply,
    /// the write is routed through the plan/apply that journals it under the declared data root;
    /// otherwise the file is written directly, which is what the ecosystem's own tests exercise.</summary>
    public async Task WriteEnabledAsync(IEnumerable<string> names, CancellationToken ct)
    {
        RefuseWhileRunning();
        var ordered = TerrariaEnabledFile.Normalize(names);
        if (apply is not null)
        {
            await apply.WriteEnabledAsync(ordered, ct).ConfigureAwait(false);
            return;
        }
        Directory.CreateDirectory(layout.Mods);
        await AtomicFile.WriteAsync(
            layout.EnabledFile,
            TerrariaEnabledFile.Render(ordered),
            ct: ct).ConfigureAwait(false);
    }

    private async Task WaitForDownloadAsync(
        ulong id,
        WorkshopFingerprint? before,
        IProgress<TerrariaProgress>? progress,
        double start,
        double span,
        CancellationToken ct)
    {
        await Re.Steam.SteamWorkshopSettle.WaitForStableAsync(
                () =>
                {
                    var current = Fingerprint(id);
                    // A download this command did not start may already be complete, so the first
                    // observation is compared with what existed before the request.
                    return current is { Files: > 0, Bytes: > 0 }
                        && (before is null || current != before)
                            ? current
                            : null;
                },
                _downloadTimeout,
                $"Steam did not finish downloading Workshop item {id} in time. "
                + "Check the Steam Downloads page, then run the command again.",
                onWaiting: () => progress?.Report(new TerrariaProgress(
                    $"Waiting for Steam to download Workshop item {id}",
                    Math.Min(0.95, start + (span * 0.5)))),
                ct: ct)
            .ConfigureAwait(false);
        progress?.Report(new TerrariaProgress(
            $"Downloaded Workshop item {id}", Math.Min(0.95, start + span)));
    }

    private bool HasSettledFile(TerrariaModInfo mod, string? installedBuild)
    {
        var item = mod.WorkshopId is { } workshop
            ? environment?.WorkshopItem(TerrariaSteam.TModLoaderAppId, workshop)
            : null;
        return item is not null
            && TmodArchives(item).Any(archive => string.Equals(
                archive.Metadata.Name,
                mod.InternalName,
                StringComparison.OrdinalIgnoreCase)
                && TerrariaTmodFile.IsSelectable(archive.Metadata, installedBuild));
    }

    private WorkshopFingerprint? Fingerprint(ulong itemId)
    {
        var item = environment?.WorkshopItem(TerrariaSteam.TModLoaderAppId, itemId);
        if (item is null || HasTransientFiles(item))
            return null;
        var files = TmodArchives(item);
        if (files.Length == 0)
            return null;
        return new WorkshopFingerprint(
            files.Length,
            files.Sum(file => new FileInfo(file.Path).Length),
            files.Max(file => File.GetLastWriteTimeUtc(file.Path).Ticks));
    }

    /// <summary>Every <c>.tmod</c> path under one item. A partial or placeholder file is not
    /// eligible to be enabled, even if its size and timestamp are stable; readability is checked
    /// once, by the same header reader the listing and settle checks use.</summary>
    private static string[] TmodCandidates(string directory)
    {
        if (!Directory.Exists(directory))
            return [];
        try
        {
            return Directory.GetFiles(directory, "*.tmod", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (string Path, TerrariaTmodMetadata Metadata)[] TmodArchives(string directory)
    {
        var archives = new List<(string, TerrariaTmodMetadata)>();
        foreach (var file in TmodCandidates(directory))
        {
            if (TerrariaTmodFile.TryRead(file, out var metadata) && metadata is not null)
                archives.Add((file, metadata));
        }
        return archives.ToArray();
    }

    /// <summary>Steam may leave a temporary file while an item is still being written. A stable
    /// size with a temp file present is not a completed download.</summary>
    private static bool HasTransientFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Any(file => Path.GetExtension(file).ToLowerInvariant() is
                    ".tmp" or ".part" or ".partial" or ".crdownload");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static IEnumerable<string> SafeDirectories(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateDirectories(directory).ToArray()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void AddPreferred(
        Dictionary<string, TerrariaMod> mods,
        TerrariaMod candidate,
        List<TerrariaModIssue> issues)
    {
        if (!mods.TryGetValue(candidate.Name, out var existing))
        {
            mods[candidate.Name] = candidate;
            return;
        }

        if (candidate.WorkshopId is not null
            && existing.WorkshopId is not null
            && candidate.WorkshopId != existing.WorkshopId)
        {
            issues.Add(new TerrariaModIssue(
                candidate.Path,
                $"Internal name '{candidate.Name}' is provided by Workshop items "
                + $"{existing.WorkshopId} and {candidate.WorkshopId}; the newer copy wins."));
        }

        if (CompareVersion(candidate.Version, existing.Version) > 0
            || (candidate.Source == "workshop" && existing.Source != "workshop"))
        {
            mods[candidate.Name] = candidate;
        }
    }

    private static int CompareVersion(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        for (var i = 0; i < Math.Min(leftParts.Length, rightParts.Length); i++)
        {
            var leftIsNumber = int.TryParse(leftParts[i], out var leftNumber);
            var rightIsNumber = int.TryParse(rightParts[i], out var rightNumber);
            var comparison = leftIsNumber && rightIsNumber
                ? leftNumber.CompareTo(rightNumber)
                : string.CompareOrdinal(leftParts[i], rightParts[i]);
            if (comparison != 0)
                return comparison;
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static void Merge(List<TerrariaModInfo> target, TerrariaModInfo value)
    {
        if (!target.Any(existing => string.Equals(
            existing.InternalName, value.InternalName, StringComparison.OrdinalIgnoreCase)))
        {
            target.Add(value);
        }
    }

    private readonly record struct WorkshopFingerprint(int Files, long Bytes, long Ticks);
}
