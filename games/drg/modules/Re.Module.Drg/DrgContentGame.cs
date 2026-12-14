using System.Globalization;
using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>DRG's content capability over its named profiles, the content-addressed mod library and
/// the existing mod.io provider. A profile is DRG's instance-like model, so the profile name is the
/// content instance id. Listing, search and resolution read local state or catalogue metadata; an
/// apply installs the exact resolved closure through <see cref="DrgMods.AddAsync"/>, and the
/// existing <c>rl drg mods apply</c> command remains the deploy step for the game.</summary>
internal sealed class DrgContentGame(
    DrgProfiles profiles,
    DrgMods mods,
    Func<CancellationToken, Task>? deploy = null) : IContentGame, IContentApply
{
    private readonly Func<CancellationToken, Task> _deploy =
        deploy ?? (ct => mods.ApplyAsync(force: false, ct));

    internal const string Provider = "modio";
    internal const string ProviderPrefix = Provider + ":";
    internal const string ConflictDuplicate = "duplicate";
    internal const string ConflictMissing = "missing";

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code the resolver emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKindMap = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictDuplicate, ContentSortConflictKinds.Duplicate),
            new(ConflictMissing, ContentSortConflictKinds.Missing),
        });

    private static readonly ContentPolicy Policy = new(
        Install: ContentVersionPolicies.LatestCompatible,
        Pack: ContentVersionPolicies.Exact,
        ResolveDependencies: true,
        CheckUpdates: true);

    private static readonly ContentSource[] Sources =
    [
        new("modio", "https://mod.io", "mod.io Deep Rock Galactic catalogue and metadata"),
        new("cdn", "https://g-2475.modapi.io", "mod.io file downloads"),
    ];

    /// <inheritdoc />
    public string GameId => DrgGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var result = new List<ContentProfile>();
        foreach (var profile in profiles.List())
        {
            ct.ThrowIfCancellationRequested();
            var document = profiles.TryRead(profile.Name);
            result.Add(new ContentProfile(
                GameId,
                profile.Name,
                profile.Name,
                null,
                document?.Mods.Select(Entry).ToArray() ?? [],
                Policy)
            {
                Sources = Sources,
            });
        }
        return Task.FromResult<IReadOnlyList<ContentProfile>>(result);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!string.IsNullOrWhiteSpace(query.InstanceId))
            Profile(query.InstanceId);
        if (!string.IsNullOrWhiteSpace(query.Source)
            && !string.Equals(query.Source, Provider, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Unknown DRG content source '{query.Source}'. Deep Rock Galactic uses mod.io.");
        }

        var limit = Math.Clamp(query.Limit, 1, 100);
        var page = Math.Max(1, query.Page);
        var hits = await mods
            .SearchAsync(query.Query ?? string.Empty, limit, (page - 1) * limit, ct)
            .ConfigureAwait(false);
        return hits.Select(hit => new ContentPackage(
            hit.Key,
            hit.Name,
            ContentKinds.Mod,
            hit.Version,
            Provider,
            hit.Summary)
        {
            Facts = Facts(hit),
        }).ToArray();
    }

    /// <inheritdoc />
    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var profile = Profile(request.InstanceId);
        if (!profile.Readable)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Profile '{profile.Name}' cannot be read; repair its document and retry.");
        }

        var selections = Selections(request.Selections);
        var resolved = await ResolveAllAsync(selections, ct).ConfigureAwait(false);
        var packages = new Dictionary<string, ContentPackage>(StringComparer.Ordinal);
        var conflicts = new List<ContentConflict>();
        var warnings = new List<string>();
        var seen = new HashSet<long>();
        foreach (var item in resolved)
        {
            var resolution = item.Resolution;
            if (!seen.Add(resolution.Main.ModId))
            {
                conflicts.Add(ConflictKindMap.Conflict(
                    Key(resolution.Main),
                    ConflictDuplicate,
                    $"mod.io mod '{resolution.Main.Name}' is selected more than once."));
                continue;
            }

            AddClosure(resolution, packages);
            foreach (var warning in resolution.Warnings)
                conflicts.Add(ConflictKindMap.Conflict(
                    Key(resolution.Main), ConflictMissing, warning));
        }

        var installed = profiles.TryRead(profile.Name)?.Mods
            .Where(mod => mod.ModIoModId is not null)
            .Select(mod => mod.ModIoModId!.Value)
            .ToHashSet() ?? new HashSet<long>();
        foreach (var main in resolved.Select(item => item.Resolution.Main).Where(main =>
                     installed.Contains(main.ModId)))
        {
            warnings.Add($"mod.io mod '{main.Name}' is already in profile '{profile.Name}'.");
        }

        var ids = selections.Select(selection => selection.PackageId).ToArray();
        return new ContentResolution(
            conflicts.Count == 0,
            packages.Values.ToArray(),
            $"rl content install {string.Join(',', ids)} --game {GameId} "
            + $"--instance {profile.Name} --allow-download --yes")
        {
            Conflicts = conflicts,
            Warnings = warnings,
        };
    }

    /// <inheritdoc />
    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Installing DRG content writes a profile; re-run with --yes.");
        }
        if (!request.AllowDownload)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.DownloadNotAllowed,
                "Installing DRG content downloads paks; re-run with --allow-download.");
        }

        var profile = Profile(request.InstanceId);
        if (!profile.Readable)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Profile '{profile.Name}' cannot be read; repair its document and retry.");
        }
        var active = profiles.ActiveName ?? DrgProfiles.DefaultName;
        if (!string.Equals(profile.Name, active, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"DRG installs content only into the active profile '{active}'. Switch with: "
                + $"rl drg profiles use {profile.Name} --yes");
        }

        var selections = Selections(request.Selections);
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Resolve));
        var resolved = await ResolveAllAsync(selections, ct).ConfigureAwait(false);
        if (mods.IsGameRunning)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "Deep Rock Galactic is running. Close it before applying content.");
        }

        var document = profiles.Read(active);
        var before = document;
        var present = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .Select(mod => mod.ModIoModId!.Value)
            .ToHashSet();
        var sources = new List<DrgModSource>();
        var warnings = new List<string>();
        var seen = new HashSet<long>();
        var planned = new HashSet<long>();
        foreach (var item in resolved)
        {
            var selection = item.Selection;
            var resolution = item.Resolution;
            var main = resolution.Main;
            if (!seen.Add(main.ModId))
            {
                warnings.Add($"mod.io mod '{main.Name}' is selected more than once; skipped.");
                continue;
            }
            warnings.AddRange(resolution.Warnings);
            if (present.Contains(main.ModId) || planned.Contains(main.ModId))
            {
                warnings.Add(present.Contains(main.ModId)
                    ? $"mod.io mod '{main.Name}' is already in profile '{active}'."
                    : $"mod.io mod '{main.Name}' is already covered by another selection.");
                foreach (var dependency in resolution.Dependencies)
                {
                    if (present.Contains(dependency.ModId) || planned.Contains(dependency.ModId))
                        continue;
                    sources.Add(new DrgModSource(Page(dependency), dependency.Name));
                    Mark(dependency.ModId, resolution, planned);
                }
                continue;
            }

            sources.Add(new DrgModSource(Source(selection, main), main.Name));
            Mark(main.ModId, resolution, planned);
            foreach (var dependency in resolution.Dependencies)
                Mark(dependency.ModId, resolution, planned);
        }

        if (sources.Count > 0)
            await AddAsync(sources, warnings, progress, ct).ConfigureAwait(false);

        var desiredStates = DesiredStates(resolved);
        var afterAdd = profiles.TryRead(active)
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Profile '{active}' became unreadable after adding content.");
        // An entry that is enabled for another installed mod must stay enabled even when this
        // request only selects it as a disabled dependency.
        var required = RequiredByOtherEnabledEntries(afterAdd, desiredStates.Keys);
        foreach (var (id, enabled) in desiredStates.ToArray())
        {
            if (!enabled && required.Contains(id))
                desiredStates[id] = true;
        }

        var deploy = false;
        try
        {
            if (afterAdd.Mods.Any(mod => mod.ModIoModId is { } id
                && desiredStates.TryGetValue(id, out var want) && mod.Enabled != want))
            {
                using var mutation = profiles.Lock();
                var latest = profiles.Read(active);
                var updated = latest.Mods
                    .Select(mod => mod.ModIoModId is { } id
                        && desiredStates.TryGetValue(id, out var want)
                        ? mod with { Enabled = want }
                        : mod)
                    .ToList();
                profiles.Save(latest with { Mods = updated });
                afterAdd = profiles.Read(active);
            }
            deploy = afterAdd.Mods.Any(mod => mod.Enabled);
            if (deploy)
            {
                progress?.Report(new ContentApplyProgress(
                    ContentApplyStages.Write, afterAdd.Mods.Count(mod => mod.Enabled),
                    afterAdd.Mods.Count(mod => mod.Enabled)));
                await _deploy(ct).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            try
            {
                profiles.Save(before);
            }
            catch (Exception restore) when (restore is not OperationCanceledException)
            {
                warnings.Add(
                    $"The profile could not be restored after a failed write: {restore.Message}");
            }
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "DRG content write failed; the profile was restored. " + exception.Message);
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Verify));
        var after = profiles.TryRead(active);
        var mismatches = new List<string>();
        var packages = new Dictionary<string, ContentPackage>(StringComparer.Ordinal);
        foreach (var (id, enabled) in desiredStates)
        {
            var entry = after?.Mods.FirstOrDefault(mod => mod.ModIoModId == id);
            if (entry is null)
            {
                mismatches.Add($"selected mod '{id}' is missing from profile '{active}'");
                continue;
            }
            packages[Entry(entry).Id] = Package(entry);
            if (entry.Enabled != enabled)
            {
                mismatches.Add(
                    $"'{entry.Name}' is {(entry.Enabled ? "enabled" : "disabled")} but the plan "
                    + $"wants it {(enabled ? "enabled" : "disabled")}");
            }
        }
        foreach (var mismatch in mismatches)
            warnings.Add("Verification: " + mismatch + ".");

        var applied = mismatches.Count == 0;
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Complete, packages.Count, packages.Count, 1));
        LauncherNextCommand? next = applied
            ? deploy
                ? new LauncherNextCommand("drg play", ["--allow-launch"])
                : new LauncherNextCommand("drg mods uninstall", ["--yes"])
            : null;
        return new ContentApplyResult(
            Applied: applied,
            packages.Values.ToArray(),
            warnings,
            next?.ToCommandLine())
        {
            NextCommand = next,
        };
    }

    /// <summary>The enabled state each resolved mod and dependency should have when this request is
    /// done. A disabled selection installs its closure disabled; an enabled one installs it
    /// enabled, and an already-installed entry is enabled too.</summary>
    private static Dictionary<long, bool> DesiredStates(
        IReadOnlyList<(ContentSelection Selection, DrgModIoResolution Resolution)> resolved)
    {
        var states = new Dictionary<long, bool>();
        foreach (var (selection, resolution) in resolved)
        {
            Set(selection.Enabled, resolution.Main.ModId);
            foreach (var dependency in resolution.Dependencies)
                Set(selection.Enabled, dependency.ModId);
        }
        return states;

        void Set(bool enabled, long id)
        {
            if (states.TryGetValue(id, out var current))
                states[id] = current || enabled;
            else
                states[id] = enabled;
        }
    }

    /// <summary>Closure of ids that an enabled entry outside this plan still requires, so a
    /// disabled selection cannot silently disable a dependency another installed mod needs.</summary>
    private static HashSet<long> RequiredByOtherEnabledEntries(
        DrgProfileDocument document,
        IEnumerable<long> planned)
    {
        var plannedIds = planned.ToHashSet();
        var byId = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .GroupBy(mod => mod.ModIoModId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        var required = new HashSet<long>();
        var queue = new Queue<long>();
        foreach (var mod in document.Mods)
        {
            if (!mod.Enabled || mod.ModIoModId is not { } id || plannedIds.Contains(id))
                continue;
            if (required.Add(id))
                queue.Enqueue(id);
        }
        while (queue.Count > 0)
        {
            if (!byId.TryGetValue(queue.Dequeue(), out var mod))
                continue;
            foreach (var dependency in mod.Dependencies)
            {
                if (required.Add(dependency))
                    queue.Enqueue(dependency);
            }
        }
        return required;
    }

    private async Task<DrgModAddResult> AddAsync(
        List<DrgModSource> sources,
        List<string> warnings,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Download, 0, sources.Count));
        DrgModAddResult added;
        try
        {
            added = await mods
                .AddAsync(sources, allowNetwork: true, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }
        warnings.AddRange(added.Warnings);
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Write, added.Added.Count, added.Added.Count));
        return added;
    }

    private static void Mark(
        long modId,
        DrgModIoResolution resolution,
        HashSet<long> planned)
    {
        if (!planned.Add(modId))
            return;
        foreach (var dependency in resolution.DependenciesOf(modId))
            Mark(dependency, resolution, planned);
    }

    private async Task<IReadOnlyList<(ContentSelection Selection, DrgModIoResolution Resolution)>>
        ResolveAllAsync(
        IReadOnlyList<ContentSelection> selections,
        CancellationToken ct)
    {
        var resolved = new List<(ContentSelection, DrgModIoResolution)>(selections.Count);
        foreach (var selection in selections)
        {
            ct.ThrowIfCancellationRequested();
            var link = Link(selection);
            try
            {
                var resolution = await mods
                    .ResolveAsync(link, ct)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(selection.Version)
                    && !long.TryParse(
                        selection.Version, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    && !string.Equals(
                        selection.Version.Trim(),
                        resolution.Main.Version,
                        StringComparison.Ordinal))
                {
                    throw new ContentCapabilityException(
                        ContentErrorCodes.Unresolvable,
                        $"mod.io mod '{resolution.Main.Name}' has no current file with version "
                        + $"'{selection.Version}'; pin the exact file id instead.");
                }
                resolved.Add((selection, resolution));
            }
            catch (Exception exception) when (exception is not OperationCanceledException
                and not ContentCapabilityException)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable, exception.Message);
            }
        }
        return resolved;
    }

    private static void AddClosure(
        DrgModIoResolution resolution,
        IDictionary<string, ContentPackage> packages)
    {
        var files = new Dictionary<long, DrgModIoFile>
        {
            [resolution.Main.ModId] = resolution.Main,
        };
        foreach (var dependency in resolution.Dependencies)
            files.TryAdd(dependency.ModId, dependency);

        foreach (var file in files.Values)
        {
            var dependencies = resolution.DependenciesOf(file.ModId)
                .Where(files.ContainsKey)
                .Select(id => new ContentPackageDependency(
                    Key(files[id]), files[id].Version))
                .ToArray();
            packages[Key(file)] = new ContentPackage(
                Key(file),
                file.Name,
                ContentKinds.Mod,
                file.Version,
                Provider,
                null)
            {
                Dependencies = dependencies,
                Facts = Facts(file),
            };
        }
    }

    private DrgProfileSummary Profile(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "A DRG content request needs a profile name as its instance id.");
        }
        var profile = profiles.List().FirstOrDefault(candidate =>
            string.Equals(candidate.Name, instanceId, StringComparison.Ordinal));
        return profile ?? throw new ContentCapabilityException(
            ContentErrorCodes.NoInstance,
            $"No DRG profile named '{instanceId}'.");
    }

    private static IReadOnlyList<ContentSelection> Selections(
        IReadOnlyList<ContentSelection> selections)
    {
        if (selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one modio:mod-id selection.");
        }
        return selections;
    }

    private static DrgModIoLink Link(ContentSelection selection)
    {
        var value = selection.PackageId?.Trim() ?? string.Empty;
        if (value.StartsWith(ProviderPrefix, StringComparison.OrdinalIgnoreCase))
            value = "https://mod.io/g/drg/m/" + value[ProviderPrefix.Length..];
        if (!DrgModIoLink.TryParse(value, out var link))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                $"'{selection.PackageId}' is not a modio:<mod-id> selector or DRG mod.io link.");
        }
        if (string.IsNullOrWhiteSpace(selection.Version))
            return link;
        if (!long.TryParse(
                selection.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var fileId))
        {
            // A catalogue version string is resolved as the latest file and compared after the
            // metadata read; a file id pins one exact file without another read.
            return link;
        }
        return link with { FileId = fileId };
    }

    private static string Source(ContentSelection selection, DrgModIoFile file) =>
        !string.IsNullOrWhiteSpace(selection.Version)
            && long.TryParse(
                selection.Version, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? Pinned(file)
            : Page(file);

    private static string Page(DrgModIoFile file)
    {
        var page = file.PageUrl;
        var fragment = page.IndexOf('#');
        return fragment >= 0 ? page[..fragment] : page;
    }

    private static string Pinned(DrgModIoFile file) =>
        Page(file) + "#" + file.ModId.ToString(CultureInfo.InvariantCulture) + "/"
        + file.FileId.ToString(CultureInfo.InvariantCulture);

    private static string Key(DrgModIoFile file) => ProviderPrefix + file.NameId;

    private static ContentEntry Entry(DrgProfileMod mod)
    {
        var id = mod.IsModIo
            ? ProviderPrefix + (Slug(mod.Url) ?? mod.ModIoModId!.Value.ToString(
                CultureInfo.InvariantCulture))
            : mod.Url is { Length: > 0 } url
                ? url
                : "local:" + mod.Sha256;
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = mod.Sha256,
            ["size"] = mod.Size.ToString(CultureInfo.InvariantCulture),
            ["pakVersion"] = mod.PakVersion,
            ["mountPoint"] = mod.MountPoint,
        };
        if (mod.ModIoModId is { } modId)
            facts["modId"] = modId.ToString(CultureInfo.InvariantCulture);
        if (mod.ModIoFileId is { } fileId)
            facts["fileId"] = fileId.ToString(CultureInfo.InvariantCulture);
        return new ContentEntry(
            id,
            mod.Name,
            ContentKinds.Mod,
            mod.ModIoVersion ?? mod.PakVersion,
            mod.IsModIo ? Provider : mod.Url is { Length: > 0 } ? "url" : "local",
            mod.Enabled,
            Pinned: mod.Url is { Length: > 0 })
        {
            Facts = facts,
        };
    }

    private static ContentPackage Package(DrgProfileMod mod)
    {
        var entry = Entry(mod);
        return new ContentPackage(
            entry.Id,
            mod.Name,
            ContentKinds.Mod,
            mod.ModIoVersion ?? mod.PakVersion,
            entry.Source,
            null)
        {
            Facts = entry.Facts,
        };
    }

    private static string? Slug(string? url) =>
        DrgModIoLink.TryParse(url, out var link) ? link.NameId : null;

    private static IReadOnlyDictionary<string, string> Facts(DrgModIoFile file)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["modId"] = file.ModId.ToString(CultureInfo.InvariantCulture),
            ["fileId"] = file.FileId.ToString(CultureInfo.InvariantCulture),
            ["size"] = file.Size.ToString(CultureInfo.InvariantCulture),
            ["page"] = file.PageUrl,
        };
        if (!string.IsNullOrWhiteSpace(file.Version))
            facts["version"] = file.Version;
        if (!string.IsNullOrWhiteSpace(file.Md5))
            facts["md5"] = file.Md5;
        return facts;
    }

    private static IReadOnlyDictionary<string, string> Facts(DrgModIoHit hit)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["modId"] = hit.ModId.ToString(CultureInfo.InvariantCulture),
        };
        if (hit.FileId is { } fileId)
            facts["fileId"] = fileId.ToString(CultureInfo.InvariantCulture);
        if (hit.Size is { } size)
            facts["size"] = size.ToString(CultureInfo.InvariantCulture);
        return facts;
    }
}
