using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>Coordinates RimWorld discovery, mod scanning, sorting, profiles, imports and launch.
/// Every mutating path checks the running game first; every missing precondition throws a message a
/// person can act on instead of returning an empty success.</summary>
public sealed class RimWorldWorkspace
{
    private readonly string? _environmentGameDir;
    private readonly string? _environmentConfigDir;
    private readonly SteamEnvironment? _steam;
    private readonly Func<bool> _isRunning;
    private readonly RimWorldPlatform? _platform;
    private readonly string? _home;
    private readonly string? _xdgConfigHome;

    /// <summary>Creates a workspace over the launcher's durable data root.</summary>
    public RimWorldWorkspace(
        string dataRoot,
        string? environmentGameDir = null,
        string? environmentConfigDir = null,
        SteamEnvironment? steam = null,
        Func<bool>? isGameRunning = null,
        RimWorldPlatform? platform = null,
        string? home = null,
        string? xdgConfigHome = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        SettingsStore = new RimWorldSettingsStore(dataRoot);
        _environmentGameDir = environmentGameDir;
        _environmentConfigDir = environmentConfigDir;
        _steam = steam;
        _isRunning = isGameRunning ?? RimWorldProcess.IsRunning;
        _platform = platform;
        _home = home;
        _xdgConfigHome = xdgConfigHome;
    }

    /// <summary>Settings, backups and profiles owned by the launcher.</summary>
    public RimWorldSettingsStore SettingsStore { get; }

    /// <summary>The launcher-owned RimWorld data root.</summary>
    public string DataRoot => SettingsStore.Root;

    /// <summary>Whether a RimWorld process is currently running.</summary>
    public bool IsGameRunning => _isRunning();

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

