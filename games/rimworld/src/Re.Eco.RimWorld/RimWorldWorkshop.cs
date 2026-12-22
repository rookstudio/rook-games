using System.Globalization;
using System.Text.Json;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>One Workshop item the launcher installed and recorded. <see cref="TimeUpdated"/> is
/// Steam's publication stamp at the moment the download settled, so a later stamp from Steam means
/// the item was republished.</summary>
public sealed record RimWorldWorkshopRecordItem(
    ulong Id,
    string PackageId,
    string Name,
    long TimeUpdated,
    DateTimeOffset InstalledAtUtc);

/// <summary>The launcher's durable record of Workshop installs. Steam owns the content; this file
/// only remembers which package id each item became and which build it was.</summary>
public sealed record RimWorldWorkshopRecord(
    int SchemaVersion,
    IReadOnlyList<RimWorldWorkshopRecordItem> Items)
{
    /// <summary>The schema this launcher writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>No recorded items.</summary>
    public static RimWorldWorkshopRecord Empty { get; } =
        new(CurrentSchemaVersion, []);
}

/// <summary>One recorded item compared with Steam's current stamp.</summary>
public sealed record RimWorldWorkshopOutdated(
    ulong Id,
    string PackageId,
    string Name,
    long Recorded,
    long Current)
{
    /// <summary>Whether Steam published a different build than the recorded one.</summary>
    public bool UpdateAvailable => Current != Recorded;
}

/// <summary>What a comparison found.</summary>
public sealed record RimWorldWorkshopReport(
    IReadOnlyList<RimWorldWorkshopRecordItem> Items,
    IReadOnlyList<RimWorldWorkshopOutdated> Updates,
    IReadOnlyList<string> Warnings)
{
    /// <summary>An empty answer at the current shape.</summary>
    public static RimWorldWorkshopReport Empty { get; } = new([], [], []);

    /// <summary>Whether Valve's published-file endpoint answered this comparison. False means the
    /// answer is the local Steam manifest comparison, so it only covers recorded items.</summary>
    public bool CheckedOnline { get; init; }
}

/// <summary>What one install or refresh changed, and the record it produced. The launcher plans
/// <see cref="Record"/> as a kernel step, so the write is journaled like every other RimWorld
/// file.</summary>
public sealed record RimWorldWorkshopInstall(
    IReadOnlyList<RimWorldWorkshopRecordItem> Installed,
    IReadOnlyList<RimWorldWorkshopOutdated> Refreshed,
    IReadOnlyList<string> Warnings,
    ExternalHandoffResult? Handoff)
{
    /// <summary>The record to persist, or null when the operation changed nothing.</summary>
    public RimWorldWorkshopRecord? Record { get; init; }
}

/// <summary>Installs and refreshes RimWorld Workshop content through the Steam client's own
/// download pipeline. It never downloads from a third-party host, never creates a Steam
/// subscription and never writes a game file: it asks Steam, waits for a settled <c>About.xml</c>,
/// and records which package id each item became so the enabled list can name it.</summary>
public sealed class RimWorldWorkshop
{
    /// <summary>The Steam application id every item must belong to.</summary>
    public const uint AppId = RimWorldWorkshopCatalog.AppId;

    private const int MaximumRecordedItems = 4096;

    private readonly string _root;
    private readonly string _recordPath;
    private readonly SteamEnvironment? _steam;
    private readonly IExternalHandoff? _handoff;
    private readonly RimWorldWorkshopCatalog? _catalog;
    private readonly Func<bool> _isGameRunning;
    private readonly TimeSpan _downloadTimeout;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Creates the manager over the launcher's RimWorld data root.</summary>
    /// <param name="dataRoot">The launcher-owned RimWorld data root.</param>
    /// <param name="steam">The discovered Steam environment, or null when Steam is absent.</param>
    /// <param name="handoff">The host-owned external handoff seam used to ask Steam to download;
    /// the module never starts the Steam client itself.</param>
    /// <param name="isGameRunning">Whether RimWorld is running, so an enable can be refused.</param>
    /// <param name="downloadTimeout">How long one item may take to settle.</param>
    /// <param name="delay">The wait used between settle samples; tests replace it.</param>
    /// <param name="catalog">The public Workshop metadata endpoint, or null when an online check
    /// must fall back to the local Steam manifest.</param>
    public RimWorldWorkshop(
        string dataRoot,
        SteamEnvironment? steam = null,
        IExternalHandoff? handoff = null,
        Func<bool>? isGameRunning = null,
        TimeSpan? downloadTimeout = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        RimWorldWorkshopCatalog? catalog = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        _root = Path.GetFullPath(dataRoot);
        _recordPath = Path.Combine(_root, "workshop.json");
        _steam = steam;
        _handoff = handoff;
        _catalog = catalog;
        _isGameRunning = isGameRunning ?? (() => false);
        _downloadTimeout = downloadTimeout ?? TimeSpan.FromMinutes(10);
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
    }

