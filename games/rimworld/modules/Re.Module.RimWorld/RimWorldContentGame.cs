using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's content capability over the installed-mod and <c>ModsConfig.xml</c>
/// surface. There is one local install, so every profile carries <see cref="ContentInstanceIds.Single"/>.
/// Listing and searching read the catalog the workspace already scans; resolving previews the exact
/// active closure through the same sorter the sort command uses; applying toggles the requested ids
/// through <see cref="RimWorldWorkspace.SetActive"/> and rewrites the order through the existing
/// sort path, so every byte still goes through the bound kernel journal. No network client exists:
/// search only covers installed mods.</summary>
internal sealed class RimWorldContentGame(RimWorldWorkspace workspace)
    : IContentGame, IContentApply, IContentEdit
{
    private static readonly ContentPolicy Policy = new(
        Install: ContentVersionPolicies.Exact,
        Pack: ContentVersionPolicies.Exact,
        ResolveDependencies: true,
        CheckUpdates: false);

    private static readonly LauncherNextCommand PlayCommand =
        new("rimworld play", ["--allow-launch"]);

    /// <inheritdoc />
    public string GameId => RimWorldGameStatus.EcosystemId;

    /// <inheritdoc />
    public ContentEditView Edits => new(Enabled: true, Order: true, Sort: true);

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var status = workspace.Status();
        if (!status.Found)
            return Task.FromResult<IReadOnlyList<ContentProfile>>([]);
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < status.ActiveMods.Count; index++)
            order.TryAdd(status.ActiveMods[index], index);
        return Task.FromResult<IReadOnlyList<ContentProfile>>(
        [
            new ContentProfile(
                GameId,
                ContentInstanceIds.Single,
                "RimWorld",
                status.GameVersion,
                status.Mods
                    .Select(mod => Entry(
                        mod,
                        order.TryGetValue(mod.PackageId, out var position) ? position : null))
                    .ToArray(),
                Policy)
            {
                Conflicts = Conflicts(status),
                Warnings = Warnings(status),
                Edit = Edits,
            },
        ]);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        if (!AcceptsOptionalInstance(query.InstanceId)
            || !string.IsNullOrWhiteSpace(query.Source)
            || !IsModKind(query.Kind)
            || !workspace.ResolveInstall().Found)
        {
            return Task.FromResult<IReadOnlyList<ContentPackage>>([]);
        }

        var view = workspace.ListMods(
            includeInactive: true,
            query.Query,
            Math.Clamp(query.Limit, 1, 500));
        return Task.FromResult<IReadOnlyList<ContentPackage>>(
            view.Mods.Select(Package).ToArray());
    }

    /// <inheritdoc />
    public Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        RequireInstance(request.InstanceId);
        var plan = Plan(request.Selections);
        return Task.FromResult(new ContentResolution(plan.CanApply, plan.Packages, plan.Next)
        {
            Conflicts = plan.Conflicts,
            Warnings = plan.Warnings,
        });
    }

    /// <inheritdoc />
    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await Task.CompletedTask.ConfigureAwait(false);
        RequireInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Applying RimWorld mods rewrites ModsConfig.xml; re-run with confirmation.");
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Resolve));
        var plan = Plan(request.Selections);
        if (!plan.CanApply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "RimWorld cannot apply this selection: "
                + string.Join("; ", plan.Conflicts.Select(conflict => conflict.Message)));
        }

        if (workspace.IsGameRunning)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "RimWorld is running. Close the game before changing mods.");
        }

        try
        {
            if (plan.NeedsWrite)
            {
                if (plan.Disable.Count > 0)
                    workspace.SetActive(plan.Disable, enabled: false);
                if (plan.Enable.Count > 0)
                    workspace.SetActive(plan.Enable, enabled: true);
                // The toggles append ids in request order; the sort path is what restores RimWorld's
                // pinned-first order, and it writes through the same journal and backup as the
                // command.
                workspace.ApplySort(force: false);
            }

            progress?.Report(new ContentApplyProgress(
                ContentApplyStages.Write,
                Done: plan.Disable.Count + plan.Enable.Count,
                Total: plan.Disable.Count + plan.Enable.Count));
        }
        catch (InvalidOperationException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Verify));
        var closure = Closure(workspace.Status());
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Complete, closure.Count, closure.Count, 1));
        return new ContentApplyResult(
            Applied: true,
            closure,
            plan.Warnings,
            PlayCommand.ToCommandLine())
        {
            NextCommand = PlayCommand,
        };
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled RimWorld mods rewrites ModsConfig.xml; re-run with --yes.");
        }

        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one installed package id from the profile.");
        }

        var status = RequireStatus();
        var installed = status.Mods
            .Select(mod => mod.PackageId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in request.EntryIds)
        {
            if (!installed.Contains(id))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"No installed RimWorld mod has package id '{id}'. Run "
                    + "'rl rimworld mods list --all' to see installed ids.");
            }
        }

        try
        {
            workspace.SetActive(request.EntryIds, request.Enabled);
        }
        catch (InvalidOperationException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        return await ProfileAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Writing a RimWorld load order rewrites ModsConfig.xml; re-run with --yes.");
        }

        ct.ThrowIfCancellationRequested();
        var status = RequireStatus();
        var installed = status.Mods
            .Select(mod => mod.PackageId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = status.ActiveMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Name every active entry, first to last.");
        }

        foreach (var id in request.EntryIds)
        {
            if (!installed.Contains(id))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"No installed RimWorld mod has package id '{id}'.");
            }

            if (!active.Contains(id))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"RimWorld mod '{id}' is installed but not active; enable it before ordering it.");
            }
        }

        if (request.EntryIds.Count != status.ActiveMods.Count
            || request.EntryIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != request.EntryIds.Count)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "The order must name every active entry exactly once; "
                + $"this profile has {status.ActiveMods.Count} active entries.");
        }

        try
        {
            workspace.ApplyOrder(request.EntryIds);
        }
        catch (InvalidOperationException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        return await ProfileAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Writing a computed RimWorld load order rewrites ModsConfig.xml; re-run with --yes.");
        }

        ct.ThrowIfCancellationRequested();
        RequireStatus();
        try
        {
            workspace.ApplySort(request.Force);
        }
        catch (InvalidOperationException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        return await ProfileAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The install status an edit mutates, or a typed refusal when there is nothing safe to
    /// write: no install, an unreadable ModsConfig.xml, or a running game.</summary>
    private RimWorldStatus RequireStatus()
    {
        var status = workspace.Status();
        if (!status.Found)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "RimWorld is not installed, so there is no content instance to edit.");
        }

        if (status.SortDiagnostics.Any(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.UnreadableModsConfig))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "ModsConfig.xml cannot be read. Fix or remove it before editing content.");
        }

        if (status.GameRunning)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "RimWorld is running. Close the game before changing mods.");
        }

        return status;
    }

    private async Task<ContentProfile> ProfileAsync(CancellationToken ct)
    {
        var profiles = await ListProfilesAsync(ct).ConfigureAwait(false);
        return profiles.FirstOrDefault()
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "RimWorld is not installed, so there is no content instance to edit.");
    }

    private static IReadOnlyList<ContentConflict> Conflicts(RimWorldStatus status) =>
        status.SortDiagnostics
            .Where(diagnostic =>
                string.Equals(diagnostic.Severity, "error", StringComparison.Ordinal))
            .Select(diagnostic => new ContentConflict(
                diagnostic.PackageId ?? string.Empty,
                NeutralKind(diagnostic.Code),
                diagnostic.Message))
            .ToArray();

    private static IReadOnlyList<string> Warnings(RimWorldStatus status) =>
        status.SortDiagnostics
            .Where(diagnostic =>
                !string.Equals(diagnostic.Severity, "error", StringComparison.Ordinal))
            .Select(diagnostic => diagnostic.Message)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Maps RimWorld's stable findings onto the neutral sort vocabulary. A code with no
    /// neutral equivalent stays as-is, so a surface still sees the game's own token.</summary>
    private static string NeutralKind(string code) => code switch
    {
        RimWorldDiagnosticCodes.MissingDependency
            or RimWorldDiagnosticCodes.MissingActiveMod => ContentSortConflictKinds.MissingMaster,
        RimWorldDiagnosticCodes.MissingReference => ContentSortConflictKinds.MissingReference,
        RimWorldDiagnosticCodes.DuplicatePackageId => ContentSortConflictKinds.Duplicate,
        RimWorldDiagnosticCodes.Cycle => ContentSortConflictKinds.Cycle,
        _ => code,
    };

    private ContentPlan Plan(IReadOnlyList<ContentSelection> selections)
    {
        var status = workspace.Status();
        if (!status.Found)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "RimWorld is not installed, so there is no content instance to plan against.");
        }

        if (status.SortDiagnostics.Any(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.UnreadableModsConfig))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "ModsConfig.xml cannot be read. Fix or remove it before applying content.");
        }

        var byId = new Dictionary<string, RimWorldMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in status.Mods)
            byId.TryAdd(mod.PackageId, mod);
        var installed = byId.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var current = status.ActiveMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var desired = new HashSet<string>(status.ActiveMods, StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<ContentConflict>();

        foreach (var selection in selections)
        {
            if (string.IsNullOrWhiteSpace(selection.PackageId))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    "A RimWorld content selection needs an installed package id.");
            }

            if (!byId.TryGetValue(selection.PackageId, out var mod))
            {
                conflicts.Add(new ContentConflict(
                    selection.PackageId,
                    "missing",
                    $"No installed RimWorld mod has package id '{selection.PackageId}'."));
                continue;
            }

            if (selection.Enabled)
                desired.Add(mod.PackageId);
            else
                desired.Remove(mod.PackageId);
        }

        // Close over declared dependencies among installed mods. RimWorld loads a required
        // dependency even when ModsConfig left it out, so a plan that ignored the edge would let the
        // sorter report a missing dependency the same command could have satisfied. 1.6
        // alternativePackageIds are accepted as satisfying the edge.
        var autoEnabled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(desired.Where(installed.Contains));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!visited.Add(id) || !byId.TryGetValue(id, out var dependent))
                continue;
            foreach (var dependency in Dependencies(dependent))
            {
                if (string.IsNullOrWhiteSpace(dependency.PackageId))
                    continue;
                var satisfied = dependency.AllPackageIds.FirstOrDefault(id =>
                        desired.Contains(id) && byId.ContainsKey(id))
                    ?? dependency.AllPackageIds.FirstOrDefault(byId.ContainsKey);
                if (satisfied is null)
                {
                    conflicts.Add(new ContentConflict(
                        dependency.PackageId,
                        "missing-dependency",
                        $"'{dependent.PackageId}' requires '{dependency.PackageId}', which is not "
                        + "installed."
                        + (dependency.WorkshopId is { } workshop
                            ? $" Install it with: rl rimworld mods install {workshop}"
                            : string.Empty)));
                    continue;
                }
                var required = byId[satisfied];
                if (desired.Contains(required.PackageId))
                {
                    queue.Enqueue(required.PackageId);
                    continue;
                }
                desired.Add(required.PackageId);
                autoEnabled[required.PackageId] = dependent.PackageId;
                queue.Enqueue(required.PackageId);
            }
        }

        // An active id with no installed mod cannot be represented in the closure and cannot be
        // toggled through SetActive, so the plan refuses instead of pretending it is clean.
        foreach (var id in desired
            .Where(id => !installed.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase))
        {
            conflicts.Add(new ContentConflict(
                id,
                "missing",
                $"Active mod '{id}' is not installed under the game's Data or Mods folders."));
        }

        var desiredMods = desired
            .Where(installed.Contains)
            .Select(id => byId[id])
            .ToArray();
        // Duplicates are a catalog fact, not a property of the single entry the closure keeps, so
        // the sorter receives them explicitly or they would be silently dropped from the plan.
        var duplicates = status.Mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => new RimWorldDuplicate(
                group.Key,
                group.Select(mod => mod.Path).Distinct(StringComparer.Ordinal).ToArray()))
            .ToArray();
        var sort = RimWorldSorter.Sort(
            desiredMods, status.GameVersion, duplicates, workspace.Rules);
        var warnings = new List<string>();
        foreach (var diagnostic in sort.Diagnostics)
        {
            if (diagnostic.Severity == "error")
            {
                conflicts.Add(new ContentConflict(
                    diagnostic.PackageId ?? string.Empty,
                    NeutralKind(diagnostic.Code),
                    diagnostic.Message));
            }
            else
            {
                warnings.Add(diagnostic.Message);
            }
        }

        // Catalog and configuration findings are not part of the desired-set sort (a skipped
        // About.xml or a duplicate report would vanish), so carry them separately. Duplicates are
        // already a typed conflict from the sorter above. A skipped or malformed mod is an
        // observation, not a reason to refuse the selected closure: a selected mod that needs it
        // still produces the missing-dependency conflict.
        foreach (var issue in status.Issues)
            warnings.Add(issue.Message);

        foreach (var (required, dependent) in autoEnabled
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"'{required}' is enabled because '{dependent}' requires it.");
        }

        var packages = sort.Order
            .Where(id => byId.ContainsKey(id))
            .Select(id => Package(byId[id]))
            .ToArray();
        var enable = desired
            .Where(id => installed.Contains(id) && !current.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var disable = current
            .Where(id => installed.Contains(id) && !desired.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ContentPlan(
            conflicts.Count == 0,
            enable.Length > 0 || disable.Length > 0 || !status.LoadOrderClean,
            packages,
            conflicts,
            warnings,
            enable,
            disable,
            conflicts.Count == 0 ? "rl rimworld play --allow-launch" : "rl rimworld mods validate");
    }

    private static IEnumerable<RimWorldDependency> Dependencies(RimWorldMod mod) =>
        mod.DependencyDetails.Count > 0
            ? mod.DependencyDetails
            : mod.Dependencies.Select(RimWorldDependency.FromPackageId);

    private static IReadOnlyList<ContentPackage> Closure(RimWorldStatus status)
    {
        var byId = new Dictionary<string, RimWorldMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in status.Mods)
            byId.TryAdd(mod.PackageId, mod);
        return status.ActiveMods
            .Where(id => byId.ContainsKey(id))
            .Select(id => Package(byId[id]))
            .ToArray();
    }

    private static ContentEntry Entry(RimWorldMod mod, int? order = null) => new(
        mod.PackageId,
        mod.Name,
        ContentKinds.Mod,
        mod.ModVersion,
        SourceToken(mod.Source),
        mod.Active)
    {
        Dependencies = mod.Dependencies,
        Facts = Facts(mod),
        Order = order,
    };

    private static ContentPackage Package(RimWorldMod mod) => new(
        mod.PackageId,
        mod.Name,
        ContentKinds.Mod,
        mod.ModVersion,
        SourceToken(mod.Source),
        mod.Author)
    {
        Dependencies = mod.Dependencies
            .Select(id => new ContentPackageDependency(id))
            .ToArray(),
        Facts = Facts(mod),
    };

    private static Dictionary<string, string> Facts(RimWorldMod mod)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["source"] = SourceToken(mod.Source),
        };
        if (!string.IsNullOrWhiteSpace(mod.Author))
            facts["author"] = mod.Author;
        if (mod.SupportedVersionText is { } versions)
            facts["supportedVersions"] = versions;
        return facts;
    }

    private static string SourceToken(RimWorldModSource source) => source switch
    {
        RimWorldModSource.Official => "official",
        RimWorldModSource.Workshop => "workshop",
        _ => "local",
    };

    private static bool IsModKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind)
        || string.Equals(kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase);

    private static bool AcceptsOptionalInstance(string? instanceId) =>
        string.IsNullOrWhiteSpace(instanceId)
        || string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal);

    private static void RequireInstance(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"A RimWorld content request needs an instance id; use '{ContentInstanceIds.Single}'.");
        }

        if (!string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"RimWorld exposes one install as '{ContentInstanceIds.Single}', not '{instanceId}'.");
        }
    }

    private sealed record ContentPlan(
        bool CanApply,
        bool NeedsWrite,
        IReadOnlyList<ContentPackage> Packages,
        IReadOnlyList<ContentConflict> Conflicts,
        IReadOnlyList<string> Warnings,
        IReadOnlyList<string> Enable,
        IReadOnlyList<string> Disable,
        string Next);
}
