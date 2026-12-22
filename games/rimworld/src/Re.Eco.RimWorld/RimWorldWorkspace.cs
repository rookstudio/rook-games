using Re.GameKit;
using Re.Platform;
using Re.Steam;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>Coordinates RimWorld discovery, mod scanning, sorting, profiles, imports and launch.
/// Every mutating path checks the running game first; every missing precondition throws a message a
/// person can act on instead of returning an empty success.</summary>
public sealed class RimWorldWorkspace
{
    private readonly string? _environmentGameDir;
    private readonly string? _environmentConfigDir;
    private readonly SteamEnvironment? _steam;
    private readonly IExternalHandoff? _externalHandoff;
    private readonly string _cacheRoot;
    private readonly ISelectedFileAccess? _selectedFiles;
    private readonly IImportStaging? _importStaging;
    private readonly Func<bool> _isRunning;
    private readonly RimWorldPlatform? _platform;
    private readonly string? _home;
    private readonly string? _xdgConfigHome;
    private readonly RimWorldRules? _rulesOverride;
    private IRimWorldJournal? _journal;
    private RimWorldRulesLoad? _rules;

    /// <summary>Creates a workspace over the launcher's durable data root. The state root is
    /// <c>&lt;dataRoot&gt;/rimworld</c>; <paramref name="cacheRoot"/> defaults to
    /// <c>&lt;state root&gt;/cache</c> and the module passes
    /// <c>&lt;ProductPaths.Cache&gt;/rimworld</c>.</summary>
    public RimWorldWorkspace(
        string dataRoot,
        string? environmentGameDir = null,
        string? environmentConfigDir = null,
        SteamEnvironment? steam = null,
        Func<bool>? isGameRunning = null,
        RimWorldPlatform? platform = null,
        string? home = null,
        string? xdgConfigHome = null,
        IProcessQuery? processes = null,
        IExternalHandoff? externalHandoff = null,
        RimWorldWorkshopCatalog? workshopCatalog = null,
        RimWorldRules? rules = null,
        string? cacheRoot = null,
        ISelectedFileAccess? selectedFiles = null,
        IImportStaging? importStaging = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        SettingsStore = new RimWorldSettingsStore(dataRoot);
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(SettingsStore.Root, "cache")
            : Path.GetFullPath(cacheRoot);
        _environmentGameDir = environmentGameDir;
        _environmentConfigDir = environmentConfigDir;
        _steam = steam;
        _externalHandoff = externalHandoff;
        _selectedFiles = selectedFiles;
        _importStaging = importStaging;
        _isRunning = isGameRunning
            ?? (processes is null
                ? RimWorldProcess.IsRunning
                : () => ProcessProbe.IsRunning(processes, RimWorldProcess.Names));
        _platform = platform;
        _home = home;
        _xdgConfigHome = xdgConfigHome;
        _rulesOverride = rules;
        Workshop = new RimWorldWorkshop(
            SettingsStore.Root, steam, externalHandoff, _isRunning, catalog: workshopCatalog);
    }

    /// <summary>The Workshop manager over the launcher's RimWorld data root. Steam owns the
    /// content; every write this manager plans goes through the bound journal.</summary>
    public RimWorldWorkshop Workshop { get; }

    /// <summary>Settings, backups and profiles owned by the launcher.</summary>
    public RimWorldSettingsStore SettingsStore { get; }

    /// <summary>The launcher-owned RimWorld data root.</summary>
    public string DataRoot => SettingsStore.Root;

    /// <summary>The module-writable cache root used for selected-file staging and import work.</summary>
    public string CacheRoot => _cacheRoot;

    /// <summary>Compares every Workshop item Steam recorded for RimWorld with the bytes in its
    /// content directory. The walk is explicit; status never pays for it.</summary>
    public RimWorldWorkshopIntegrityView VerifyWorkshop(CancellationToken ct = default)
    {
        if (_steam is null)
        {
            throw new InvalidOperationException(
                "Steam was not found, so RimWorld Workshop content cannot be verified.");
        }
        return new RimWorldWorkshopIntegrityView(
            _steam.WorkshopIntegrity(RimWorldDiscovery.SteamAppId, ct));
    }

    /// <summary>The directory that holds <c>communityRules.json</c> and <c>userRules.json</c>.</summary>
    public string RulesDirectory => Path.Combine(SettingsStore.Root, "rules");

    /// <summary>The parsed community and user rules. A malformed file is reported through
    /// <see cref="RulesLoad"/> so status and validation can show it instead of hiding the rest.</summary>
    public RimWorldRulesLoad RulesLoad =>
        _rules ??= _rulesOverride is not null
            ? new RimWorldRulesLoad(_rulesOverride, [], [])
            : RimWorldRules.LoadDirectory(RulesDirectory);

    /// <summary>The rules the sorter uses.</summary>
    public RimWorldRules Rules => RulesLoad.Rules;

    /// <summary>Binds the platform journal every write goes through. The module binds the workspace
    /// it creates; a workspace that only reads status never needs one.</summary>
    /// <param name="journal">The journal that plans and applies the declared roots.</param>
    public void Bind(IRimWorldJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        _journal = journal;
        SettingsStore.Bind(journal);
    }

    /// <summary>The profile files under this workspace's data root, written through its journal when
    /// one is bound; listing and loading work either way.</summary>
    public RimWorldProfileStore Profiles => new(SettingsStore.Profiles, _journal);

    /// <summary>Whether a RimWorld process is currently running.</summary>
    public bool IsGameRunning => _isRunning();

    /// <summary>The launch platform this workspace resolves executables for.</summary>
    internal RimWorldPlatform Platform => _platform ?? RimWorldDiscovery.CurrentPlatform();

