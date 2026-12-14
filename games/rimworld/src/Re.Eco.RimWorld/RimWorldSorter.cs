using Re.GameKit;
using Re.Product;

namespace Re.Eco.RimWorld;

/// <summary>Computes RimWorld's load order for the active mods. Official content is pinned in
/// canonical DLC order, Harmony and Prepatcher are pinned ahead of ordinary mods, and the remaining
/// graph follows <c>modDependencies</c>, <c>loadAfter</c>/<c>loadBefore</c> and their forced forms.
/// Community and user rules add the same edges plus <c>loadTop</c>/<c>loadBottom</c> tiers,
/// incompatibilities and framework hints. Ties break alphabetically by package id so the same input
/// always produces the same order. The entries and constraints are planned by the neutral
/// <see cref="ContentSortPlanner"/> so the module's content-sort provider returns the same order.</summary>
public static class RimWorldSorter
{
    /// <summary>Pinned package ids for the official game and two loader-critical community mods.</summary>
    public static readonly IReadOnlyDictionary<string, int> PinnedPackageIds =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ludeon.rimworld"] = 0,
            ["ludeon.rimworld.royalty"] = 1,
            ["ludeon.rimworld.ideology"] = 2,
            ["ludeon.rimworld.biotech"] = 3,
            ["ludeon.rimworld.anomaly"] = 4,
            ["ludeon.rimworld.odyssey"] = 5,
            ["brrainz.harmony"] = 20,
            ["zetrith.prepatcher"] = 21,
        };

    private const int LoadTopPriority = 30;
    private const int OrdinaryPriority = 100;
    private const int LoadBottomPriority = 1000;

    /// <summary>Builds the neutral sort entries for the active mods and plans them without writing.</summary>
    internal static ContentSortPlan Plan(
        string instanceId,
        IReadOnlyList<RimWorldMod> activeMods,
        string? gameVersion,
        IReadOnlyList<RimWorldDuplicate>? duplicates = null,
        RimWorldRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(activeMods);
        var build = Build(activeMods, gameVersion, duplicates, rules);
        return ContentSortPlanner.Plan(instanceId, build.Entries);
    }

    /// <summary>Sorts the active mods and reports every ordering problem it observed.</summary>
    public static RimWorldSortResult Sort(
        IReadOnlyList<RimWorldMod> activeMods,
        string? gameVersion,
        IReadOnlyList<RimWorldDuplicate>? duplicates = null,
        RimWorldRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(activeMods);
        var build = Build(activeMods, gameVersion, duplicates, rules);
        var plan = ContentSortPlanner.Plan(ContentInstanceIds.Single, build.Entries);
        return Resolve(build, plan);
    }

    private static BuildState Build(
        IReadOnlyList<RimWorldMod> activeMods,
        string? gameVersion,
        IReadOnlyList<RimWorldDuplicate>? duplicates,
        RimWorldRules? rules)
    {
        var diagnostics = new List<RimWorldDiagnostic>();
        var mods = new Dictionary<string, RimWorldMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in activeMods.OrderBy(mod => mod.PackageId, StringComparer.Ordinal))
        {
            if (!mods.TryAdd(mod.PackageId, mod))
            {
                diagnostics.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.DuplicatePackageId,
                    $"Active mod '{mod.PackageId}' is installed more than once; only "
                    + $"{mods[mod.PackageId].Path} is used.",
                    mod.PackageId,
                    [mods[mod.PackageId].Path, mod.Path]));
            }
        }
        foreach (var duplicate in duplicates ?? [])
        {
            if (!diagnostics.Any(item => item.Code == RimWorldDiagnosticCodes.DuplicatePackageId
                && string.Equals(item.PackageId, duplicate.PackageId, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.DuplicatePackageId,
                    $"Package id '{duplicate.PackageId}' is installed more than once: "
                    + string.Join(", ", duplicate.Paths),
                    duplicate.PackageId,
                    duplicate.Paths));
            }
        }

        var entries = new List<ContentSortEntry>();
        var missingDependencyLookup =
            new Dictionary<string, MissingDependencyMeta>(StringComparer.OrdinalIgnoreCase);
        var forcedQueues =
            new Dictionary<string, Queue<ForcedReferenceMeta>>(StringComparer.OrdinalIgnoreCase);
        var incompatibleByPair =
            new Dictionary<string, IncompatibleMeta>(StringComparer.OrdinalIgnoreCase);
        var incompatiblePairs = new SortedSet<string>(StringComparer.Ordinal);
        var forcedKeys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        var rulesApplied = 0;

        var orderedMods = mods.Values
            .OrderBy(mod => mod.PackageId, StringComparer.Ordinal)
            .ToArray();
        foreach (var mod in orderedMods)
        {
            var masters = new List<string>();
            if (mod.DependencyDetails.Count > 0)
            {
                foreach (var dependency in mod.DependencyDetails)
                {
                    var satisfied = dependency.AllPackageIds.FirstOrDefault(mods.ContainsKey);
                    if (satisfied is not null)
                    {
                        masters.Add(mods[satisfied].PackageId);
                    }
                    else
                    {
                        masters.Add(dependency.PackageId);
                        missingDependencyLookup.TryAdd(
                            PairKey(mod.PackageId, dependency.PackageId),
                            new MissingDependencyMeta(mod, dependency));
                    }
                }
            }
            else
            {
                foreach (var dependency in mod.Dependencies)
                {
                    if (mods.TryGetValue(dependency, out var target))
                    {
                        masters.Add(target.PackageId);
                    }
                    else
                    {
                        masters.Add(dependency);
                        missingDependencyLookup.TryAdd(
                            PairKey(mod.PackageId, dependency),
                            new MissingDependencyMeta(mod, RimWorldDependency.FromPackageId(dependency)));
                    }
                }
            }

            var after = new List<string>();
            var before = new List<string>();
            var forceAfter = new List<string>();
            var forceBefore = new List<string>();
            var incompatibleWith = new List<string>();

            void AddReference(
                List<string> list,
                string? target,
                string field,
                bool forced)
            {
                if (string.IsNullOrWhiteSpace(target))
                    return;
                if (mods.TryGetValue(target, out var targetMod))
                {
                    list.Add(targetMod.PackageId);
                    return;
                }

                var key = $"{mod.PackageId}|{field}|{target}";
                if (!referencedKeys.Add(key))
                    return;
                list.Add(target);
                if (forced)
                {
                    forcedKeys.Add(key);
                    var queueKey = PairKey(mod.PackageId, target);
                    if (!forcedQueues.TryGetValue(queueKey, out var queue))
                        forcedQueues[queueKey] = queue = new Queue<ForcedReferenceMeta>();
                    queue.Enqueue(new ForcedReferenceMeta(mod.PackageId, field, target));
                }
                else
                {
                    diagnostics.Add(RimWorldDiagnostic.Warning(
                        RimWorldDiagnosticCodes.MissingReference,
                        $"'{mod.PackageId}' declares {field} '{target}', which is not active. "
                        + "The edge is ignored for this order.",
                        mod.PackageId));
                }
            }

            foreach (var target in mod.LoadAfter)
                AddReference(after, target, "loadAfter", forced: false);
            foreach (var target in mod.ForceLoadAfter)
                AddReference(forceAfter, target, "forceLoadAfter", forced: true);
            foreach (var target in mod.LoadBefore)
                AddReference(before, target, "loadBefore", forced: false);
            foreach (var target in mod.ForceLoadBefore)
                AddReference(forceBefore, target, "forceLoadBefore", forced: true);

            void AddIncompatible(string right)
            {
                if (!mods.TryGetValue(right, out var rightMod))
                    return;
                var ids = new[] { mod.PackageId, rightMod.PackageId }
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var pair = $"{ids[0]} <-> {ids[1]}";
                incompatiblePairs.Add(pair);
                incompatibleByPair.TryAdd(
                    pair,
                    new IncompatibleMeta(
                        RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.Incompatible,
                            $"Active mods '{ids[0]}' and '{ids[1]}' declare each other incompatible.",
                            ids[0],
                            [mod.Path, rightMod.Path])));
                incompatibleWith.Add(rightMod.PackageId);
            }

            if (rules?.Find(mod.PackageId) is { } rule)
            {
                rulesApplied++;
                foreach (var target in rule.LoadAfter)
                {
                    if (!string.IsNullOrWhiteSpace(target)
                        && mods.TryGetValue(target, out var targetMod))
                    {
                        after.Add(targetMod.PackageId);
                    }
                }
                foreach (var target in rule.LoadBefore)
                {
                    if (!string.IsNullOrWhiteSpace(target)
                        && mods.TryGetValue(target, out var targetMod))
                    {
                        before.Add(targetMod.PackageId);
                    }
                }
                foreach (var target in rule.IncompatibleWith)
                    AddIncompatible(target);
            }
            foreach (var incompatible in mod.IncompatibleWith)
                AddIncompatible(incompatible);

            if (mod.SupportedVersions.Count > 0
                && !string.IsNullOrWhiteSpace(gameVersion)
                && !mod.SupportedVersions.Contains(gameVersion, StringComparer.OrdinalIgnoreCase))
            {
                unsupported.Add(mod.PackageId);
                diagnostics.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.UnsupportedVersion,
                    $"'{mod.PackageId}' supports {string.Join(", ", mod.SupportedVersions)} but the "
                    + $"game reports {gameVersion}.",
                    mod.PackageId));
            }

            entries.Add(new ContentSortEntry(
                mod.PackageId,
                Masters: masters,
                After: after,
                Before: before)
            {
                Tier = Priority(mod, rules),
                ForceAfter = forceAfter,
                ForceBefore = forceBefore,
                IncompatibleWith = incompatibleWith,
                Framework = rules?.Find(mod.PackageId) is { IsFramework: true },
            });
        }

        var edges = entries.ToDictionary(
            entry => entry.Id,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            void AddEdge(string from, string to)
            {
                if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
                    || !edges.TryGetValue(from, out var targets)
                    || !edges.ContainsKey(to))
                {
                    return;
                }
                targets.Add(to);
            }

            foreach (var master in entry.Masters ?? [])
                AddEdge(master, entry.Id);
            foreach (var target in entry.After ?? [])
                AddEdge(target, entry.Id);
            foreach (var target in entry.ForceAfter)
                AddEdge(target, entry.Id);
            foreach (var target in entry.Before ?? [])
                AddEdge(entry.Id, target);
            foreach (var target in entry.ForceBefore)
                AddEdge(entry.Id, target);
        }

        return new BuildState(
            entries,
            mods,
            diagnostics,
            missingDependencyLookup,
            forcedQueues,
            incompatibleByPair,
            incompatiblePairs,
            forcedKeys,
            unsupported,
            edges,
            rules,
            rulesApplied);
    }

    private static RimWorldSortResult Resolve(BuildState build, ContentSortPlan plan)
    {
        var diagnostics = new List<RimWorldDiagnostic>(build.Diagnostics);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var emittedIncompatible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] cycleMembers = [];

        foreach (var conflict in plan.Conflicts)
        {
            switch (conflict.Kind)
            {
                case ContentSortConflictKinds.MissingMaster:
                {
                    var modId = conflict.EntryIds.Count > 0 ? conflict.EntryIds[0] : string.Empty;
                    var targetId = conflict.EntryIds.Count > 1 ? conflict.EntryIds[1] : string.Empty;
                    if (modId.Length > 0
                        && targetId.Length > 0
                        && build.MissingDependencyLookup.TryGetValue(
                            PairKey(modId, targetId), out var meta))
                    {
                        if (missing.Add(meta.Dependency.PackageId))
                        {
                            diagnostics.Add(RimWorldDiagnostic.Error(
                                RimWorldDiagnosticCodes.MissingDependency,
                                MissingDependencyMessage(meta.Mod, meta.Dependency),
                                meta.Mod.PackageId));
                        }
                    }
                    else
                    {
                        if (missing.Add(targetId))
                        {
                            diagnostics.Add(RimWorldDiagnostic.Error(
                                RimWorldDiagnosticCodes.MissingDependency,
                                conflict.Message,
                                modId.Length > 0 ? modId : null));
                        }
                    }
                    break;
                }
                case ContentSortConflictKinds.MissingReference:
                {
                    var modId = conflict.EntryIds.Count > 0 ? conflict.EntryIds[0] : string.Empty;
                    var targetId = conflict.EntryIds.Count > 1 ? conflict.EntryIds[1] : string.Empty;
                    if (modId.Length > 0
                        && targetId.Length > 0
                        && build.ForcedQueues.TryGetValue(PairKey(modId, targetId), out var queue)
                        && queue.Count > 0)
                    {
                        var meta = queue.Dequeue();
                        diagnostics.Add(RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.MissingReference,
                            $"'{meta.ModId}' declares {meta.Field} '{meta.Target}', which is not "
                            + "active. A forced edge has no target to honor; enable the mod or "
                            + "remove the forced entry.",
                            meta.ModId));
                    }
                    else
                    {
                        diagnostics.Add(RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.MissingReference,
                            conflict.Message,
                            modId.Length > 0 ? modId : null));
                    }
                    break;
                }
                case ContentSortConflictKinds.Incompatible:
                {
                    if (conflict.EntryIds.Count >= 2)
                    {
                        var ids = conflict.EntryIds.Take(2)
                            .Order(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        var pair = $"{ids[0]} <-> {ids[1]}";
                        if (build.IncompatibleByPair.TryGetValue(pair, out var meta))
                        {
                            if (emittedIncompatible.Add(pair))
                                diagnostics.Add(meta.Diagnostic);
                            break;
                        }
                    }
                    var packageId = conflict.EntryIds.Count > 0 ? conflict.EntryIds[0] : null;
                    diagnostics.Add(RimWorldDiagnostic.Error(
                        RimWorldDiagnosticCodes.Incompatible,
                        conflict.Message,
                        packageId));
                    break;
                }
                case ContentSortConflictKinds.Cycle:
                {
                    if (cycleMembers.Length == 0)
                    {
                        var members = FindCycleMembers(build.Mods, build.Edges)
                            .Order(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        cycleMembers = members.Length > 0
                            ? members
                            : conflict.EntryIds
                                .Order(StringComparer.OrdinalIgnoreCase)
                                .ToArray();
                        foreach (var member in cycleMembers)
                        {
                            diagnostics.Add(RimWorldDiagnostic.Error(
                                RimWorldDiagnosticCodes.Cycle,
                                $"Load-order cycle includes '{member}'. Remove one "
                                + "loadAfter/modDependencies edge or use --force to write the order "
                                + "anyway.",
                                member));
                        }
                    }
                    break;
                }
                case ContentSortConflictKinds.Duplicate:
                    // Duplicate package ids are already reported from the catalog and active list
                    // above; the planner sees only the deduplicated active entries.
                    break;
                default:
                    diagnostics.Add(RimWorldDiagnostic.Error(
                        conflict.Kind,
                        conflict.Message,
                        conflict.EntryIds.Count > 0 ? conflict.EntryIds[0] : null));
                    break;
            }
        }

        // The planner does not report a self-incompatible entry, while RimWorld's diagnostic list
        // has always named it; emit any recorded pair the plan did not surface.
        foreach (var pair in build.IncompatibleByPair.Keys.Order(StringComparer.Ordinal))
        {
            if (emittedIncompatible.Add(pair))
                diagnostics.Add(build.IncompatibleByPair[pair].Diagnostic);
        }

        AddRuleTierDiagnostics(plan.Order, build.Mods, build.Rules, diagnostics);
        AddFrameworkDiagnostics(build.Mods, build.Rules, diagnostics);

        return new RimWorldSortResult(
            plan.Order,
            diagnostics,
            cycleMembers,
            missing.ToArray(),
            build.IncompatiblePairs.ToArray(),
            build.Unsupported.ToArray())
        {
            RulesApplied = build.RulesApplied,
            MissingReferences = build.ForcedKeys.ToArray(),
        };
    }

    private static string PairKey(string left, string right) => left + "\0" + right;

    private static string MissingDependencyMessage(RimWorldMod mod, RimWorldDependency dependency)
    {
        var name = string.IsNullOrWhiteSpace(dependency.DisplayName)
            ? string.Empty
            : $" ({dependency.DisplayName})";
        var alternatives = dependency.AlternativePackageIds is { Count: > 0 } alternativeIds
            ? " Any of these also satisfies it: " + string.Join(", ", alternativeIds) + "."
            : string.Empty;
        var workshop = dependency.WorkshopId is { } id
            ? $" Install it with: rl rimworld mods install {id}"
            : string.Empty;
        return $"'{mod.PackageId}' needs '{dependency.PackageId}'{name}, which is not in the "
            + $"active set. Enable it or remove the dependency.{alternatives}{workshop}";
    }

    private static int Priority(RimWorldMod mod, RimWorldRules? rules)
    {
        if (mod.Source == RimWorldModSource.Official)
        {
            var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(mod.Path));
            var index = RimWorldModCatalog.OfficialContentOrder
                .Select((name, position) => (name, position))
                .Where(item => string.Equals(item.name, folder, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.position)
                .DefaultIfEmpty(-1)
                .First();
            if (index >= 0)
                return index;
        }
        if (PinnedPackageIds.TryGetValue(mod.PackageId, out var pinned))
            return pinned;
        if (rules?.Find(mod.PackageId) is { } rule)
        {
            if (rule.LoadBottom)
                return LoadBottomPriority;
            if (rule.LoadTop)
                return LoadTopPriority;
        }
        return mod.Source == RimWorldModSource.Official
            ? RimWorldModCatalog.OfficialContentOrder.Count + 6
            : OrdinaryPriority;
    }

    /// <summary>Reports a tier a hard edge or dependency overrode. The order is still valid, but the
    /// community rule could not be honored, which is exactly what a person needs to know before
    /// blaming the sorter.</summary>
    private static void AddRuleTierDiagnostics(
        IReadOnlyList<string> ordered,
        IReadOnlyDictionary<string, RimWorldMod> mods,
        RimWorldRules? rules,
        List<RimWorldDiagnostic> diagnostics)
    {
        if (rules is null || rules.IsEmpty)
            return;
        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < ordered.Count; index++)
            positions[ordered[index]] = index;
        foreach (var mod in mods.Values)
        {
            var rule = rules.Find(mod.PackageId);
            if (rule is null || (!rule.LoadTop && !rule.LoadBottom))
                continue;
            if (!positions.TryGetValue(mod.PackageId, out var position))
                continue;
            if (rule.LoadBottom)
            {
                var after = ordered
                    .Skip(position + 1)
                    .Where(id => IsOrdinary(mods[id], rules))
                    .ToArray();
                if (after.Length > 0)
                {
                    diagnostics.Add(RimWorldDiagnostic.Warning(
                        RimWorldDiagnosticCodes.RuleConflict,
                        $"Rule puts '{mod.PackageId}' at the bottom, but a dependency or hard edge "
                        + "loads " + string.Join(", ", after) + " after it.",
                        mod.PackageId,
                        [mod.Path]));
                }
            }
            else
            {
                var before = ordered
                    .Take(position)
                    .Where(id => IsOrdinary(mods[id], rules))
                    .ToArray();
                if (before.Length > 0)
                {
                    diagnostics.Add(RimWorldDiagnostic.Warning(
                        RimWorldDiagnosticCodes.RuleConflict,
                        $"Rule puts '{mod.PackageId}' near the top, but a dependency or hard edge "
                        + "loads " + string.Join(", ", before) + " before it.",
                        mod.PackageId,
                        [mod.Path]));
                }
            }
        }
    }

    private static bool IsOrdinary(RimWorldMod mod, RimWorldRules rules)
    {
        if (mod.Source == RimWorldModSource.Official)
            return false;
        if (PinnedPackageIds.ContainsKey(mod.PackageId))
            return false;
        var rule = rules.Find(mod.PackageId);
        return rule is null || (!rule.LoadTop && !rule.LoadBottom);
    }

    private static void AddFrameworkDiagnostics(
        IReadOnlyDictionary<string, RimWorldMod> mods,
        RimWorldRules? rules,
        List<RimWorldDiagnostic> diagnostics)
    {
        if (rules is null || rules.IsEmpty)
            return;
        foreach (var mod in mods.Values)
        {
            if (rules.Find(mod.PackageId) is not { IsFramework: true })
                continue;
            var used = mods.Values.Any(other =>
                !string.Equals(other.PackageId, mod.PackageId, StringComparison.OrdinalIgnoreCase)
                && DependsOn(other, mod.PackageId));
            if (used)
                continue;
            diagnostics.Add(RimWorldDiagnostic.Warning(
                RimWorldDiagnosticCodes.UnusedFramework,
                $"'{mod.PackageId}' is marked as a framework mod, but no active mod depends on it.",
                mod.PackageId,
                [mod.Path]));
        }
    }

    private static bool DependsOn(RimWorldMod mod, string packageId)
    {
        if (mod.DependencyDetails.Count > 0)
            return mod.DependencyDetails.Any(dependency => dependency.IsSatisfiedBy(packageId));
        return mod.Dependencies.Contains(packageId, StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> FindCycleMembers(
        IReadOnlyDictionary<string, RimWorldMod> mods,
        IReadOnlyDictionary<string, HashSet<string>> edges)
    {
        var index = 0;
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lowLinks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        var cycles = new List<string>();

        void StrongConnect(string node)
        {
            indices[node] = index;
            lowLinks[node] = index;
            index++;
            stack.Push(node);
            onStack.Add(node);

            foreach (var target in edges[node])
            {
                if (!indices.ContainsKey(target))
                {
                    StrongConnect(target);
                    lowLinks[node] = Math.Min(lowLinks[node], lowLinks[target]);
                }
                else if (onStack.Contains(target))
                {
                    lowLinks[node] = Math.Min(lowLinks[node], indices[target]);
                }
            }

            if (lowLinks[node] != indices[node])
                return;
            var component = new List<string>();
            string member;
            do
            {
                member = stack.Pop();
                onStack.Remove(member);
                component.Add(member);
            }
            while (!string.Equals(member, node, StringComparison.OrdinalIgnoreCase));

            var selfLoop = component.Count == 1 && edges[component[0]].Contains(component[0]);
            if (component.Count > 1 || selfLoop)
                cycles.AddRange(component.Select(key => mods[key].PackageId));
        }

        foreach (var node in mods.Keys)
        {
            if (!indices.ContainsKey(node))
                StrongConnect(node);
        }
        return cycles;
    }

    private sealed record MissingDependencyMeta(
        RimWorldMod Mod,
        RimWorldDependency Dependency);

    private sealed record ForcedReferenceMeta(
        string ModId,
        string Field,
        string Target);

    private sealed record IncompatibleMeta(
        RimWorldDiagnostic Diagnostic);

    private sealed record BuildState(
        List<ContentSortEntry> Entries,
        Dictionary<string, RimWorldMod> Mods,
        List<RimWorldDiagnostic> Diagnostics,
        Dictionary<string, MissingDependencyMeta> MissingDependencyLookup,
        Dictionary<string, Queue<ForcedReferenceMeta>> ForcedQueues,
        Dictionary<string, IncompatibleMeta> IncompatibleByPair,
        SortedSet<string> IncompatiblePairs,
        SortedSet<string> ForcedKeys,
        SortedSet<string> Unsupported,
        IReadOnlyDictionary<string, HashSet<string>> Edges,
        RimWorldRules? Rules,
        int RulesApplied);
}
