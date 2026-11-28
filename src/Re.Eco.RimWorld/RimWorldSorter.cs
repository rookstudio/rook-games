namespace Re.Eco.RimWorld;

/// <summary>Computes RimWorld's load order for the active mods. Official content is pinned in
/// canonical DLC order, Harmony and Prepatcher are pinned ahead of ordinary mods, and the remaining
/// graph follows <c>modDependencies</c>, <c>loadAfter</c>/<c>loadBefore</c> and their forced forms.
/// Ties break alphabetically by package id so the same input always produces the same order.</summary>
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

    /// <summary>Sorts the active mods and reports every ordering problem it observed.</summary>
    public static RimWorldSortResult Sort(
        IReadOnlyList<RimWorldMod> activeMods,
        string? gameVersion,
        IReadOnlyList<RimWorldDuplicate>? duplicates = null)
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
        var incompatiblePairs = new SortedSet<string>(StringComparer.Ordinal);
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);

        void AddEdge(string from, string to)
        {
            if (!mods.ContainsKey(from) || !mods.ContainsKey(to)
                || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                return;
            if (edges[from].Add(to))
                indegree[to]++;
        }

        foreach (var mod in mods.Values)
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

            foreach (var target in mod.LoadAfter.Concat(mod.ForceLoadAfter))
                AddEdge(target, mod.PackageId);
            foreach (var target in mod.LoadBefore.Concat(mod.ForceLoadBefore))
                AddEdge(mod.PackageId, target);

            foreach (var incompatible in mod.IncompatibleWith)
            {
                if (!mods.ContainsKey(incompatible))
                    continue;
                var ids = new[] { mod.PackageId, mods[incompatible].PackageId }
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var pair = $"{ids[0]} <-> {ids[1]}";
                if (incompatiblePairs.Add(pair))
                {
                    diagnostics.Add(RimWorldDiagnostic.Error(
                        RimWorldDiagnosticCodes.Incompatible,
                        $"Active mods '{ids[0]}' and '{ids[1]}' declare each other incompatible.",
                        ids[0],
                        [mods[ids[0]].Path, mods[ids[1]].Path]));
                }
            }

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

        var ready = new SortedSet<string>(ReadyComparer(mods));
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
            .OrderBy(key => Priority(mods[key]))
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

        return new RimWorldSortResult(
            ordered,
            diagnostics,
            cycleMembers,
            missing.ToArray(),
            incompatiblePairs.ToArray(),
            unsupported.ToArray());
    }

    private static IComparer<string> ReadyComparer(IReadOnlyDictionary<string, RimWorldMod> mods) =>
        Comparer<string>.Create((left, right) =>
        {
            var priority = Priority(mods[left]).CompareTo(Priority(mods[right]));
            return priority != 0
                ? priority
                : string.Compare(left, right, StringComparison.Ordinal);
        });

    private static int Priority(RimWorldMod mod)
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
        return mod.Source == RimWorldModSource.Official
            ? RimWorldModCatalog.OfficialContentOrder.Count + 6
            : 100;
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