    /// <summary>The file the record lives in.</summary>
    public string RecordPath => _recordPath;

    /// <summary>Reads the record. A missing or unreadable file is an empty record so one damaged
    /// write cannot block the manager.</summary>
    public RimWorldWorkshopRecord Read()
    {
        if (!File.Exists(_recordPath))
            return RimWorldWorkshopRecord.Empty;
        try
        {
            var record = RimWorldAtomicFile.ReadJson<RimWorldWorkshopRecord>(_recordPath);
            if (record is null || record.SchemaVersion > RimWorldWorkshopRecord.CurrentSchemaVersion)
                return RimWorldWorkshopRecord.Empty;
            return record with
            {
                Items = [.. record.Items.Take(MaximumRecordedItems)],
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return RimWorldWorkshopRecord.Empty;
        }
    }

    /// <summary>Compares every recorded item with Steam's own publication stamp. No network call:
    /// Steam already stores the stamp beside the downloaded item.</summary>
    public RimWorldWorkshopReport Outdated()
    {
        var record = Read();
        if (record.Items.Count == 0)
            return RimWorldWorkshopReport.Empty;
        if (_steam is null)
        {
            return new RimWorldWorkshopReport(
                record.Items,
                [],
                ["Steam was not found, so no Workshop item can be compared."]);
        }

        var state = _steam.WorkshopState(AppId);
        var updates = new List<RimWorldWorkshopOutdated>();
        var warnings = new List<string>();
        foreach (var item in record.Items)
        {
            var current = state.Find(item.Id);
            if (current is null)
            {
                warnings.Add(
                    $"Workshop item {item.Id} ('{item.Name}') is no longer on disk; "
                    + "reinstall it to refresh.");
                continue;
            }
            var comparison = new RimWorldWorkshopOutdated(
                item.Id, item.PackageId, item.Name, item.TimeUpdated, current.TimeUpdated);
            if (comparison.UpdateAvailable)
                updates.Add(comparison);
        }

        return new RimWorldWorkshopReport(record.Items, updates, warnings);
    }

    /// <summary>Compares every installed Workshop mod with Steam. The local stamp is the
    /// <c>appworkshop_294100.acf</c> build Steam downloaded; when <paramref name="online"/> is true,
    /// Valve's public published-file endpoint supplies the current publication stamp. A remote
    /// stamp newer than the local one is an available update. An unavailable Steam client, missing
    /// catalogue or failed request returns the local comparison with a warning instead of throwing,
    /// so a network problem never blocks a status command.</summary>
    /// <param name="installed">Every installed mod; only Workshop entries with a published file id
    /// are compared.</param>
    /// <param name="online">Whether to consult Valve's public endpoint in addition to the local
    /// Steam manifest.</param>
    /// <param name="ct">Cancels the online requests.</param>
    public async Task<RimWorldWorkshopReport> CheckAsync(
        IReadOnlyList<RimWorldMod> installed,
        bool online,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installed);
        var considered = Considered(installed);
        var offline = CheckOffline(considered);
        if (!online)
            return offline;
        return await CheckOnlineAsync(considered, offline, ct).ConfigureAwait(false);
    }

    /// <summary>Asks Steam to download each item, waits for a settled <c>About.xml</c>, and records
    /// the package id it became. An already-current item is not re-downloaded.</summary>
    public Task<RimWorldWorkshopInstall> InstallAsync(
        IReadOnlyList<ulong> ids,
        bool allowLaunch,
        CancellationToken ct = default) =>
        InstallCoreAsync(ids, allowLaunch, forceDownload: false, ct: ct);