    /// <summary>Reads the current status without writing anything.</summary>
    public RimWorldStatus Status()
    {
        var install = ResolveInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        var active = catalog.Mods.Count(mod => mod.Active);
        var activeMods = catalog.Mods.Where(mod => mod.Active).ToArray();
        var sort = RimWorldSorter.Sort(activeMods, install.GameVersion, catalog.Duplicates);
        var activeIds = config is null
            ? activeMods.Select(mod => mod.PackageId).ToArray()
            : config.ActiveMods
                .Select(id => activeMods
                    .FirstOrDefault(mod => string.Equals(
                        mod.PackageId, id, StringComparison.OrdinalIgnoreCase))?.PackageId ?? id)
                .ToArray();
        var orderClean = sort.Order.SequenceEqual(activeIds, StringComparer.OrdinalIgnoreCase);
        var blocking = sort.HasBlockingIssues
            || issues.Any(item => item.Code == RimWorldDiagnosticCodes.MissingActiveMod);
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
                    : $"uninstalled active mods: {string.Join(", ", sort.MissingActiveMods)}";
            throw new InvalidOperationException(
                $"Refusing to write a load order with {detail}. Re-run with --force to write it "
                + "anyway and fix the mods later.");
        }
        var file = ConfigFile(install);
        file.EnsureExists(OfficialMods(catalog), install.GameVersion);
        file.WriteActive(sort.Order);
        return new RimWorldSortOutcome(sort, Applied: true, file.Path);
    }

    /// <summary>Enables or disables comma-separated package ids and writes immediately.</summary>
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

        var active = (config?.ActiveMods
            ?? catalog.Mods.Where(mod => mod.Active).Select(mod => mod.PackageId))
            .ToList();
        foreach (var mod in requested)
        {
            if (enabled)
            {
                if (!active.Contains(mod.PackageId, StringComparer.OrdinalIgnoreCase))
                    active.Add(mod.PackageId);
            }
            else
            {
                active.RemoveAll(id =>
                    string.Equals(id, mod.PackageId, StringComparison.OrdinalIgnoreCase));
            }
        }

        var file = ConfigFile(install);
        file.EnsureExists(OfficialMods(catalog), install.GameVersion);
        file.WriteActive(active);
        return ListMods(includeInactive: true);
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
        if (!string.IsNullOrWhiteSpace(gameDir) && !RimWorldDiscovery.LooksLikeGame(nextGame))
        {
            throw new InvalidOperationException(
                $"{nextGame} does not look like a RimWorld install (no Data, Version.txt or game "
                + "executable). Point --game-dir at the folder that contains Data/Core.");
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
        };
    }

    /// <summary>Lists saved profiles.</summary>
    public RimWorldProfilesView ListProfiles()
    {
        var store = new RimWorldProfileStore(SettingsStore.Profiles);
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
        var catalog = CatalogFor(install, config, issues);
        var active = config?.ActiveMods
            ?? catalog.Mods.Where(mod => mod.Active).Select(mod => mod.PackageId).ToArray();
        var profile = new RimWorldProfile(
            RimWorldProfile.CurrentSchemaVersion,
            RimWorldNames.RequireProfileName(name),
            install.GameVersion,
            DateTimeOffset.UtcNow,
            CanonicalIds(active, catalog.Mods));
        var saved = new RimWorldProfileStore(SettingsStore.Profiles).Save(profile, overwrite);
        return new RimWorldProfileView("save", saved.Profile, saved.Path);
    }

    /// <summary>Writes a profile's active list through the same guarded ModsConfig writer.</summary>
    public RimWorldProfileView ApplyProfile(string name)
    {
        var install = RequireInstall();
        if (_isRunning())
            throw RunningMessage();
        var store = new RimWorldProfileStore(SettingsStore.Profiles);
        var stored = store.Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {store.Directory}. Run: "
                + "rl rimworld profiles list");
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = RimWorldModCatalog.Scan(install.GameDir, _steam, config?.ActiveMods);
        var installed = catalog.Mods
            .Select(mod => mod.PackageId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var active = CanonicalIds(stored.Profile.ActiveMods, catalog.Mods);
        var missing = active
            .Where(id => !installed.Contains(id))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var file = ConfigFile(install);
        file.EnsureExists(OfficialMods(catalog), install.GameVersion);
        file.WriteActive(active);
        return new RimWorldProfileView("apply", stored.Profile, file.Path)
        {
            MissingMods = missing,
        };
    }

    /// <summary>Deletes a stored profile.</summary>
    public RimWorldProfileView DeleteProfile(string name)
    {
        var store = new RimWorldProfileStore(SettingsStore.Profiles);
        var stored = store.Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {store.Directory}.");
        store.Delete(name);
        return new RimWorldProfileView("delete", stored.Profile, stored.Path);
    }

    /// <summary>Writes a copy of a stored profile to an explicit path.</summary>
    public RimWorldProfileView ExportProfile(string name, string destination)
    {
        var exported = new RimWorldProfileStore(SettingsStore.Profiles)
            .Export(name, destination);
        return new RimWorldProfileView("export", exported.Profile, exported.Path);
    }

    /// <summary>Imports a profile JSON file into the launcher's profile directory.</summary>
    public RimWorldProfileView ImportProfile(string path, string? name, bool overwrite)
    {
        var imported = new RimWorldProfileStore(SettingsStore.Profiles)
            .Import(path, name, overwrite);
        return new RimWorldProfileView("import", imported.Profile, imported.Path);
    }

    /// <summary>Imports one mod directory or zip into the game's Mods folder.</summary>
    public RimWorldImportResult ImportMod(string path, string? name, bool confirmed)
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
        return new RimWorldModImporter(modsDirectory).Import(path, name);
    }

    /// <summary>Previews or starts the game.</summary>
    public Task<RimWorldPlayResult> PlayAsync(
        bool allowLaunch,
        string? arguments,
        CancellationToken ct)
    {
        var install = RequireInstall();
        var launcher = new RimWorldLauncher(
            install.GameDir,
            install.FromSteam,
            _steam is null ? null : new SteamClient(_steam),
            _isRunning,
            platform: _platform);
        var play = launcher.PlayAsync(allowLaunch, arguments, ct);
        return play;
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

    private (RimWorldInstall Install, RimWorldCatalogResult Catalog, RimWorldSortResult Sort)
        ComputeSort()
    {
        var install = RequireInstall();
        var issues = new List<RimWorldDiagnostic>();
        var config = TryReadConfig(install, issues);
        var catalog = CatalogFor(install, config, issues);
        var active = catalog.Mods.Where(mod => mod.Active).ToArray();
        var sort = RimWorldSorter.Sort(active, install.GameVersion, catalog.Duplicates);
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
        var catalog = RimWorldModCatalog.Scan(install.GameDir, _steam, config?.ActiveMods);
        if (config is null)
        {
            var fallback = catalog.Mods
                .Where(mod => mod.Source == RimWorldModSource.Official)
                .Select(mod => mod.PackageId)
                .ToArray();
            if (fallback.Length > 0)
                catalog = RimWorldModCatalog.Scan(install.GameDir, _steam, fallback);
        }
        issues.AddRange(catalog.Issues);
        return catalog;
    }

    private RimWorldModsConfigFile ConfigFile(RimWorldInstall install) =>
        new(install.ModsConfigPath, SettingsStore.Backups, _isRunning);

    private RimWorldInstall RequireInstall()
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

    private static InvalidOperationException RunningMessage() =>
        new("RimWorld is running. Close the game before changing mods or configuration; RimWorld "
            + "rewrites ModsConfig.xml on exit and an edit made now can be lost.");
}