    /// <summary>Resolves game and configuration roots from stored settings and the environment.</summary>
    public RimWorldInstall ResolveInstall() =>
        RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            SettingsStore.Load(),
            _environmentGameDir,
            _environmentConfigDir,
            _steam,
            _home,
            _xdgConfigHome,
            _platform));

    /// <summary>The <c>Player.log</c> candidates for one install, using the home and platform this
    /// workspace was built with. A caller still checks existence before declaring a source.</summary>
    public IReadOnlyList<string> LogCandidates(RimWorldInstall install, bool previous = false) =>
        RimWorldLogs.Candidates(install, _home, Platform, previous);

    /// <summary>Reads the current status without writing anything.</summary>
    public RimWorldStatus Status()
    {
        var install = ResolveInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var rules = RulesLoad;
        foreach (var warning in rules.Warnings)
        {
            issues.Add(RimWorldDiagnostic.Warning(
                RimWorldDiagnosticCodes.UnreadableRules, warning));
        }
        var catalog = CatalogFor(install, config, issues);
        var active = catalog.Mods.Count(mod => mod.Active);
        var activeMods = catalog.Mods.Where(mod => mod.Active).ToArray();
        var sort = RimWorldSorter.Sort(
            activeMods, install.GameVersion, catalog.Duplicates, rules.Rules);
        AddLoadFolderDiagnostics(install, activeMods, issues);
        var activeIds = config is null
            ? activeMods.Select(mod => mod.PackageId).ToArray()
            : config.ActiveMods
                .Select(id => activeMods
                    .FirstOrDefault(mod => string.Equals(
                        mod.PackageId, id, StringComparison.OrdinalIgnoreCase))?.PackageId ?? id)
                .ToArray();
        var orderClean = sort.Order.SequenceEqual(activeIds, StringComparer.OrdinalIgnoreCase);
        var dlc = RimWorldDlc.Inspect(install.ContentRoot, _steam);
        issues.AddRange(dlc.Issues);
        // An unreadable ModsConfig is an error even though the catalog can fall back to official
        // content for display: nothing may claim the order is clean or recommend launching.
        var blocking = sort.HasBlockingIssues
            || issues.Any(item =>
                item.Code == RimWorldDiagnosticCodes.MissingActiveMod
                || item.Code == RimWorldDiagnosticCodes.UnreadableModsConfig);
        var needsSort = !orderClean;
        return new RimWorldStatus(
            install.Found,
            install.GameDir,
            install.ConfigDir,
            install.Version,
            install.GameVersion,
            install.Source,
            install.Detail,
            install.ModsConfigPath,
            File.Exists(install.ModsConfigPath),
            _isRunning(),
            _steam is not null,
            catalog.Mods.Count,
            active,
            catalog.Mods.Count(mod => mod.Source == RimWorldModSource.Official),
            catalog.Mods.Count(mod => mod.Source == RimWorldModSource.Local),
            catalog.Mods.Count(mod => mod.Source == RimWorldModSource.Workshop),
            catalog.Mods,
            issues,
            NextCommand(
                install,
                File.Exists(install.ModsConfigPath),
                _isRunning(),
                needsSort,
                blocking))
        {
            LoadOrderClean = orderClean && !blocking,
            SortDiagnostics = sort.Diagnostics.Concat(issues).ToArray(),
            ActiveMods = activeIds,
            RulesApplied = sort.RulesApplied,
            OutdatedWorkshopItems = Workshop.Outdated().Updates.Count,
            Dlc = dlc.Content,
        };
    }

    /// <summary>Lists active mods, or every mod with <paramref name="includeInactive"/>.</summary>
    public RimWorldModsView ListMods(bool includeInactive, string? query = null, int? limit = null)
    {
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        IEnumerable<RimWorldMod> mods = catalog.Mods;
        if (!includeInactive)
            mods = mods.Where(mod => mod.Active);
        if (!string.IsNullOrWhiteSpace(query))
        {
            mods = mods.Where(mod =>
                mod.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || mod.PackageId.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (mod.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        var filtered = mods.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var total = filtered.Length;
        if (limit is > 0)
            filtered = filtered.Take(limit.Value).ToArray();
        return new RimWorldModsView(filtered)
        {
            Total = total,
            Issues = issues,
            IncludeInactive = includeInactive,
            Query = query,
        };
    }

    /// <summary>Computes a load order without writing it.</summary>
    public RimWorldSortOutcome SortPreview()
    {
        var (install, _, sort) = ComputeSort();
        return new RimWorldSortOutcome(sort, Applied: false, install.ModsConfigPath);
    }

    /// <summary>Writes the sorted order. Blocking cycle or missing-dependency findings require
    /// <paramref name="force"/>; a running game always refuses.</summary>
    public RimWorldSortOutcome ApplySort(bool force)
    {
        var (install, catalog, sort) = ComputeSort();
        if (_isRunning())
            throw RunningMessage();
        if (sort.HasBlockingIssues && !force)
        {
            var detail = sort.CycleMembers.Count > 0
                ? $"cycle: {string.Join(", ", sort.CycleMembers)}"
                : sort.MissingDependencies.Count > 0
                    ? $"missing dependencies: {string.Join(", ", sort.MissingDependencies)}"
                    : sort.MissingReferences.Count > 0
                        ? "dangling forced references: "
                            + string.Join(", ", sort.MissingReferences)
                        : $"uninstalled active mods: {string.Join(", ", sort.MissingActiveMods)}";
            throw new InvalidOperationException(
                $"Refusing to write a load order with {detail}. Re-run with --force to write it "
                + "anyway and fix the mods later.");
        }
        var write = ConfigFile(install)
            .PlanActive(sort.Order, OfficialMods(catalog), install.GameVersion);
        Journal.Apply(write.Steps);
        return new RimWorldSortOutcome(sort, Applied: true, write.Path);
    }

    /// <summary>Writes exactly this active sequence through the same <c>ModsConfig.xml</c> plan,
    /// backup and journal the sort command uses. The caller has already decided the sequence is a
    /// complete permutation of the active set; the only refusal left here is a running game.</summary>
    public RimWorldStatus ApplyOrder(IReadOnlyList<string> packageIds)
    {
        ArgumentNullException.ThrowIfNull(packageIds);
        var install = RequireInstall();
        if (_isRunning())
            throw RunningMessage();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        var active = CanonicalIds(packageIds, catalog.Mods);
        var write = ConfigFile(install)
            .PlanActive(active, OfficialMods(catalog), install.GameVersion);
        Journal.Apply(write.Steps);
        return Status();
    }

    /// <summary>Enables or disables package ids and writes immediately. Enabling closes over every
    /// installed dependency transitively, reporting each auto-enable; disabling warns when another
    /// active mod still requires the removed package.</summary>
    public RimWorldModsView SetActive(IReadOnlyList<string> packageIds, bool enabled)
    {
        var install = RequireInstall();
        if (_isRunning())
            throw RunningMessage();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        var requested = new List<RimWorldMod>();
        foreach (var id in packageIds)
        {
            var mod = catalog.Mods.FirstOrDefault(candidate =>
                string.Equals(candidate.PackageId, id, StringComparison.OrdinalIgnoreCase));
            if (mod is null)
            {
                throw new InvalidOperationException(
                    $"No installed RimWorld mod has package id '{id}'. Run "
                    + "'rl rimworld mods list --all' to see installed ids.");
            }
            if (!requested.Any(existing =>
                string.Equals(existing.PackageId, mod.PackageId, StringComparison.OrdinalIgnoreCase)))
                requested.Add(mod);
        }

        var installed = catalog.Mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var active = (config?.ActiveMods
            ?? catalog.Mods.Where(mod => mod.Active).Select(mod => mod.PackageId))
            .ToList();
        var activeSet = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);
        var warnings = new List<RimWorldDiagnostic>();
        var autoEnabled = new List<string>();

        foreach (var mod in requested)
        {
            if (enabled)
            {
                if (activeSet.Add(mod.PackageId))
                    active.Add(mod.PackageId);
            }
            else
            {
                active.RemoveAll(id =>
                    string.Equals(id, mod.PackageId, StringComparison.OrdinalIgnoreCase));
                activeSet.Remove(mod.PackageId);
            }
        }

        if (enabled)
        {
            var queue = new Queue<string>(requested.Select(mod => mod.PackageId));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!visited.Add(id) || !installed.TryGetValue(id, out var mod))
                    continue;
                foreach (var dependency in EffectiveDependencies(mod))
                {
                    // An id that is already active satisfies the edge, even when a different
                    // alternative is also installed. Only fall back to an installed variant when
                    // none is active, otherwise enabling A could needlessly enable a second
                    // mutually exclusive variant.
                    var satisfied = dependency.AllPackageIds.FirstOrDefault(id =>
                            activeSet.Contains(id) && installed.ContainsKey(id))
                        ?? dependency.AllPackageIds.FirstOrDefault(installed.ContainsKey);
                    if (satisfied is null)
                    {
                        if (missing.Add(dependency.PackageId))
                        {
                            warnings.Add(RimWorldDiagnostic.Warning(
                                RimWorldDiagnosticCodes.MissingDependency,
                                DependencyMissingMessage(mod, dependency),
                                mod.PackageId));
                        }
                        continue;
                    }
                    var required = installed[satisfied];
                    if (!activeSet.Contains(required.PackageId))
                    {
                        activeSet.Add(required.PackageId);
                        active.Add(required.PackageId);
                        autoEnabled.Add(required.PackageId);
                        warnings.Add(RimWorldDiagnostic.Info(
                            RimWorldDiagnosticCodes.AutoEnabled,
                            $"'{required.PackageId}' was enabled because '{mod.PackageId}' requires it."));
                    }
                    // Enqueue even an already-active dependency: its own dependencies may still be
                    // inactive after a profile apply or a manual ModsConfig edit.
                    queue.Enqueue(required.PackageId);
                }
            }
        }
        else
        {
            foreach (var disabled in requested)
            {
                foreach (var dependent in catalog.Mods
                    .Where(mod => mod.Active && activeSet.Contains(mod.PackageId))
                    .Where(mod => EffectiveDependencies(mod).Any(dependency =>
                        dependency.IsSatisfiedBy(disabled.PackageId))))
                {
                    warnings.Add(RimWorldDiagnostic.Warning(
                        RimWorldDiagnosticCodes.BrokenDependency,
                        $"'{dependent.PackageId}' still requires '{disabled.PackageId}', which is "
                        + "now disabled.",
                        dependent.PackageId));
                }
            }
        }

        var write = ConfigFile(install)
            .PlanActive(active, OfficialMods(catalog), install.GameVersion);
        Journal.Apply(write.Steps);
        return ListMods(includeInactive: true) with
        {
            Warnings = warnings,
            AutoEnabled = autoEnabled,
        };
    }

    /// <summary>Reports every dependency the installed mods declare, split into missing, inactive and
    /// satisfied. A missing dependency with a declared <c>steamWorkshopUrl</c> is directly
    /// installable by the same command surface.</summary>
    public RimWorldDependencyView Dependencies(bool includeInactive = false)
    {
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        var installed = catalog.Mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var active = (config?.ActiveMods
            ?? catalog.Mods.Where(mod => mod.Active).Select(mod => mod.PackageId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = includeInactive
            ? catalog.Mods
            : catalog.Mods.Where(mod => active.Contains(mod.PackageId));
        var entries = new Dictionary<string, (RimWorldDependency Dependency, SortedSet<string> RequiredBy)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var mod in sources)
        {
            foreach (var dependency in EffectiveDependencies(mod))
            {
                var satisfied = dependency.AllPackageIds.FirstOrDefault(id =>
                        active.Contains(id) && installed.ContainsKey(id))
                    ?? dependency.AllPackageIds.FirstOrDefault(installed.ContainsKey);
                var key = satisfied is null
                    ? dependency.PackageId
                    : installed[satisfied].PackageId;
                if (!entries.TryGetValue(key, out var entry))
                {
                    entry = (dependency, new SortedSet<string>(StringComparer.OrdinalIgnoreCase));
                    entries[key] = entry;
                }
                entry.RequiredBy.Add(mod.PackageId);
                if (satisfied is not null && !string.Equals(key, dependency.PackageId, StringComparison.OrdinalIgnoreCase)
                    && entry.Dependency.WorkshopId is null && dependency.WorkshopId is not null)
                {
                    // Keep the first rich record but never lose a Workshop link an alternative
                    // declaration carried.
                    entries[key] = (dependency with { PackageId = key }, entry.RequiredBy);
                }
            }
        }

        var missing = new List<RimWorldDependencyEntry>();
        var inactive = new List<RimWorldDependencyEntry>();
        var satisfiedEntries = new List<RimWorldDependencyEntry>();
        foreach (var (key, (dependency, requiredBy)) in entries
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var found = installed.TryGetValue(key, out var mod);
            var isActive = found && active.Contains(mod!.PackageId);
            var entry = new RimWorldDependencyEntry(
                key,
                dependency.DisplayName ?? mod?.Name,
                dependency.WorkshopId ?? mod?.PublishedFileId,
                dependency.AlternativePackageIds ?? [],
                [.. requiredBy],
                found,
                isActive,
                mod?.Path);
            if (!found)
            {
                missing.Add(entry);
                issues.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.MissingDependency,
                    $"Required by {string.Join(", ", requiredBy)} but not installed"
                    + (dependency.WorkshopId is { } id
                        ? $". Install it with: rl rimworld mods install {id}"
                        : "."),
                    key));
            }
            else if (!isActive)
            {
                inactive.Add(entry);
            }
            else
            {
                satisfiedEntries.Add(entry);
            }
        }

        var downloadable = missing.Concat(inactive)
            .Where(entry => entry.WorkshopId is not null)
            .ToArray();
        return new RimWorldDependencyView(
            missing,
            inactive,
            satisfiedEntries,
            issues)
        {
            Downloadable = downloadable,
            Next = missing.Count > 0
                ? downloadable.Length > 0
                    ? "rl rimworld mods install " + string.Join(
                        ",", downloadable.Select(entry => entry.WorkshopId!.Value))
                    : "rl rimworld mods import <mod> --yes"
                : inactive.Count > 0
                    ? "rl rimworld mods enable " + string.Join(
                        ",", inactive.Select(entry => entry.PackageId))
                    : "rl rimworld mods sort",
        };
    }

    /// <summary>Lists the community and user rules, by default only for installed mods.</summary>
    public RimWorldRulesView RulesView(bool includeAll = false)
    {
        var load = RulesLoad;
        var install = ResolveInstall();
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (install.Found)
        {
            var issues = new List<RimWorldDiagnostic>();
            var config = TryReadConfig(install, issues);
            var catalog = CatalogFor(install, config, issues);
            foreach (var mod in catalog.Mods)
            {
                installed.Add(mod.PackageId);
                if (mod.Active)
                    active.Add(mod.PackageId);
            }
        }

        var rules = load.Rules.Rules
            .Where(pair => includeAll || installed.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair =>
            {
                var rule = pair.Value;
                var targets = rule.LoadAfter
                    .Concat(rule.LoadBefore)
                    .Concat(rule.IncompatibleWith)
                    .Where(active.Contains)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new RimWorldRuleSummary(
                    pair.Key,
                    rule.Comment,
                    rule.LoadAfter.Count,
                    rule.LoadBefore.Count,
                    rule.IncompatibleWith.Count,
                    rule.LoadTop,
                    rule.LoadBottom,
                    rule.IsFramework,
                    targets);
            })
            .ToArray();
        return new RimWorldRulesView(
            load.Rules.Count,
            load.Sources,
            rules,
            load.Warnings)
        {
            InstalledCount = load.Rules.Rules.Keys.Count(installed.Contains),
            ActiveCount = load.Rules.Rules.Keys.Count(active.Contains),
        };
    }

    /// <summary>Validates and copies a RimPy/RimSort rules file into the launcher's RimWorld data
    /// root. The exact bytes are journaled, so a refused validation writes nothing. A user-selected
    /// file is staged through <see cref="ISelectedFileAccess"/> first.</summary>
    public async Task<RimWorldRulesImportView> ImportRulesAsync(
        string source,
        bool user,
        bool overwrite,
        bool confirmed,
        CancellationToken ct = default)
    {
        if (!confirmed)
        {
            throw new InvalidOperationException(
                "Importing rules writes into the launcher's RimWorld data. Re-run with --yes.");
        }
        var path = Path.GetFullPath(source);
        string? staged = null;
        try
        {
            var readPath = await StageInputFileAsync(path, ct).ConfigureAwait(false);
            if (!string.Equals(readPath, path, StringComparison.Ordinal))
                staged = readPath;
            string text;
            try
            {
                text = await File.ReadAllTextAsync(readPath, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Cannot read {path}: {exception.Message}", exception);
            }
            var parsed = RimWorldRules.Parse(text);
            var name = user ? "userRules.json" : "communityRules.json";
            var target = Path.Combine(RulesDirectory, name);
            var replaced = File.Exists(target);
            if (replaced && !overwrite)
            {
                throw new InvalidOperationException(
                    $"{target} already exists. Re-run with --overwrite to replace it.");
            }
            Journal.Apply(
            [
                RimWorldSteps.Write(
                    DataRoot,
                    $"rules/{name}",
                    await File.ReadAllBytesAsync(readPath, ct).ConfigureAwait(false)),
            ]);
            _rules = null;
            return new RimWorldRulesImportView(path, target, parsed.Count, replaced);
        }
        finally
        {
            TryDeleteFile(staged);
        }
    }

    /// <summary>Persists or clears the explicit game and configuration overrides.</summary>
    public RimWorldSetupView Setup(string? gameDir, string? configDir, bool clear)
    {
        if (clear)
        {
            SettingsStore.Clear();
            var install = ResolveInstall();
            return new RimWorldSetupView(
                install.GameDir,
                install.ConfigDir,
                Cleared: true,
                SettingsStore.SettingsFile,
                "Explicit overrides were cleared; deployment settings and known paths apply again.");
        }

        var existing = SettingsStore.Load();
        if (string.IsNullOrWhiteSpace(gameDir)
            && string.IsNullOrWhiteSpace(configDir)
            && existing.IsEmpty)
        {
            throw new InvalidOperationException(
                "Nothing to save. Pass --game-dir <path>, --config-dir <path>, or --clear. "
                + "Example: rl rimworld setup --game-dir \"$HOME/GOG Games/RimWorld\"");
        }
        var nextGame = string.IsNullOrWhiteSpace(gameDir) ? existing.GameDir : Path.GetFullPath(gameDir);
        var nextConfig = string.IsNullOrWhiteSpace(configDir)
            ? existing.ConfigDir
            : Path.GetFullPath(configDir);
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            RequireWithinDeclaredRoot(
                nextGame!, _environmentGameDir, "--game-dir", "RL_RIMWORLD_DIR");
            if (!RimWorldDiscovery.LooksLikeGame(nextGame))
            {
                throw new InvalidOperationException(
                    $"{nextGame} does not look like a RimWorld install (no Data, Version.txt or game "
                    + "executable). Point --game-dir at the folder that contains Data/Core.");
            }
        }
        if (!string.IsNullOrWhiteSpace(configDir))
        {
            RequireWithinDeclaredRoot(
                nextConfig!, _environmentConfigDir, "--config-dir", "RL_RIMWORLD_CONFIG");
        }
        var settings = new RimWorldSettings(nextGame, nextConfig);
        SettingsStore.Save(settings);
        var note = string.IsNullOrWhiteSpace(gameDir)
            ? "Configuration directory saved; the game directory is unchanged."
            : RimWorldDiscovery.LooksLikeGame(nextGame)
                ? "Game directory saved."
                : "Game directory saved, but it does not look like a RimWorld install yet.";
        return new RimWorldSetupView(
            nextGame,
            nextConfig,
            Cleared: false,
            SettingsStore.SettingsFile,
            note);
    }

    /// <summary>Scans and sorts the active set and reports every finding without writing.</summary>
    public RimWorldValidationView Validate()
    {
        var (install, catalog, sort) = ComputeSort();
        var diagnostics = new List<RimWorldDiagnostic>(sort.Diagnostics);
        var loadFolderIssues = diagnostics.Count(diagnostic =>
            diagnostic.Code is RimWorldDiagnosticCodes.NoLoadFolder
                or RimWorldDiagnosticCodes.LoadFolderMissing);
        return new RimWorldValidationView(
            !diagnostics.Any(diagnostic => diagnostic.Severity == "error"),
            diagnostics,
            catalog.Mods.Count,
            catalog.Mods.Count(mod => mod.Active),
            catalog.Duplicates.Count,
            sort.MissingDependencies.Count,
            sort.CycleMembers.Count,
            sort.IncompatiblePairs.Count,
            sort.UnsupportedVersions.Count)
        {
            ModsConfigPath = install.ModsConfigPath,
            RulesApplied = sort.RulesApplied,
            LoadFolderIssues = loadFolderIssues,
        };
    }

    /// <summary>Lists saved profiles.</summary>
    public RimWorldProfilesView ListProfiles()
    {
        var store = Profiles;
        return new RimWorldProfilesView(
            store.List().Select(file => new RimWorldProfileSummary(
                file.Profile.Name,
                file.Profile.GameVersion,
                file.Profile.SavedAt,
                file.Profile.ActiveMods.Count,
                file.Path)).ToArray(),
            store.Directory);
    }

    /// <summary>Captures the current active list as a named profile.</summary>
    public RimWorldProfileView SaveProfile(string name, bool overwrite)
    {
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        // Capturing the active list from a fallback would misrepresent a file the person still
        // has; refuse instead so the broken document stays the thing that needs fixing.
        var unreadable = issues.FirstOrDefault(item =>
            item.Code == RimWorldDiagnosticCodes.UnreadableModsConfig);
        if (unreadable is not null)
            throw new InvalidOperationException(unreadable.Message);
        var catalog = CatalogFor(install, config, issues);
        var active = config?.ActiveMods
            ?? catalog.Mods.Where(mod => mod.Active).Select(mod => mod.PackageId).ToArray();
        var profile = new RimWorldProfile(
            RimWorldProfile.CurrentSchemaVersion,
            RimWorldNames.RequireProfileName(name),
            install.GameVersion,
            DateTimeOffset.UtcNow,
            CanonicalIds(active, catalog.Mods));
        var saved = Profiles.Save(profile, overwrite);
        return new RimWorldProfileView("save", saved.Profile, saved.Path);
    }

    /// <summary>Writes a profile's active list through the same guarded ModsConfig step plan.</summary>
    public RimWorldProfileView ApplyProfile(string name)
    {
        var plan = PlanApplyProfile(name);
        Journal.Apply(plan.Steps);
        return new RimWorldProfileView("apply", plan.Profile, plan.Path)
        {
            MissingMods = plan.MissingMods,
            Findings = plan.Findings,
        };
    }

    /// <summary>The steps that make <c>ModsConfig.xml</c> hold one stored profile's active list, or
    /// a refusal when the profile or the install cannot be read. Shared by the command and by the
    /// exported reconcilable so both name the same roots and targets.</summary>
    /// <param name="name">Stored profile name.</param>
    /// <remarks>The profile is preflighted before any step is planned: a game-version mismatch, a
    /// missing DLC or an unsatisfied dependency refuses the write, while a missing local mod and an
    /// installed dependency the profile leaves out are warnings that travel with a successful
    /// apply.</remarks>
    internal RimWorldProfileApplication PlanApplyProfile(string name)
    {
        var install = RequireInstall();
        if (_isRunning())
            throw RunningMessage();
        var store = Profiles;
        var stored = store.Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {store.Directory}. Run: "
                + "rl rimworld profiles list");
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = RimWorldModCatalog.Scan(
            install.ContentRoot ?? install.GameDir,
            _steam,
            config?.ActiveMods,
            install.GameVersion);
        var findings = PreflightProfile(stored.Profile, install, catalog);
        var blocking = findings
            .Where(finding => string.Equals(finding.Severity, "error", StringComparison.Ordinal))
            .ToArray();
        if (blocking.Length > 0)
        {
            throw new InvalidOperationException(
                $"Profile '{stored.Profile.Name}' cannot be applied: "
                + string.Join("; ", blocking.Select(finding =>
                    $"[{finding.Code}] {finding.Message}"))
                + " Run 'rl rimworld mods validate' to review the installed set.");
        }

        var installed = catalog.Mods
            .Select(mod => mod.PackageId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = CanonicalIds(stored.Profile.ActiveMods, catalog.Mods);
        var missing = active
            .Where(id => !installed.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var write = ConfigFile(install)
            .PlanActive(active, OfficialMods(catalog), install.GameVersion);
        return new RimWorldProfileApplication(
            stored.Profile, write.Path, missing, findings, write.Steps);
    }

    /// <summary>Preflights a profile against the local install without planning a write. The
    /// share preview uses the same findings the apply path enforces, so it cannot promise an apply
    /// the writer would refuse.</summary>
    public IReadOnlyList<RimWorldDiagnostic> CheckProfile(RimWorldProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        return PreflightProfile(profile, install, catalog);
    }

    /// <summary>Compares one stored profile with the local install before it can replace
    /// <c>ModsConfig.xml</c>. A DLC or official package that is not installed and a required
    /// dependency that is not installed are blocking; a missing local mod and an installed
    /// dependency the profile omitted are warnings.</summary>
    private static IReadOnlyList<RimWorldDiagnostic> PreflightProfile(
        RimWorldProfile profile,
        RimWorldInstall install,
        RimWorldCatalogResult catalog)
    {
        var findings = new List<RimWorldDiagnostic>();
        if (!string.IsNullOrWhiteSpace(profile.GameVersion)
            && !string.IsNullOrWhiteSpace(install.GameVersion)
            && !string.Equals(
                profile.GameVersion, install.GameVersion, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(RimWorldDiagnostic.Error(
                RimWorldDiagnosticCodes.ProfileVersionMismatch,
                $"Profile '{profile.Name}' targets RimWorld {profile.GameVersion}, but this install "
                + $"is {install.GameVersion}. Save a profile from this install or edit the profile "
                + "before applying it."));
        }

        var byId = catalog.Mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(),
                StringComparer.OrdinalIgnoreCase);
        var installed = byId.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = CanonicalIds(profile.ActiveMods, catalog.Mods);
        var activeSet = active.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = active
            .Where(id => !installed.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var id in missing)
        {
            if (id.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.ProfileMissingDlc,
                    $"Profile '{profile.Name}' enables official content '{id}', but that Core or "
                    + "DLC content is not installed under this game tree.",
                    id));
            }
            else
            {
                findings.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.ProfileMissingMod,
                    $"Profile '{profile.Name}' enables '{id}', which is not installed; RimWorld "
                    + "will report it missing until it is installed.",
                    id));
            }
        }

        foreach (var mod in active
            .Where(installed.Contains)
            .Select(id => byId[id]))
        {
            foreach (var dependency in EffectiveDependencies(mod))
            {
                if (dependency.AllPackageIds.Any(id =>
                    activeSet.Contains(id) && installed.Contains(id)))
                {
                    continue;
                }
                var installedAlternative = dependency.AllPackageIds.FirstOrDefault(installed.Contains);
                if (installedAlternative is not null)
                {
                    findings.Add(RimWorldDiagnostic.Warning(
                        RimWorldDiagnosticCodes.ProfileDependencyNotEnabled,
                        $"'{mod.PackageId}' requires '{dependency.PackageId}', which is installed but "
                        + "not enabled by this profile. Enable it to keep the load order explicit.",
                        mod.PackageId));
                }
                else
                {
                    findings.Add(RimWorldDiagnostic.Error(
                        RimWorldDiagnosticCodes.ProfileMissingDependency,
                        $"'{mod.PackageId}' requires '{dependency.PackageId}', which is not "
                        + "installed. "
                        + (dependency.WorkshopId is { } workshop
                            ? $"Install it with: rl rimworld mods install {workshop}"
                            : "Install it or edit the profile."),
                        mod.PackageId));
                }
            }
        }

        return findings;
    }

    /// <summary>Deletes a stored profile.</summary>
    public RimWorldProfileView DeleteProfile(string name)
    {
        var store = Profiles;
        var stored = store.Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {store.Directory}.");
        store.Delete(name);
        return new RimWorldProfileView("delete", stored.Profile, stored.Path);
    }

    /// <summary>Writes a copy of a stored profile to an explicit path. A <c>.xml</c> destination
    /// carries the installed official package ids so its <c>knownExpansions</c> matches the game's
    /// own document; a machine without an install exports an empty list rather than inventing one.
    /// A user-selected destination goes through <see cref="ISelectedFileAccess"/> after the bytes
    /// are rendered under the module cache.</summary>
    public async Task<RimWorldProfileView> ExportProfileAsync(
        string name,
        string destination,
        CancellationToken ct = default)
    {
        IReadOnlyList<string> expansions = [];
        var install = ResolveInstall();
        if (install.Found)
        {
            var issues = new List<RimWorldDiagnostic>();
            var config = TryReadConfig(install, issues);
            var catalog = CatalogFor(install, config, issues);
            expansions = catalog.Mods
                .Where(mod => mod.Source == RimWorldModSource.Official)
                .Select(mod => mod.PackageId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        if (_selectedFiles is null)
        {
            var exported = Profiles.Export(name, destination, expansions);
            return new RimWorldProfileView("export", exported.Profile, exported.Path);
        }
        var stored = Profiles.Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {Profiles.Directory}. Run: rl rimworld profiles list");
        var target = Path.GetFullPath(destination);
        var bytes = RimWorldProfileStore.RenderExport(stored.Profile, target, expansions);
        var source = WriteCacheExport(bytes);
        try
        {
            var exported = await _selectedFiles.ExportOutputAsync(
                    new SelectedFileExportRequest(source, target, Replace: true), ct)
                .ConfigureAwait(false);
            return new RimWorldProfileView("export", stored.Profile, exported.Path);
        }
        finally
        {
            TryDeleteFile(source);
        }
    }

    /// <summary>Imports a profile JSON file into the launcher's profile directory. A user-selected
    /// file is staged through <see cref="ISelectedFileAccess"/> first.</summary>
    public async Task<RimWorldProfileView> ImportProfileAsync(
        string path,
        string? name,
        bool overwrite,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        string? staged = null;
        try
        {
            var readPath = await StageInputFileAsync(full, ct).ConfigureAwait(false);
            if (!string.Equals(readPath, full, StringComparison.Ordinal))
                staged = readPath;
            var imported = Profiles.Import(
                readPath, name, overwrite, originalSourcePath: full);
            return new RimWorldProfileView("import", imported.Profile, imported.Path);
        }
        finally
        {
            TryDeleteFile(staged);
        }
    }

    /// <summary>Imports one mod directory or zip into the game's Mods folder. A selected zip is
    /// staged through <see cref="ISelectedFileAccess"/>; a selected directory goes through
    /// <see cref="IImportStaging"/> when the host provides it.</summary>
    public async Task<RimWorldImportResult> ImportModAsync(
        string path,
        string? name,
        bool confirmed,
        CancellationToken ct = default)
    {
        var install = RequireInstall();
        if (_isRunning())
            throw RunningMessage();
        if (!confirmed)
        {
            throw new InvalidOperationException(
                "Importing writes into the game's Mods folder. Re-run with --yes to confirm.");
        }
        var modsDirectory = install.ModsDir
            ?? throw new InvalidOperationException("The game directory has no Mods folder path.");
        var fullSource = Path.GetFullPath(path);
        var isZip = string.Equals(
            Path.GetExtension(fullSource), ".zip", StringComparison.OrdinalIgnoreCase);
        string? stagedFile = null;
        string? stagedDirectory = null;
        try
        {
            string sourcePath;
            if (Directory.Exists(fullSource))
            {
                sourcePath = await StageInputDirectoryAsync(fullSource, ct).ConfigureAwait(false);
                if (!string.Equals(sourcePath, fullSource, StringComparison.Ordinal))
                    stagedDirectory = sourcePath;
            }
            else if (isZip || File.Exists(fullSource))
            {
                sourcePath = await StageInputFileAsync(fullSource, ct).ConfigureAwait(false);
                if (!string.Equals(sourcePath, fullSource, StringComparison.Ordinal))
                    stagedFile = sourcePath;
            }
            else if (_importStaging is not null)
            {
                sourcePath = await StageInputDirectoryAsync(fullSource, ct).ConfigureAwait(false);
                stagedDirectory = sourcePath;
            }
            else
            {
                sourcePath = await StageInputFileAsync(fullSource, ct).ConfigureAwait(false);
                if (!string.Equals(sourcePath, fullSource, StringComparison.Ordinal))
                    stagedFile = sourcePath;
            }
            var workRoot = Path.Combine(_cacheRoot, "imports");
            var result = new RimWorldModImporter(modsDirectory, workRoot)
                .Import(sourcePath, name, zipArchive: isZip);
            return result with { Source = path };
        }
        finally
        {
            TryDeleteFile(stagedFile);
            TryDeleteDirectory(stagedDirectory);
        }
    }

    /// <summary>Hands a Steam-owned install to the client when no native executable is present. This
    /// is the one external handoff: the client owns the process and the platform cannot observe it.
    /// Every native launch goes through the shared workflow and the ecosystem's
    /// <see cref="RimWorldLaunch"/> instead.</summary>
    public async Task<RimWorldPlayResult> LaunchViaSteamAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var install = RequireInstall();
        var environment = _steam;
        if (!install.FromSteam || environment is null)
        {
            return new RimWorldPlayResult(
                "play",
                Preview: !allowLaunch,
                Launched: false,
                Program: null,
                arguments,
                SteamFallback: null,
                Error: "This install did not come from Steam, so the Steam client cannot launch it.");
        }
        if (!allowLaunch)
        {
            return new RimWorldPlayResult(
                "play",
                Preview: true,
                Launched: false,
                Program: null,
                arguments,
                SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
                Error: null);
        }
        if (_isRunning())
        {
            return new RimWorldPlayResult(
                "play",
                Preview: false,
                Launched: false,
                Program: null,
                arguments,
                SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
                Error: "RimWorld is already running. Close it before launching another session.");
        }
        if (_externalHandoff is null)
        {
            return new RimWorldPlayResult(
                "play",
                Preview: false,
                Launched: false,
                Program: null,
                arguments,
                SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
                Error: "The host has no external handoff service, so the Steam client cannot be started.");
        }

        ExternalHandoffRequest request;
        if (arguments.Count == 0)
        {
            request = RimWorldSteamHandoff.LaunchUri(RimWorldDiscovery.SteamAppId);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(environment.Executable))
            {
                return new RimWorldPlayResult(
                    "play",
                    Preview: false,
                    Launched: false,
                    Program: null,
                    arguments,
                    SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
                    Error: "The Steam client executable was not found, so launch arguments cannot be handed off.");
            }
            request = RimWorldSteamHandoff.LaunchExecutable(
                environment, RimWorldDiscovery.SteamAppId, arguments);
        }

        var result = await _externalHandoff.HandoffAsync(request, ct).ConfigureAwait(false);
        // A handoff is accepted when the OS started the short-lived front process; its exit code
        // is never the game's outcome.
        var accepted = result.Started;
        return new RimWorldPlayResult(
            "play",
            Preview: false,
            Launched: accepted,
            Program: "steam",
            arguments,
            SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
            Error: accepted ? null : RimWorldSteamHandoff.ErrorText(result))
        {
            Next = "rl rimworld status",
        };
    }

    /// <summary>Installs Workshop items through the Steam client and, when asked, follows every
    /// declared dependency that names its own Workshop link. The loop is depth-bounded and records
    /// each downloaded package under the same journal every other Workshop write uses.</summary>
    public async Task<RimWorldWorkshopInstall> InstallWorkshopWithDependenciesAsync(
        IReadOnlyList<ulong> ids,
        bool allowLaunch,
        bool withDependencies,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            throw new InvalidOperationException("No Workshop item was named.");
        var install = RequireInstall();
        var result = await Workshop.InstallAsync(ids, allowLaunch, ct).ConfigureAwait(false);
        var installed = result.Installed.ToList();
        var warnings = result.Warnings.ToList();
        var record = result.Record;
        var downloaded = ids.ToHashSet();

        if (withDependencies)
        {
            var requested = installed
                .Select(item => item.PackageId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var reportedMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var round = 0; round < 8; round++)
            {
                ct.ThrowIfCancellationRequested();
                var catalog = RimWorldModCatalog.Scan(
                    install.ContentRoot ?? install.GameDir,
                    _steam,
                    activePackageIds: null,
                    gameVersion: install.GameVersion);
                var known = catalog.Mods
                    .Select(mod => mod.PackageId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = new List<ulong>();
                foreach (var mod in catalog.Mods.Where(mod => requested.Contains(mod.PackageId)))
                {
                    foreach (var dependency in EffectiveDependencies(mod))
                    {
                        var satisfied = dependency.AllPackageIds.FirstOrDefault(known.Contains);
                        if (satisfied is not null)
                        {
                            requested.Add(satisfied);
                            continue;
                        }
                        if (dependency.WorkshopId is not { } workshopId)
                        {
                            if (reportedMissing.Add(dependency.PackageId))
                            {
                                warnings.Add(
                                    $"'{mod.PackageId}' needs '{dependency.PackageId}', which is not "
                                    + "installed and declares no steamWorkshopUrl.");
                            }
                            continue;
                        }
                        if (downloaded.Add(workshopId))
                            next.Add(workshopId);
                    }
                }
                if (next.Count == 0)
                    break;
                var batch = await Workshop
                    .InstallAsync([.. next.Take(200)], allowLaunch, ct)
                    .ConfigureAwait(false);
                installed.AddRange(batch.Installed);
                warnings.AddRange(batch.Warnings);
                if (batch.Record is { } updated)
                    record = updated;
                foreach (var item in batch.Installed)
                    requested.Add(item.PackageId);
                if (batch.Installed.Count == 0)
                    break;
            }
        }

        if (record is { } finalRecord)
            SaveWorkshopRecord(finalRecord);
        return result with
        {
            Installed = installed,
            Warnings = warnings,
            Record = record,
        };
    }

    /// <summary>The exact command a status page recommends.</summary>
    public static string NextCommand(
        RimWorldInstall install,
        bool modsConfigPresent,
        bool running,
        bool needsSort = false,
        bool blocking = false)
    {
        if (!install.Found)
            return "rl rimworld setup --game-dir <path>";
        if (running)
            return "Close RimWorld before changing mods; then run: rl rimworld status";
        if (!modsConfigPresent)
            return "rl rimworld mods sort --apply";
        if (blocking)
            return "rl rimworld mods validate";
        if (needsSort)
            return "rl rimworld mods sort --apply";
        return "rl rimworld play --allow-launch";
    }

    /// <summary>The typed form of <see cref="NextCommand"/>: the exact route and arguments a surface
    /// can dispatch. Null only when the next step is an advisory (the game is running) rather than a
    /// command, matching the prose that offers no fixed route in that state.</summary>
    public static RimWorldNextStep? NextStep(RimWorldStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.Found)
            return new RimWorldNextStep("rimworld setup", ["--game-dir", "<path>"]);
        if (status.GameRunning)
            return null;
        if (!status.ModsConfigPresent)
            return new RimWorldNextStep("rimworld mods sort", ["--apply"]);
        var blocking = status.SortDiagnostics.Any(diagnostic =>
            diagnostic.Severity == "error"
            && (diagnostic.Code == RimWorldDiagnosticCodes.Cycle
                || diagnostic.Code == RimWorldDiagnosticCodes.MissingDependency
                || diagnostic.Code == RimWorldDiagnosticCodes.MissingActiveMod
                || diagnostic.Code == RimWorldDiagnosticCodes.UnreadableModsConfig));
        if (blocking)
            return new RimWorldNextStep("rimworld mods validate", []);
        if (!status.LoadOrderClean)
            return new RimWorldNextStep("rimworld mods sort", ["--apply"]);
        return new RimWorldNextStep("rimworld play", ["--allow-launch"]);
    }

    private (RimWorldInstall Install, RimWorldCatalogResult Catalog, RimWorldSortResult Sort)
        ComputeSort()
    {
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var rules = RulesLoad;
        foreach (var warning in rules.Warnings)
        {
            issues.Add(RimWorldDiagnostic.Warning(
                RimWorldDiagnosticCodes.UnreadableRules, warning));
        }
        var catalog = CatalogFor(install, config, issues);
        var active = catalog.Mods.Where(mod => mod.Active).ToArray();
        var sort = RimWorldSorter.Sort(
            active, install.GameVersion, catalog.Duplicates, rules.Rules);
        AddLoadFolderDiagnostics(install, active, issues);
        var diagnostics = new List<RimWorldDiagnostic>(sort.Diagnostics);
        // CatalogFor already appended the scan findings to issues; adding catalog.Issues here again
        // printed every skipped-folder diagnostic twice.
        diagnostics.AddRange(issues);
        var missingActive = diagnostics
            .Where(item => item.Code == RimWorldDiagnosticCodes.MissingActiveMod)
            .Select(item => item.PackageId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        sort = sort with { Diagnostics = diagnostics, MissingActiveMods = missingActive };
        return (install, catalog, sort);
    }

    private RimWorldConfigSnapshot? TryReadConfig(
        RimWorldInstall install,
        List<RimWorldDiagnostic> issues)
    {
        if (!File.Exists(install.ModsConfigPath))
            return null;
        try
        {
            return ConfigFile(install).Read();
        }
        catch (InvalidOperationException exception)
        {
            issues.Add(RimWorldDiagnostic.Error(
                RimWorldDiagnosticCodes.UnreadableModsConfig,
                exception.Message,
                paths: [install.ModsConfigPath]));
            return null;
        }
    }

    /// <summary>Scans with the configured active set, or with installed official packages when the
    /// file is missing. That fallback is what RimWorld itself would create on first launch and it
    /// keeps an apply from wiping Core and the DLC when ModsConfig.xml did not exist yet.</summary>
    private RimWorldCatalogResult CatalogFor(
        RimWorldInstall install,
        RimWorldConfigSnapshot? config,
        List<RimWorldDiagnostic> issues)
    {
        var root = install.ContentRoot ?? install.GameDir;
        var catalog = RimWorldModCatalog.Scan(root, _steam, config?.ActiveMods, install.GameVersion);
        if (config is null)
        {
            var fallback = catalog.Mods
                .Where(mod => mod.Source == RimWorldModSource.Official)
                .Select(mod => mod.PackageId)
                .ToArray();
            if (fallback.Length > 0)
            {
                catalog = RimWorldModCatalog.Scan(
                    root, _steam, fallback, install.GameVersion);
            }
        }
        issues.AddRange(catalog.Issues);
        return catalog;
    }

    private RimWorldModsConfigFile ConfigFile(RimWorldInstall install) =>
        new(install.ModsConfigPath, SettingsStore.Backups, _isRunning, _journal);

    /// <summary>Persists a Workshop record through the journal and returns it unchanged, so a
    /// caller can report what it just recorded.</summary>
    public RimWorldWorkshopRecord SaveWorkshopRecord(RimWorldWorkshopRecord record)
    {
        Workshop.Save(record, Journal);
        return record;
    }

    private async Task<string> StageInputFileAsync(string fullPath, CancellationToken ct)
    {
        if (_selectedFiles is null)
            return fullPath;
        var staging = Directory.CreateDirectory(Path.Combine(_cacheRoot, "staging")).FullName;
        var staged = await _selectedFiles.StageInputAsync(
                new SelectedFileStageRequest(fullPath, staging), ct)
            .ConfigureAwait(false);
        return Path.GetFullPath(staged.Path);
    }

    private async Task<string> StageInputDirectoryAsync(string fullPath, CancellationToken ct)
    {
        if (_importStaging is null)
            return fullPath;
        var staging = Directory.CreateDirectory(Path.Combine(_cacheRoot, "staging")).FullName;
        var staged = await _importStaging.StageDirectoryAsync(
                new ImportStagingRequest(fullPath, staging), ct)
            .ConfigureAwait(false);
        return Path.GetFullPath(staged.Path);
    }

    private string WriteCacheExport(byte[] bytes)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_cacheRoot, "exports"));
        var path = Path.Combine(directory.FullName, "export-" + Guid.NewGuid().ToString("n"));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void RequireWithinDeclaredRoot(
        string path,
        string? declaredRoot,
        string parameter,
        string setting)
    {
        if (string.IsNullOrWhiteSpace(declaredRoot))
            return;
        var root = Path.GetFullPath(declaredRoot);
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, full);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(full, root, comparison)
            || (!Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
        {
            return;
        }
        throw new InvalidOperationException(
            $"{parameter} '{full}' is outside the granted {setting} root '{root}'. The sandboxed "
            + $"module can only use paths inside its declared roots; set {setting} to choose the "
            + "root and keep the path inside it.");
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private IRimWorldJournal Journal => _journal
        ?? throw new InvalidOperationException(
            "The RimWorld workspace is not bound to a journal; it cannot change anything.");

    internal RimWorldInstall RequireInstall()
    {
        var install = ResolveInstall();
        if (!install.Found)
        {
            throw new InvalidOperationException(
                "RimWorld was not found. Point the launcher at an install with: "
                + "rl rimworld setup --game-dir <path>");
        }
        return install;
    }

    private static IReadOnlyList<RimWorldMod> OfficialMods(RimWorldCatalogResult catalog) =>
        catalog.Mods
            .Where(mod => mod.Source == RimWorldModSource.Official)
            .ToArray();

    private static IReadOnlyList<string> CanonicalIds(
        IEnumerable<string> ids,
        IReadOnlyList<RimWorldMod> mods)
    {
        var byId = mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().PackageId,
                StringComparer.OrdinalIgnoreCase);
        return ids
            .Select(id => byId.TryGetValue(id, out var canonical) ? canonical : id)
            .ToArray();
    }

    /// <summary>Dependency records for a mod, using the flat id list when an older file declared no
    /// richer metadata.</summary>
    private static IEnumerable<RimWorldDependency> EffectiveDependencies(RimWorldMod mod) =>
        mod.DependencyDetails.Count > 0
            ? mod.DependencyDetails
            : mod.Dependencies.Select(RimWorldDependency.FromPackageId);

    private static string DependencyMissingMessage(RimWorldMod mod, RimWorldDependency dependency)
    {
        var name = string.IsNullOrWhiteSpace(dependency.DisplayName)
            ? string.Empty
            : $" ({dependency.DisplayName})";
        var alternatives = dependency.AlternativePackageIds is { Count: > 0 } alternativeIds
            ? " Alternatives: " + string.Join(", ", alternativeIds) + "."
            : string.Empty;
        var workshop = dependency.WorkshopId is { } id
            ? $" Install it with: rl rimworld mods install {id}"
            : string.Empty;
        return $"'{mod.PackageId}' needs '{dependency.PackageId}'{name}, which is not installed."
            + alternatives + workshop;
    }

    /// <summary>Warns when an active mod has a <c>LoadFolders.xml</c> with no entry for the running
    /// 1.5+ game version, or names a folder that is not on disk. Both mean the mod contributes less
    /// content than its author intended, not that the load order is wrong.</summary>
    private static void AddLoadFolderDiagnostics(
        RimWorldInstall install,
        IReadOnlyList<RimWorldMod> activeMods,
        List<RimWorldDiagnostic> issues)
    {
        if (string.IsNullOrWhiteSpace(install.GameVersion) || activeMods.Count == 0)
            return;
        var activeIds = activeMods.Select(mod => mod.PackageId).ToArray();
        foreach (var mod in activeMods)
        {
            if (mod.Source == RimWorldModSource.Official)
                continue;
            var folders = RimWorldLoadFolders.Read(mod.Path, install.GameVersion, activeIds);
            if (!folders.HasFile)
                continue;
            if (folders.Issue is { } issue)
            {
                issues.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.LoadFolderMissing,
                    $"'{mod.PackageId}': {issue}",
                    mod.PackageId,
                    [mod.Path]));
                continue;
            }
            if (!folders.MatchedVersion)
            {
                issues.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.NoLoadFolder,
                    $"'{mod.PackageId}' has LoadFolders.xml but no v{install.GameVersion} entry; "
                    + "the mod contributes no versioned folders under this game version.",
                    mod.PackageId,
                    [mod.Path]));
                continue;
            }
            foreach (var folder in folders.MissingFolders)
            {
                issues.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.LoadFolderMissing,
                    $"'{mod.PackageId}' lists load folder '{folder}', which does not exist.",
                    mod.PackageId,
                    [mod.Path]));
            }
        }
    }

    private static InvalidOperationException RunningMessage() =>
        new("RimWorld is running. Close the game before changing mods or configuration; RimWorld "
            + "rewrites ModsConfig.xml on exit and an edit made now can be lost.");
}

/// <summary>One profile application: the stored profile, the file it lands on, the active ids that
/// are not installed, the preflight findings, and the exact steps that write the backup and the
/// new order.</summary>
/// <param name="Profile">The profile being applied.</param>
/// <param name="Path">The absolute <c>ModsConfig.xml</c> path the plan targets.</param>
/// <param name="MissingMods">Active ids in the profile that are not installed.</param>
/// <param name="Findings">Every preflight finding; blocking findings throw before this record exists.</param>
/// <param name="Steps">The planned backup and rewrite.</param>
internal sealed record RimWorldProfileApplication(
    RimWorldProfile Profile,
    string Path,
    IReadOnlyList<string> MissingMods,
    IReadOnlyList<RimWorldDiagnostic> Findings,
    IReadOnlyList<PlannedStep> Steps);