    private async Task<RimWorldWorkshopInstall> InstallCoreAsync(
        IReadOnlyList<ulong> ids,
        bool allowLaunch,
        bool forceDownload,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            throw new InvalidOperationException("No Workshop item was named.");
        if (_steam is null)
            throw new InvalidOperationException("Steam was not found; Workshop content cannot be fetched.");
        if (!allowLaunch)
        {
            throw new InvalidOperationException(
                "Fetching Workshop content starts the Steam client; re-run with --allow-launch.");
        }
        if (_handoff is null)
        {
            throw new InvalidOperationException(
                "The host has no external handoff service, so the Steam client cannot be asked to "
                + "download Workshop content.");
        }

        var record = Read();
        var recorded = record.Items.ToDictionary(item => item.Id);
        var wanted = ids.Distinct().ToArray();
        var missing = forceDownload
            ? wanted
            : wanted
                .Where(id => !recorded.ContainsKey(id) || _steam.WorkshopItem(AppId, id) is null)
                .ToArray();
        var warnings = new List<string>();
        ExternalHandoffResult? handoff = null;
        if (missing.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(_steam.Executable))
            {
                throw new InvalidOperationException(
                    "The Steam client executable was not found; Workshop content cannot be fetched.");
            }
            var request = RimWorldSteamHandoff.DownloadWorkshop(_steam, AppId, missing);
            handoff = await _handoff.HandoffAsync(request, ct).ConfigureAwait(false);
            if (!handoff.Started)
            {
                throw new InvalidOperationException(
                    "The Steam client did not accept the Workshop download request: "
                    + RimWorldSteamHandoff.ErrorText(handoff));
            }
        }

        var installed = new List<RimWorldWorkshopRecordItem>();
        foreach (var id in wanted)
        {
            ct.ThrowIfCancellationRequested();
            var root = await WaitForSettledItemAsync(id, ct).ConfigureAwait(false);
            var about = RimWorldAboutReader.Read(root);
            if (about.About is null)
            {
                warnings.Add(
                    $"Workshop item {id} downloaded but its About.xml is unreadable: "
                    + (about.Issue?.Message ?? "unknown reason"));
                continue;
            }

            var stamp = _steam.WorkshopState(AppId).Find(id)?.TimeUpdated ?? 0;
            var entry = new RimWorldWorkshopRecordItem(
                id, about.About.PackageId, about.About.Name, stamp, DateTimeOffset.UtcNow);
            recorded[id] = entry;
            installed.Add(entry);
        }

