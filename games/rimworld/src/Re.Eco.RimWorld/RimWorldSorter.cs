namespace Re.Eco.RimWorld;

/// <summary>Computes RimWorld's load order for the active mods. Official content is pinned in
/// canonical DLC order, Harmony and Prepatcher are pinned ahead of ordinary mods, and the remaining
/// graph follows <c>modDependencies</c>, <c>loadAfter</c>/<c>loadBefore</c> and their forced forms.
/// Community and user rules add the same edges plus <c>loadTop</c>/<c>loadBottom</c> tiers,
/// incompatibilities and framework hints. Ties break alphabetically by package id so the same input
/// always produces the same order.</summary>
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

    /// <summary>Sorts the active mods and reports every ordering problem it observed.</summary>
    public static RimWorldSortResult Sort(
        IReadOnlyList<RimWorldMod> activeMods,
        string? gameVersion,
        IReadOnlyList<RimWorldDuplicate>? duplicates = null,
        RimWorldRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(activeMods);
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

        var edges = mods.Keys.ToDictionary(key => key, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        var indegree = mods.Keys.ToDictionary(key => key, _ => 0, StringComparer.OrdinalIgnoreCase);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var forcedMissing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var incompatiblePairs = new SortedSet<string>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        var rulesApplied = 0;

        void AddEdge(string from, string to)
        {
            if (!mods.ContainsKey(from) || !mods.ContainsKey(to)
                || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                return;
            if (edges[from].Add(to))
                indegree[to]++;
        }

        void AddReference(RimWorldMod mod, string? target, string field, bool after, bool forced)
        {
            if (string.IsNullOrWhiteSpace(target))
                return;
            if (mods.ContainsKey(target))
            {
                if (after)
                    AddEdge(target, mod.PackageId);
                else
                    AddEdge(mod.PackageId, target);
                return;
            }

            var key = $"{mod.PackageId}|{field}|{target}";
            if (!references.Add(key))
                return;
            var message = $"'{mod.PackageId}' declares {field} '{target}', which is not active.";
            if (forced)
            {
                forcedMissing.Add(key);
                diagnostics.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.MissingReference,
                    message + " A forced edge has no target to honor; enable the mod or remove "
                        + "the forced entry.",
                    mod.PackageId));
            }
            else
            {
                diagnostics.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.MissingReference,
                    message + " The edge is ignored for this order.",
                    mod.PackageId));
            }
        }

        void AddIncompatible(string left, string right)
        {
            if (!mods.TryGetValue(left, out var leftMod) || !mods.TryGetValue(right, out var rightMod))
                return;
            var ids = new[] { leftMod.PackageId, rightMod.PackageId }
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var pair = $"{ids[0]} <-> {ids[1]}";
            if (incompatiblePairs.Add(pair))
            {
                diagnostics.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.Incompatible,
                    $"Active mods '{ids[0]}' and '{ids[1]}' declare each other incompatible.",
                    ids[0],
                    [leftMod.Path, rightMod.Path]));
            }
        }

        foreach (var mod in mods.Values)
        {
            if (mod.DependencyDetails.Count > 0)
            {
                foreach (var dependency in mod.DependencyDetails)
                {
                    var satisfied = dependency.AllPackageIds.FirstOrDefault(mods.ContainsKey);
                    if (satisfied is not null)
                    {
                        AddEdge(satisfied, mod.PackageId);
                    }
                    else if (missing.Add(dependency.PackageId))
                    {
                        diagnostics.Add(RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.MissingDependency,
                            MissingDependencyMessage(mod, dependency),
                            mod.PackageId));
                    }
                }
            }
            else
            {
                foreach (var dependency in mod.Dependencies)
                {
                    if (mods.ContainsKey(dependency))
                        AddEdge(dependency, mod.PackageId);
                    else if (missing.Add(dependency))
                    {
                        diagnostics.Add(RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.MissingDependency,
                            $"'{mod.PackageId}' needs '{dependency}', which is not in the active set. "
                            + "Enable it or remove the dependency.",
                            mod.PackageId));
                    }
                }
            }

            foreach (var target in mod.LoadAfter)
                AddReference(mod, target, "loadAfter", after: true, forced: false);
            foreach (var target in mod.ForceLoadAfter)
                AddReference(mod, target, "forceLoadAfter", after: true, forced: true);
            foreach (var target in mod.LoadBefore)
                AddReference(mod, target, "loadBefore", after: false, forced: false);
            foreach (var target in mod.ForceLoadBefore)
                AddReference(mod, target, "forceLoadBefore", after: false, forced: true);

            if (rules?.Find(mod.PackageId) is { } rule)
            {
                rulesApplied++;
                foreach (var target in rule.LoadAfter)
                    AddEdge(target, mod.PackageId);
                foreach (var target in rule.LoadBefore)
                    AddEdge(mod.PackageId, target);
                foreach (var target in rule.IncompatibleWith)
                    AddIncompatible(mod.PackageId, target);
            }

            foreach (var incompatible in mod.IncompatibleWith)
                AddIncompatible(mod.PackageId, incompatible);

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
        }

        var ready = new SortedSet<string>(ReadyComparer(mods, rules));
        foreach (var (key, degree) in indegree)
        {
            if (degree == 0)
                ready.Add(key);
        }
        var ordered = new List<string>();
        while (ready.Count > 0)
        {
            var next = ready.Min!;
            ready.Remove(next);
            ordered.Add(mods[next].PackageId);
            foreach (var target in edges[next])
            {
                indegree[target]--;
                if (indegree[target] == 0)
                    ready.Add(target);
            }
        }

        var remaining = mods.Keys
            .Where(key => !ordered.Contains(mods[key].PackageId, StringComparer.OrdinalIgnoreCase))
            .OrderBy(key => Priority(mods[key], rules))
            .ThenBy(key => key, StringComparer.Ordinal)
            .Select(key => mods[key].PackageId)
            .ToArray();
        if (remaining.Length > 0)
            ordered.AddRange(remaining);

        var cycleMembers = FindCycleMembers(mods, edges)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var member in cycleMembers)
        {
            diagnostics.Add(RimWorldDiagnostic.Error(
                RimWorldDiagnosticCodes.Cycle,
                $"Load-order cycle includes '{member}'. Remove one loadAfter/modDependencies edge or "
                + "use --force to write the order anyway.",
                member));
        }

        AddRuleTierDiagnostics(ordered, mods, rules, diagnostics);
        AddFrameworkDiagnostics(mods, rules, diagnostics);

        return new RimWorldSortResult(
            ordered,
            diagnostics,
            cycleMembers,
            missing.ToArray(),
            incompatiblePairs.ToArray(),
            unsupported.ToArray())
        {
            RulesApplied = rulesApplied,
            MissingReferences = forcedMissing.ToArray(),
        };
    }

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

    private static IComparer<string> ReadyComparer(
        IReadOnlyDictionary<string, RimWorldMod> mods,
        RimWorldRules? rules) =>
        Comparer<string>.Create((left, right) =>
        {
            var priority = Priority(mods[left], rules).CompareTo(Priority(mods[right], rules));
            return priority != 0
                ? priority
                : string.Compare(left, right, StringComparison.Ordinal);
        });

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
}
