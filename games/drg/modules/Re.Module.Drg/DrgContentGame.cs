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
    Func<CancellationToken, Task>? deploy = null) : IContentGame, IContentApply, IContentEdit
{
    private readonly Func<CancellationToken, Task> _deploy =
        deploy ?? (ct => mods.ApplyAsync(force: false, ct));

    internal const string Provider = "modio";
    internal const string ProviderPrefix = Provider + ":";
    internal const string ConflictDuplicate = "duplicate";
    internal const string ConflictMissing = "missing";
    internal const string ConflictIncompatible = "incompatible";
    internal const string ConflictCycle = "cycle";

    /// <summary>Consistent badge labels for one filter family.</summary>
    internal const string BadgeVerifiedLabel = "Verified";
    internal const string BadgeApprovedLabel = "Approved";
    internal const string BadgeSandboxLabel = "Sandbox";
    internal const string BadgeUnknownLabel = "Unknown";

    internal const string OrderingDescription =
        "Drag a number to reorder mods. If two mods change the same file, the higher one wins.";

    /// <summary>The edits DRG really performs: exact enabled toggles and explicit active order.
    /// It does not compute a sort order.</summary>
    internal static readonly ContentEditView EditCapabilities =
        new(Enabled: true, Order: true, Sort: false);

    internal static readonly IReadOnlyList<ContentCategory> ProfileCategories =
    [
        new ContentCategory(
            ContentKinds.Mod,
            "Mods",
            [
                new ContentCatalog(Provider, "mod.io"),
            ]),
    ];

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code the resolver emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKindMap = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictDuplicate, ContentSortConflictKinds.Duplicate),
            new(ConflictMissing, ContentSortConflictKinds.Missing),
            new(ConflictIncompatible, ContentSortConflictKinds.Incompatible),
            new(ConflictCycle, ContentSortConflictKinds.Cycle),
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
    public ContentEditView Edits => EditCapabilities;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var summaries = profiles.List();
        var activeName = EffectiveActiveName(summaries);
        var cache = DrgModIoApprovalCache.Load(mods.Layout);
        DrgIntegrationState? integration = null;
        if (activeName is not null
            && summaries.Any(profile => string.Equals(profile.Name, activeName, StringComparison.Ordinal)
                && profile.Readable))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                integration = await mods.InspectIntegrationAsync(activeName, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Profile listing stays a local, best-effort read; an uninspectable pak leaves
                // deployment state unconfirmed instead of inventing a current state.
                integration = null;
            }
        }

        var result = new List<ContentProfile>(summaries.Count);
        foreach (var summary in summaries)
        {
            ct.ThrowIfCancellationRequested();
            var document = summary.Readable ? profiles.TryRead(summary.Name) : null;
            var isActive = activeName is not null
                && string.Equals(summary.Name, activeName, StringComparison.Ordinal);
            result.Add(BuildProfile(
                summary,
                document,
                isActive,
                cache,
                isActive ? integration : null,
                extraWarnings: null));
        }
        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!string.IsNullOrWhiteSpace(query.InstanceId))
            Profile(query.InstanceId);
        if (!string.IsNullOrWhiteSpace(query.Kind)
            && !string.Equals(query.Kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }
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
            Badge = Badge(hit.Approval, published: true),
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
        var plan = await BuildPlanAsync(profile, selections, ct).ConfigureAwait(false);

        var ids = selections.Select(selection => selection.PackageId).ToArray();
        return new ContentResolution(
            plan.Conflicts.Count == 0,
            plan.Packages.Values.ToArray(),
            $"rl content install {string.Join(',', ids)} --game {GameId} "
            + $"--instance {profile.Name} --allow-download --yes")
        {
            Conflicts = plan.Conflicts,
            Warnings = plan.Warnings,
        };
    }

    private sealed record DrgContentPlan(
        IReadOnlyList<(ContentSelection Selection, DrgModIoResolution Resolution)> Resolved,
        IReadOnlyDictionary<string, ContentPackage> Packages,
        IReadOnlyList<ContentConflict> Conflicts,
        IReadOnlyList<string> Warnings);

    private async Task<DrgContentPlan> BuildPlanAsync(
        DrgProfileSummary profile,
        IReadOnlyList<ContentSelection> selections,
        CancellationToken ct)
    {
        var resolved = await ResolveAllAsync(selections, ct).ConfigureAwait(false);
        var files = new Dictionary<long, DrgModIoFile>();
        var graph = new Dictionary<long, IReadOnlyList<long>>();
        var conflicts = new List<ContentConflict>();
        var warnings = new List<string>();
        var conflictKeys = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<long>();
        var mains = new List<DrgModIoFile>();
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
            mains.Add(resolution.Main);
            AddFile(resolution.Main);
            foreach (var dependency in resolution.Dependencies)
                AddFile(dependency);
            AddEdges(graph, resolution, resolution.Main.ModId);
            foreach (var dependency in resolution.Dependencies)
                AddEdges(graph, resolution, dependency.ModId);
            foreach (var warning in resolution.Warnings)
            {
                if (conflictKeys.Add("warning:" + Key(resolution.Main) + ":" + warning))
                {
                    conflicts.Add(ConflictKindMap.Conflict(
                        Key(resolution.Main), ConflictMissing, warning));
                }
            }
        }

        AddCycleConflicts(graph, files, conflicts);

        var packages = new Dictionary<string, ContentPackage>(StringComparer.Ordinal);
        foreach (var file in files.Values)
        {
            var dependencies = graph.TryGetValue(file.ModId, out var edges)
                ? edges
                    .Distinct()
                    .Where(files.ContainsKey)
                    .Select(id => new ContentPackageDependency(
                        Key(files[id]), files[id].Version))
                    .ToArray()
                : [];
            packages[Key(file)] = new ContentPackage(
                Key(file),
                file.Name,
                ContentKinds.Mod,
                file.Version,
                Provider,
                file.Summary)
            {
                Badge = Badge(file.Approval, published: true),
                Dependencies = dependencies,
                Facts = Facts(file),
            };
        }

        var installed = profiles.TryRead(profile.Name)?.Mods
            .Where(mod => mod.ModIoModId is not null)
            .Select(mod => mod.ModIoModId!.Value)
            .ToHashSet() ?? new HashSet<long>();
        foreach (var main in mains.Where(main => installed.Contains(main.ModId)))
        {
            var warning = $"mod.io mod '{main.Name}' is already in profile '{profile.Name}'.";
            if (!warnings.Contains(warning, StringComparer.Ordinal))
                warnings.Add(warning);
        }
        return new DrgContentPlan(resolved, packages, conflicts, warnings);

        void AddFile(DrgModIoFile file)
        {
            if (files.TryGetValue(file.ModId, out var existing))
            {
                if (existing.FileId != file.FileId
                    && conflictKeys.Add($"file:{file.ModId}:{existing.FileId}:{file.FileId}"))
                {
                    conflicts.Add(ConflictKindMap.Conflict(
                        Key(file),
                        ConflictIncompatible,
                        $"mod.io mod '{file.Name}' resolved to conflicting files "
                        + $"{existing.FileId} and {file.FileId}; pin one exact file id or "
                        + "remove one of the conflicting selections."));
                }
                return;
            }
            files[file.ModId] = file;
        }
    }

    private static void AddEdges(
        IDictionary<long, IReadOnlyList<long>> graph,
        DrgModIoResolution resolution,
        long modId)
    {
        var edges = resolution.DependenciesOf(modId);
        if (!graph.TryGetValue(modId, out var current) || current.Count == 0)
        {
            graph[modId] = edges;
            return;
        }
        if (edges.Count > 0)
            graph[modId] = current.Concat(edges).Distinct().ToArray();
    }

    private static void AddCycleConflicts(
        IReadOnlyDictionary<long, IReadOnlyList<long>> graph,
        IReadOnlyDictionary<long, DrgModIoFile> files,
        List<ContentConflict> conflicts)
    {
        var state = new Dictionary<long, int>();
        var stack = new List<long>();
        var reported = new HashSet<long>();
        foreach (var node in files.Keys.OrderBy(id => id))
            Visit(node);

        void Visit(long id)
        {
            if (state.TryGetValue(id, out var existing))
            {
                if (existing != 1)
                    return;
                var start = stack.IndexOf(id);
                if (start < 0)
                    return;
                var cycle = stack.Skip(start).ToArray();
                if (cycle.Length == 0)
                    return;
                var path = string.Join(
                    " -> ",
                    cycle.Append(cycle[0]).Select(member => files.TryGetValue(member, out var file)
                        ? Key(file)
                        : ProviderPrefix + member.ToString(CultureInfo.InvariantCulture)));
                foreach (var member in cycle)
                {
                    if (!reported.Add(member) || !files.TryGetValue(member, out var file))
                        continue;
                    conflicts.Add(ConflictKindMap.Conflict(
                        Key(file),
                        ConflictCycle,
                        $"Dependency cycle: {path}. Remove one of the selected mods or replace "
                        + "it with a mod that does not close the cycle."));
                }
                return;
            }
            state[id] = 1;
            stack.Add(id);
            if (graph.TryGetValue(id, out var edges))
            {
                foreach (var target in edges.OrderBy(edge => edge))
                {
                    if (files.ContainsKey(target))
                        Visit(target);
                }
            }
            stack.RemoveAt(stack.Count - 1);
            state[id] = 2;
        }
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
        var plan = await BuildPlanAsync(profile, selections, ct).ConfigureAwait(false);
        if (plan.Conflicts.Count > 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "The DRG content plan has conflicts: "
                + string.Join(" ", plan.Conflicts.Select(conflict => conflict.Message)));
        }
        var currentActive = profiles.ActiveName ?? DrgProfiles.DefaultName;
        if (!string.Equals(profile.Name, currentActive, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"DRG installs content only into the active profile '{currentActive}'. Switch with: "
                + $"rl drg profiles use {profile.Name} --yes");
        }
        active = currentActive;
        if (mods.IsGameRunning)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "Deep Rock Galactic is running. Close it before applying content.");
        }

        var document = profiles.TryRead(active)
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Profile '{active}' became unreadable before applying content.");
        var before = document;
        var present = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .Select(mod => mod.ModIoModId!.Value)
            .ToHashSet();
        var sources = new List<DrgModSource>();
        var warnings = new List<string>();
        var seen = new HashSet<long>();
        var planned = new HashSet<long>();
        foreach (var item in plan.Resolved)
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

        var desiredStates = DesiredStates(plan.Resolved);
        var observedApprovals = ResolvedApprovals(plan.Resolved);
        if (observedApprovals.Count > 0)
            DrgModIoApprovalCache.Load(mods.Layout).Record(observedApprovals);
        var approvalTokens = observedApprovals
            .GroupBy(item => item.ModId)
            .ToDictionary(group => group.Key, group => DrgModApprovalTags.Token(group.First().Approval));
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
                && ((desiredStates.TryGetValue(id, out var want) && mod.Enabled != want)
                    || (approvalTokens.TryGetValue(id, out var token)
                        && !string.Equals(mod.ModIoApproval, token, StringComparison.Ordinal)))))
            {
                using var mutation = profiles.Lock();
                var latest = profiles.Read(active);
                var updated = latest.Mods
                    .Select(mod =>
                    {
                        if (mod.ModIoModId is not { } id)
                            return mod;
                        var enabled = desiredStates.TryGetValue(id, out var want)
                            ? want
                            : mod.Enabled;
                        var approval = approvalTokens.TryGetValue(id, out var token)
                            ? token
                            : mod.ModIoApproval;
                        return mod with { Enabled = enabled, ModIoApproval = approval };
                    })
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
            packages[Entry(entry, mods.ResolveApproval(entry)).Id] = Package(entry);
            if (entry.Enabled != enabled)
            {
                mismatches.Add(
                    $"'{entry.Name}' is {(entry.Enabled ? "enabled" : "disabled")} but the plan "
                    + $"wants it {(enabled ? "enabled" : "disabled")}");
            }
        }
        foreach (var mismatch in mismatches)
            warnings.Add("Verification: " + mismatch + ".");
        var activeAfter = profiles.ActiveName ?? DrgProfiles.DefaultName;
        var profileChanged = !string.Equals(active, activeAfter, StringComparison.Ordinal);
        if (profileChanged)
        {
            warnings.Add(
                $"Verification: the active profile changed from '{active}' to '{activeAfter}'.");
        }

        var applied = mismatches.Count == 0 && !profileChanged;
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

    private static IReadOnlyList<(long ModId, DrgModApproval Approval)> ResolvedApprovals(
        IReadOnlyList<(ContentSelection Selection, DrgModIoResolution Resolution)> resolved)
    {
        var values = new List<(long ModId, DrgModApproval Approval)>();
        foreach (var (_, resolution) in resolved)
        {
            values.Add((resolution.Main.ModId, resolution.Main.Approval));
            foreach (var dependency in resolution.Dependencies)
                values.Add((dependency.ModId, dependency.Approval));
        }
        return values;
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

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled DRG mods rewrites a profile document; re-run with --yes.");
        }
        var summary = RequireEditableProfile(request.InstanceId);
        if (request.EntryIds is null || request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one installed entry id from the profile.");
        }

        var before = ReadProfileForEdit(summary.Name);
        var ids = EntryIdMap(before);
        var names = new List<string>();
        foreach (var entryId in request.EntryIds.Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(entryId) || !ids.TryGetValue(entryId, out var name))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"No installed DRG entry id '{entryId}' is in profile '{summary.Name}'.");
            }
            names.Add(name);
        }

        try
        {
            mods.SetEnabledExact(summary.Name, names, request.Enabled, ct);
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or InvalidDataException
            or IOException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var after = ReadProfileForEdit(summary.Name);
        var changed = !before.Mods
            .Select(mod => (mod.Name, mod.Enabled))
            .SequenceEqual(after.Mods.Select(mod => (mod.Name, mod.Enabled)));
        return await EditedProfileAsync(summary.Name, changed, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Writing a DRG active mod order rewrites a profile document; re-run with --yes.");
        }
        var summary = RequireEditableProfile(request.InstanceId);
        if (request.EntryIds is null || request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Name every enabled entry, first to last.");
        }

        var changed = false;
        try
        {
            using var mutation = profiles.Lock();
            var document = profiles.Read(summary.Name);
            var ids = EntryIdMap(document);
            var requested = new List<string>(request.EntryIds.Count);
            foreach (var entryId in request.EntryIds)
            {
                if (string.IsNullOrWhiteSpace(entryId) || !ids.TryGetValue(entryId, out var name))
                {
                    throw new ContentCapabilityException(
                        ContentErrorCodes.InvalidPackage,
                        $"No installed DRG entry id '{entryId}' is in profile '{summary.Name}'.");
                }
                if (requested.Contains(name, StringComparer.Ordinal))
                {
                    throw new ContentCapabilityException(
                        ContentErrorCodes.InvalidPackage,
                        $"Entry '{entryId}' is listed more than once in the order.");
                }
                var mod = document.Mods.First(candidate =>
                    string.Equals(candidate.Name, name, StringComparison.Ordinal));
                if (!mod.Enabled)
                {
                    throw new ContentCapabilityException(
                        ContentErrorCodes.InvalidPackage,
                        $"Entry '{entryId}' is disabled; enable it before ordering the active set.");
                }
                requested.Add(name);
            }

            var enabledNames = document.Mods
                .Where(mod => mod.Enabled)
                .Select(mod => mod.Name)
                .ToArray();
            if (requested.Count != enabledNames.Length
                || enabledNames.Any(name => !requested.Contains(name, StringComparer.Ordinal)))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    "The order must name every enabled entry exactly once; profile "
                    + $"'{summary.Name}' has {enabledNames.Length} enabled entries.");
            }

            // Replace only the slots enabled entries already occupy so inactive entries keep
            // their exact positions and never become implicitly enabled or reordered.
            var byName = document.Mods.ToDictionary(mod => mod.Name, StringComparer.Ordinal);
            var working = document.Mods.ToList();
            var enabledSlots = Enumerable.Range(0, working.Count)
                .Where(index => working[index].Enabled)
                .ToArray();
            for (var position = 0; position < requested.Count; position++)
                working[enabledSlots[position]] = byName[requested[position]];
            changed = !document.Mods
                .Select(mod => mod.Name)
                .SequenceEqual(working.Select(mod => mod.Name), StringComparer.Ordinal);
            if (changed)
                profiles.Save(document with { Mods = working });
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        return await EditedProfileAsync(summary.Name, changed, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "DRG has no computed load order; reorder the enabled entries explicitly.");
    }

    private DrgProfileSummary RequireEditableProfile(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "A DRG content edit needs a profile name as its instance id.");
        }
        var summary = profiles.List().FirstOrDefault(candidate =>
            string.Equals(candidate.Name, instanceId, StringComparison.Ordinal))
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No DRG profile named '{instanceId}'.");
        if (!summary.Readable || profiles.TryRead(summary.Name) is null)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Profile '{summary.Name}' cannot be read; repair its document and retry.");
        }
        return summary;
    }

    private DrgProfileDocument ReadProfileForEdit(string name)
    {
        try
        {
            return profiles.Read(name);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }
    }

    private async Task<ContentProfile> EditedProfileAsync(
        string name,
        bool changed,
        CancellationToken ct)
    {
        var summaries = profiles.List();
        var summary = summaries.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, name, StringComparison.Ordinal))
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No DRG profile named '{name}'.");
        var document = profiles.TryRead(name);
        var activeName = EffectiveActiveName(summaries);
        var isActive = activeName is not null
            && string.Equals(activeName, name, StringComparison.Ordinal);
        DrgIntegrationState? integration = null;
        if (isActive)
        {
            try
            {
                integration = await mods.InspectIntegrationAsync(name, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                integration = null;
            }
        }
        var cache = DrgModIoApprovalCache.Load(mods.Layout);
        var extra = new List<string>();
        if (changed)
        {
            extra.Add(isActive
                ? $"Profile '{name}' changed but mods_P.pak was not rebuilt; apply the profile before launching."
                : $"Profile '{name}' changed; it is not active, so the active profile and mods_P.pak were not changed.");
        }
        return BuildProfile(summary, document, isActive, cache, integration, extra);
    }

    private string? EffectiveActiveName(IReadOnlyList<DrgProfileSummary> summaries)
    {
        var name = profiles.ActiveName ?? DrgProfiles.DefaultName;
        return summaries.Any(profile =>
            string.Equals(profile.Name, name, StringComparison.Ordinal))
            ? name
            : null;
    }

    private ContentProfile BuildProfile(
        DrgProfileSummary summary,
        DrgProfileDocument? document,
        bool isActive,
        DrgModIoApprovalCache cache,
        DrgIntegrationState? integration,
        IReadOnlyList<string>? extraWarnings)
    {
        var profileMods = document?.Mods ?? [];
        var warnings = new List<string>();
        if (extraWarnings is not null)
            warnings.AddRange(extraWarnings);
        if (document is null)
        {
            warnings.Add(
                $"Profile '{summary.Name}' cannot be read; repair or remove its document before editing.");
        }

        var entryIdByModId = new Dictionary<long, string>();
        foreach (var mod in profileMods)
        {
            if (mod.ModIoModId is { } modId)
                entryIdByModId.TryAdd(modId, EntryId(mod));
        }

        var entries = new List<ContentEntry>(profileMods.Count);
        var conflicts = new List<ContentConflict>();
        var sandboxNames = new List<string>();
        var unknownNames = new List<string>();
        var order = 0;
        foreach (var mod in profileMods)
        {
            var id = EntryId(mod);
            var approval = mods.ResolveApproval(mod, cache);
            var dependencies = mod.Dependencies
                .Where(entryIdByModId.ContainsKey)
                .Select(dependencyId => entryIdByModId[dependencyId])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (mod.Enabled)
            {
                foreach (var missing in mod.Dependencies.Where(idByMod => !entryIdByModId.ContainsKey(idByMod)))
                {
                    conflicts.Add(ConflictKindMap.Conflict(
                        id,
                        ConflictMissing,
                        $"'{mod.Name}' needs mod.io mod {missing}, which is not in profile '{summary.Name}'."));
                }
                foreach (var dependencyId in mod.Dependencies.Where(entryIdByModId.ContainsKey))
                {
                    var dependency = profileMods.FirstOrDefault(candidate =>
                        candidate.ModIoModId == dependencyId);
                    if (dependency is not null && !dependency.Enabled)
                    {
                        conflicts.Add(ConflictKindMap.Conflict(
                            id,
                            ConflictMissing,
                            $"'{mod.Name}' needs '{dependency.Name}', which is disabled."));
                    }
                }
            }
            entries.Add(Entry(
                mod,
                approval,
                mod.Enabled ? order++ : null,
                dependencies));
            if (mod.Enabled)
            {
                if (approval == DrgModApproval.Sandbox)
                    sandboxNames.Add(mod.Name);
                else if (approval == DrgModApproval.Unknown)
                    unknownNames.Add(mod.Name);
            }
        }

        if (sandboxNames.Count > 0)
        {
            warnings.Add(
                $"Profile '{summary.Name}' enables {sandboxNames.Count} Sandbox mod(s) "
                + $"({string.Join(", ", sandboxNames)}). Deep Rock Galactic requires a Sandbox save; "
                + "regular saves, achievements and regular multiplayer progression are unavailable, "
                + "and Rook does not copy, convert or bypass saves.");
        }
        if (unknownNames.Count > 0)
        {
            warnings.Add(
                $"Profile '{summary.Name}' enables {unknownNames.Count} mod(s) without a confirmed "
                + $"mod.io approval category ({string.Join(", ", unknownNames)}); compatibility with "
                + "regular saves, achievements and multiplayer cannot be confirmed. Rook does not "
                + "bypass the game's checks.");
        }
        if (isActive && integration is { } state)
        {
            if (state.Kind == DrgIntegrationKind.Stale)
            {
                warnings.Add(
                    $"The installed mods_P.pak is stale for profile '{summary.Name}'; apply the "
                    + "profile before launching.");
            }
            else if (state.Kind == DrgIntegrationKind.Foreign)
            {
                warnings.Add(state.Detail ?? "The installed mods_P.pak is not managed by Rook.");
            }
            else if (state.Kind == DrgIntegrationKind.Invalid)
            {
                warnings.Add(state.Detail ?? "The installed mods_P.pak cannot be inspected.");
            }
        }

        var enabledCount = entries.Count(entry => entry.Enabled);
        var requiresDeployment = isActive && (integration is null
            ? enabledCount > 0
            : integration.Kind != DrgIntegrationKind.Current
                && (enabledCount > 0 || integration.Kind != DrgIntegrationKind.None));
        return new ContentProfile(
            GameId,
            summary.Name,
            summary.DisplayName,
            null,
            entries,
            Policy)
        {
            Sources = Sources,
            Conflicts = conflicts,
            Warnings = warnings,
            Edit = document is null ? new ContentEditView() : EditCapabilities,
            IsActive = isActive,
            Categories = ProfileCategories,
            OrderDescription = document is null ? null : OrderingDescription,
            RequiresDeployment = requiresDeployment,
        };
    }

    private static string EntryId(DrgProfileMod mod) =>
        mod.IsModIo
            ? ProviderPrefix + (Slug(mod.Url) ?? mod.ModIoModId!.Value.ToString(
                CultureInfo.InvariantCulture))
            : mod.Url is { Length: > 0 } url
                ? url
                : "local:" + mod.Sha256;

    private static Dictionary<string, string> EntryIdMap(DrgProfileDocument document)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var mod in document.Mods)
            map.TryAdd(EntryId(mod), mod.Name);
        return map;
    }

    private ContentEntry Entry(
        DrgProfileMod mod,
        DrgModApproval approval,
        int? order = null,
        IReadOnlyList<string>? dependencies = null)
    {
        var id = EntryId(mod);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = mod.Sha256,
            ["size"] = mod.Size.ToString(CultureInfo.InvariantCulture),
            ["pakVersion"] = mod.PakVersion,
            ["mountPoint"] = mod.MountPoint,
            ["approval"] = DrgModApprovalTags.Token(approval),
        };
        if (mod.ModIoModId is { } modId)
            facts["modId"] = modId.ToString(CultureInfo.InvariantCulture);
        if (mod.ModIoFileId is { } fileId)
            facts["fileId"] = fileId.ToString(CultureInfo.InvariantCulture);
        if (mod.IsModIo)
        {
            if (CatalogId(mod) is { } catalogId)
                facts["catalogId"] = catalogId;
            if (!string.IsNullOrWhiteSpace(mod.ModIoAuthor))
                facts["author"] = mod.ModIoAuthor.Trim();
            if (mod.ModIoDownloads is { } downloads)
                facts["downloads"] = downloads.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(mod.ModIoDescription))
                facts["description"] = mod.ModIoDescription.Trim();
            if (ProjectUrl(mod) is { } projectUrl)
                facts["projectUrl"] = projectUrl;
        }
        return new ContentEntry(
            id,
            mod.Name,
            ContentKinds.Mod,
            mod.ModIoVersion ?? mod.PakVersion,
            mod.IsModIo ? Provider : mod.Url is { Length: > 0 } ? "url" : "local",
            mod.Enabled,
            Pinned: mod.Url is { Length: > 0 })
        {
            Badge = Badge(approval, published: mod.IsModIo),
            Dependencies = dependencies ?? [],
            Facts = facts,
            Order = order,
        };
    }

    private ContentPackage Package(DrgProfileMod mod)
    {
        var entry = Entry(mod, mods.ResolveApproval(mod));
        return new ContentPackage(
            entry.Id,
            mod.Name,
            ContentKinds.Mod,
            mod.ModIoVersion ?? mod.PakVersion,
            entry.Source,
            null)
        {
            Badge = entry.Badge,
            Facts = entry.Facts,
        };
    }

    private static ContentBadge Badge(DrgModApproval approval, bool published) => approval switch
    {
        DrgModApproval.Verified => new ContentBadge(
            BadgeVerifiedLabel,
            "Published on mod.io as Verified: intended to leave other players' gameplay and "
            + "progression unchanged and to keep regular saves and achievements available.",
            ContentBadgeTone.Positive),
        DrgModApproval.Approved => new ContentBadge(
            BadgeApprovedLabel,
            "Published on mod.io as Approved: regular saves are allowed, but hosting is tagged "
            + "Approved, joining clients are prompted to match mods, and achievements are disabled "
            + "while enabled.",
            ContentBadgeTone.Neutral),
        DrgModApproval.Sandbox => new ContentBadge(
            BadgeSandboxLabel,
            "Published on mod.io as Sandbox: Deep Rock Galactic requires a Sandbox save; regular "
            + "saves, achievements and regular multiplayer progression are unavailable while "
            + "enabled. Rook does not modify saves.",
            ContentBadgeTone.Caution),
        _ => new ContentBadge(
            BadgeUnknownLabel,
            published
                ? "No published mod.io approval category was read for this mod; regular-save, "
                    + "achievement and multiplayer behavior cannot be confirmed. Rook does not "
                    + "bypass the game's checks."
                : "Local or URL-sourced pak without a published mod.io approval category; "
                    + "regular-save, achievement and multiplayer behavior cannot be confirmed. "
                    + "Rook does not bypass the game's checks.",
            ContentBadgeTone.Caution),
    };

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
            ["approval"] = DrgModApprovalTags.Token(file.Approval),
        };
        if (!string.IsNullOrWhiteSpace(file.Version))
            facts["version"] = file.Version;
        if (!string.IsNullOrWhiteSpace(file.Md5))
            facts["md5"] = file.Md5;
        if (!string.IsNullOrWhiteSpace(file.Author))
            facts["author"] = file.Author.Trim();
        if (file.Downloads is { } downloads)
            facts["downloads"] = downloads.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(file.Description))
            facts["description"] = file.Description.Trim();
        var projectUrl = DrgModIoLink.CanonicalProjectUrl(file.ProjectUrl)
            ?? DrgModIoLink.CanonicalProjectUrl(file.PageUrl)
            ?? CanonicalProjectUrl(file.NameId);
        if (projectUrl is not null)
            facts["projectUrl"] = projectUrl;
        return facts;
    }

    private static IReadOnlyDictionary<string, string> Facts(DrgModIoHit hit)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["modId"] = hit.ModId.ToString(CultureInfo.InvariantCulture),
            ["approval"] = DrgModApprovalTags.Token(hit.Approval),
        };
        if (hit.FileId is { } fileId)
            facts["fileId"] = fileId.ToString(CultureInfo.InvariantCulture);
        if (hit.Size is { } size)
            facts["size"] = size.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(hit.Author))
            facts["author"] = hit.Author.Trim();
        if (hit.Downloads is { } downloads)
            facts["downloads"] = downloads.ToString(CultureInfo.InvariantCulture);
        var projectUrl = DrgModIoLink.CanonicalProjectUrl(hit.ProjectUrl)
            ?? CanonicalProjectUrl(hit.NameId);
        if (projectUrl is not null)
            facts["projectUrl"] = projectUrl;
        return facts;
    }

    private static string? CatalogId(DrgProfileMod mod)
    {
        if (!mod.IsModIo)
            return null;
        var nameId = !string.IsNullOrWhiteSpace(mod.ModIoNameId)
            ? mod.ModIoNameId.Trim()
            : Slug(mod.Url)?.ToLowerInvariant();
        return !string.IsNullOrWhiteSpace(nameId)
            ? ProviderPrefix + nameId
            : EntryId(mod);
    }

    private static string? ProjectUrl(DrgProfileMod mod)
    {
        if (!mod.IsModIo)
            return null;
        return DrgModIoLink.CanonicalProjectUrl(mod.ModIoProjectUrl)
            ?? DrgModIoLink.CanonicalProjectUrl(mod.Url)
            ?? CanonicalProjectUrl(mod.ModIoNameId);
    }

    private static string? CanonicalProjectUrl(string? nameId) =>
        string.IsNullOrWhiteSpace(nameId)
            ? null
            : DrgModIoLink.CanonicalProjectUrl(
                "https://mod.io/g/drg/m/" + nameId.Trim());
}