        var next = new RimWorldWorkshopRecord(
            RimWorldWorkshopRecord.CurrentSchemaVersion,
            [.. recorded.Values
                .OrderBy(item => item.PackageId, StringComparer.OrdinalIgnoreCase)
                .Take(MaximumRecordedItems)]);
        return new RimWorldWorkshopInstall(installed, [], warnings, handoff)
        {
            Record = installed.Count > 0 ? next : null,
        };
    }

    /// <summary>Re-downloads every recorded item Steam reports as a different build and updates the
    /// recorded stamp. An item with no recorded update is left alone.</summary>
    public async Task<RimWorldWorkshopInstall> UpdateAsync(
        bool allowLaunch,
        CancellationToken ct = default)
    {
        var report = Outdated();
        if (report.Updates.Count == 0)
            return new RimWorldWorkshopInstall([], [], report.Warnings, null);

        var result = await InstallAsync(
                [.. report.Updates.Select(update => update.Id)], allowLaunch, ct)
            .ConfigureAwait(false);
        return result with
        {
            Refreshed = report.Updates,
            Warnings = [.. report.Warnings, .. result.Warnings],
        };
    }

    /// <summary>Checks every installed Workshop mod and re-downloads each update row through Steam,
    /// including items this launcher never recorded. The resulting package ids and fresh local
    /// stamps are returned as the record to persist. A failed online check still refreshes the
    /// updates the local Steam manifest can prove.</summary>
    /// <param name="installed">Every installed mod; only Workshop entries with a published file id
    /// are checked and updated.</param>
    /// <param name="online">Whether the check may ask Valve's public endpoint for current
    /// publication stamps.</param>
    /// <param name="allowLaunch">Whether the Steam client may be started to perform the
    /// download.</param>
    /// <param name="ct">Cancels the check and download.</param>
    public async Task<RimWorldWorkshopInstall> UpdateAsync(
        IReadOnlyList<RimWorldMod> installed,
        bool online,
        bool allowLaunch,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installed);
        var report = await CheckAsync(installed, online, ct).ConfigureAwait(false);
        if (report.Updates.Count == 0)
            return new RimWorldWorkshopInstall([], [], report.Warnings, null);

        var result = await InstallCoreAsync(
                [.. report.Updates.Select(update => update.Id)],
                allowLaunch,
                forceDownload: true,
                ct: ct)
            .ConfigureAwait(false);
        return result with
        {
            Refreshed = report.Updates,
            Warnings = [.. report.Warnings, .. result.Warnings],
        };
    }

    private static IReadOnlyList<RimWorldMod> Considered(IReadOnlyList<RimWorldMod> installed)
    {
        var seen = new HashSet<ulong>();
        var considered = new List<RimWorldMod>();
        foreach (var mod in installed)
        {
            if (mod.Source != RimWorldModSource.Workshop
                || mod.PublishedFileId is not { } id
                || !seen.Add(id))
            {
                continue;
            }
            considered.Add(mod);
        }
        return considered;
    }

    private RimWorldWorkshopReport CheckOffline(IReadOnlyList<RimWorldMod> installed)
    {
        var report = Outdated();
        if (installed.Count == 0)
            return report;
        var recorded = report.Items.Select(item => item.Id).ToHashSet();
        var unrecorded = installed.Count(mod => !recorded.Contains(mod.PublishedFileId!.Value));
        if (unrecorded == 0)
            return report;
        return report with
        {
            Warnings =
            [
                .. report.Warnings,
                unrecorded.ToString(CultureInfo.InvariantCulture)
                + " installed Workshop item(s) are not recorded by this launcher, so they cannot "
                + "be compared offline.",
            ],
        };
    }

    private async Task<RimWorldWorkshopReport> CheckOnlineAsync(
        IReadOnlyList<RimWorldMod> installed,
        RimWorldWorkshopReport offline,
        CancellationToken ct)
    {
        if (_steam is null)
        {
            return OfflineFallback(
                offline,
                "Steam was not found, so no Workshop update can be checked online.");
        }
        if (_catalog is null)
        {
            return OfflineFallback(
                offline,
                "No Workshop catalogue is configured, so no update can be checked online.");
        }

        var ids = installed.Select(mod => mod.PublishedFileId!.Value).Distinct().ToArray();
        if (ids.Length == 0)
            return offline;

        var warnings = new List<string>(offline.Warnings);
        var recorded = offline.Items.Select(item => item.Id).ToHashSet();
        var state = _steam.WorkshopState(AppId);
        var local = new Dictionary<ulong, long>();
        foreach (var id in ids)
        {
            var item = state.Find(id);
            if (item is null)
            {
                if (!recorded.Contains(id))
                {
                    warnings.Add(
                        "Workshop item "
                        + id.ToString(CultureInfo.InvariantCulture)
                        + " has no local Steam update stamp; reinstall it to record one.");
                }
                continue;
            }
            local[id] = item.TimeUpdated;
        }

        var entries = new Dictionary<ulong, RimWorldWorkshopEntry>();
        try
        {
            for (var offset = 0; offset < ids.Length; offset += RimWorldWorkshopCatalog.MaxIdsPerRequest)
            {
                var chunk = ids
                    .Skip(offset)
                    .Take(RimWorldWorkshopCatalog.MaxIdsPerRequest)
                    .ToArray();
                var resolution = await _catalog.ResolveAsync(chunk, ct).ConfigureAwait(false);
                warnings.AddRange(resolution.Warnings);
                foreach (var entry in resolution.Entries)
                    entries[entry.Id] = entry;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException
            or JsonException or IOException or OperationCanceledException or TimeoutException)
        {
            return OfflineFallback(
                offline,
                "Workshop updates could not be checked online; showing the offline result: "
                + exception.Message);
        }

        var updates = new List<RimWorldWorkshopOutdated>();
        foreach (var mod in installed)
        {
            var id = mod.PublishedFileId!.Value;
            if (!local.TryGetValue(id, out var stamp)
                || !entries.TryGetValue(id, out var entry)
                || entry.TimeUpdated <= stamp)
            {
                continue;
            }
            updates.Add(new RimWorldWorkshopOutdated(
                id, mod.PackageId, mod.Name, stamp, entry.TimeUpdated));
        }

        return new RimWorldWorkshopReport(
            offline.Items,
            [.. updates.OrderBy(update => update.Id)],
            warnings)
        {
            CheckedOnline = true,
        };
    }

    private static RimWorldWorkshopReport OfflineFallback(
        RimWorldWorkshopReport offline,
        string warning) =>
        offline with
        {
            Warnings = [.. offline.Warnings, warning],
            CheckedOnline = false,
        };

    /// <summary>Refuses an enable while RimWorld owns <c>ModsConfig.xml</c>.</summary>
    public void RefuseWhileRunning()
    {
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "RimWorld is running. Close it before changing enabled mods, then run the command "
                + "again.");
        }
    }

    private async Task<string> WaitForSettledItemAsync(ulong id, CancellationToken ct)
    {
        await SteamWorkshopSettle.WaitForStableAsync(
                () => Sample(id),
                _downloadTimeout,
                "Steam did not finish Workshop item "
                + id.ToString(CultureInfo.InvariantCulture)
                + " in time. Check the Steam Downloads page, then run the command again.",
                delay: _delay,
                ct: ct)
            .ConfigureAwait(false);

        var itemRoot = _steam!.WorkshopItem(AppId, id)
            ?? throw new TimeoutException(
                "Steam reported Workshop item "
                + id.ToString(CultureInfo.InvariantCulture)
                + " but its directory is gone.");
        return FindModRoot(itemRoot)
            ?? throw new TimeoutException(
                "Workshop item "
                + id.ToString(CultureInfo.InvariantCulture)
                + " downloaded without an About/About.xml.");
    }

    /// <summary>What one poll observes: the item is only sampled once its mod folder and About file
    /// exist, so a half-extracted download never looks stable.</summary>
    private (int Files, long Bytes)? Sample(ulong id)
    {
        var itemRoot = _steam!.WorkshopItem(AppId, id);
        if (itemRoot is null)
            return null;
        var modRoot = FindModRoot(itemRoot);
        if (modRoot is null)
            return null;
        var fingerprint = Fingerprint(modRoot);
        return fingerprint.Files > 0 ? fingerprint : null;
    }

    /// <summary>Finds the folder that owns <c>About/About.xml</c>. One wrapper directory is
    /// allowed, which is how most Workshop items are packed.</summary>
    public static string? FindModRoot(string itemRoot)
    {
        if (!Directory.Exists(itemRoot))
            return null;
        try
        {
            foreach (var about in Directory.EnumerateFiles(
                itemRoot, "About.xml", SearchOption.AllDirectories))
            {
                var parent = Path.GetDirectoryName(about);
                if (parent is null
                    || !string.Equals(Path.GetFileName(parent), "About", StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(itemRoot, about);
                if (relative.Count(character =>
                        character == '/' || character == Path.DirectorySeparatorChar) > 2)
                    continue;
                return Path.GetDirectoryName(parent);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    private static (int Files, long Bytes) Fingerprint(string directory)
    {
        var files = 0;
        long bytes = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(
                directory, "*", SearchOption.AllDirectories))
            {
                files++;
                bytes += new FileInfo(path).Length;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return (files, bytes);
    }

    /// <summary>Plans the record as one kernel step under the launcher's RimWorld data root. The
    /// journal is the only writer, exactly like every other file this module owns.</summary>
    public void Save(RimWorldWorkshopRecord record, IRimWorldJournal journal)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(journal);
        journal.Apply([RimWorldSteps.Write(_root, "workshop.json", SerializeRecord(record))]);
    }

    /// <summary>The exact bytes the record file holds, so the caller can plan one journaled
    /// write instead of a direct file mutation.</summary>
    public static byte[] SerializeRecord(RimWorldWorkshopRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return RimWorldAtomicFile.SerializeJson(record);
    }
}
