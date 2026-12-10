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
internal sealed class RimWorldContentGame(RimWorldWorkspace workspace) : IContentGame, IContentApply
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
    public Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var status = workspace.Status();
        if (!status.Found)
            return Task.FromResult<IReadOnlyList<ContentProfile>>([]);
        return Task.FromResult<IReadOnlyList<ContentProfile>>(
        [
            new ContentProfile(
                GameId,
                ContentInstanceIds.Single,
                "RimWorld",
                status.GameVersion,
                status.Mods.Select(Entry).ToArray(),
                Policy),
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
        // sorter report a missing dependency the same command could have satisfied.
        var autoEnabled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(desired.Where(installed.Contains));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!visited.Add(id) || !byId.TryGetValue(id, out var dependent))
                continue;
            foreach (var dependency in dependent.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dependency) || desired.Contains(dependency))
                    continue;
                if (!byId.TryGetValue(dependency, out var required))
                {
                    conflicts.Add(new ContentConflict(
                        dependency,
                        "missing-dependency",
                        $"'{dependent.PackageId}' requires '{dependency}', which is not installed."));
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
        var sort = RimWorldSorter.Sort(desiredMods, status.GameVersion);
        var warnings = new List<string>();
        foreach (var diagnostic in sort.Diagnostics)
        {
            if (diagnostic.Severity == "error")
            {
                conflicts.Add(new ContentConflict(
                    diagnostic.PackageId ?? string.Empty,
                    diagnostic.Code,
                    diagnostic.Message));
            }
            else
            {
                warnings.Add(diagnostic.Message);
            }
        }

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

    private static ContentEntry Entry(RimWorldMod mod) => new(
        mod.PackageId,
        mod.Name,
        ContentKinds.Mod,
        mod.ModVersion,
        SourceToken(mod.Source),
        mod.Active)
    {
        Dependencies = mod.Dependencies,
        Facts = Facts(mod),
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
