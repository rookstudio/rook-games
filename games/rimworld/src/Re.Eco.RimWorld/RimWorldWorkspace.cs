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
    private readonly SteamClient? _steamClient;
    private readonly Func<bool> _isRunning;
    private readonly RimWorldPlatform? _platform;
    private readonly string? _home;
    private readonly string? _xdgConfigHome;
    private IRimWorldJournal? _journal;

    /// <summary>Creates a workspace over the launcher's durable data root.</summary>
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
        Re.Steam.SteamClient? steamClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        SettingsStore = new RimWorldSettingsStore(dataRoot);
        _environmentGameDir = environmentGameDir;
        _environmentConfigDir = environmentConfigDir;
        _steam = steam;
        _steamClient = steamClient;
        _isRunning = isGameRunning
            ?? (processes is null
                ? RimWorldProcess.IsRunning
                : () => ProcessProbe.IsRunning(processes, RimWorldProcess.Names));
        _platform = platform;
        _home = home;
        _xdgConfigHome = xdgConfigHome;
        Workshop = new RimWorldWorkshop(
            dataRoot, steam, steamClient, _isRunning);
    }

    /// <summary>The Workshop manager over the launcher's RimWorld data root. Steam owns the
    /// content; every write this manager plans goes through the bound journal.</summary>
    public RimWorldWorkshop Workshop { get; }

    /// <summary>Settings, backups and profiles owned by the launcher.</summary>
    public RimWorldSettingsStore SettingsStore { get; }

    /// <summary>The launcher-owned RimWorld data root.</summary>
    public string DataRoot => SettingsStore.Root;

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

        var write = ConfigFile(install)
            .PlanActive(active, OfficialMods(catalog), install.GameVersion);
        Journal.Apply(write.Steps);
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
        };
    }

    /// <summary>The steps that make <c>ModsConfig.xml</c> hold one stored profile's active list, or
    /// a refusal when the profile or the install cannot be read. Shared by the command and by the
    /// exported reconcilable so both name the same roots and targets.</summary>
    /// <param name="name">Stored profile name.</param>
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
        var catalog = RimWorldModCatalog.Scan(install.GameDir, _steam, config?.ActiveMods);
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
        return new RimWorldProfileApplication(stored.Profile, write.Path, missing, write.Steps);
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

    /// <summary>Writes a copy of a stored profile to an explicit path.</summary>
    public RimWorldProfileView ExportProfile(string name, string destination)
    {
        var exported = Profiles.Export(name, destination);
        return new RimWorldProfileView("export", exported.Profile, exported.Path);
    }

    /// <summary>Imports a profile JSON file into the launcher's profile directory.</summary>
    public RimWorldProfileView ImportProfile(string path, string? name, bool overwrite)
    {
        var imported = Profiles.Import(path, name, overwrite);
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

        var client = _steamClient ?? new SteamClient(environment);
        var result = await client
            .LaunchAsync(RimWorldDiscovery.SteamAppId, arguments, ct).ConfigureAwait(false);
        // A launch is a handoff: Steam's front process returns before the game runs and normally
        // has no exit code. ExitCode is not the acceptance signal.
        var accepted = result.AwaitingSteam;
        return new RimWorldPlayResult(
            "play",
            Preview: false,
            Launched: accepted,
            Program: "steam",
            arguments,
            SteamFallback: $"Steam app {RimWorldDiscovery.SteamAppId}",
            Error: accepted
                ? null
                : string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error)
        {
            Next = "rl rimworld status",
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
        new(install.ModsConfigPath, SettingsStore.Backups, _isRunning, _journal);

    /// <summary>Persists a Workshop record through the journal and returns it unchanged, so a
    /// caller can report what it just recorded.</summary>
    public RimWorldWorkshopRecord SaveWorkshopRecord(RimWorldWorkshopRecord record)
    {
        Workshop.Save(record, Journal);
        return record;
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

    private static InvalidOperationException RunningMessage() =>
        new("RimWorld is running. Close the game before changing mods or configuration; RimWorld "
            + "rewrites ModsConfig.xml on exit and an edit made now can be lost.");
}

/// <summary>One profile application: the stored profile, the file it lands on, the active ids that
/// are not installed, and the exact steps that write the backup and the new order.</summary>
/// <param name="Profile">The profile being applied.</param>
/// <param name="Path">The absolute <c>ModsConfig.xml</c> path the plan targets.</param>
/// <param name="MissingMods">Active ids in the profile that are not installed.</param>
/// <param name="Steps">The planned backup and rewrite.</param>
internal sealed record RimWorldProfileApplication(
    RimWorldProfile Profile,
    string Path,
    IReadOnlyList<string> MissingMods,
    IReadOnlyList<PlannedStep> Steps);
