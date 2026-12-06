using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>Read-only DRG discovery over Steam, the install, the active profile and the integration
/// pak. The status path never throws when Steam, the app or a profile is absent.</summary>
public sealed class DrgGame(
    DrgLayout layout,
    SteamEnvironment? environment,
    SteamDiscoveryReport? discovery,
    DrgProfiles profiles,
    DrgIntegrator integrator,
    Func<bool>? isGameRunning = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;

    /// <summary>The launcher and game layout this status reads.</summary>
    public DrgLayout Layout { get; } = layout;

    /// <summary>The discovered Steam environment, or null when Steam is absent.</summary>
    public SteamEnvironment? Environment { get; } = environment;

    /// <summary>What Steam discovery searched, including when no root was found.</summary>
    public SteamDiscoveryReport? Discovery { get; } = discovery;

    /// <summary>Reads only local Steam manifests, profile documents and pak markers.</summary>
    public Task<DrgStatus> StatusAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var app = AppState();
        var activeName = profiles.ActiveName ?? DrgProfiles.DefaultName;
        var document = profiles.TryRead(activeName);
        var summary = profiles.List().FirstOrDefault(profile => string.Equals(
            profile.Name, activeName, StringComparison.Ordinal));
        var integration = integrator.Inspect(activeName);
        var launch = Environment?.Root is { Length: > 0 } root
            ? SteamLaunchConfigurationProbe.Inspect(root, DrgSteam.AppId, Environment.Libraries)
            : null;
        var running = _isGameRunning();
        var enabled = document?.Mods.Count(mod => mod.Enabled) ?? 0;
        var audit = document is null ? null : DrgAudit.Analyze(Layout, document);
        var warnings = new List<string>();
        if (document is null && File.Exists(Layout.ProfileFile(activeName)))
        {
            warnings.Add(
                $"Profile '{activeName}' cannot be read; repair or remove its document, then run: "
                + "rl drg status");
        }
        if (audit is { ErrorCount: > 0 })
        {
            warnings.Add(
                $"The active profile has {audit.ErrorCount} error(s); run: rl drg mods lint");
        }
        else if (audit is { WarningCount: > 0 })
        {
            warnings.Add(
                $"The active profile has {audit.WarningCount} warning(s); run: rl drg mods lint");
        }
        var hookPath = Layout.MintHook;
        var hookPresent = hookPath is { } && File.Exists(hookPath);
        var hookBundled = hookPresent && DrgMintHook.IsBundled(hookPath!);
        if (hookPresent && !hookBundled)
        {
            warnings.Add("A foreign Mint hook is present in the game's Win64 folder.");
        }
        if (integration.Installed && !hookPresent)
        {
            warnings.Add(
                "The integration pak is installed without its Mint hook; run: "
                + "rl drg mods apply --allow-write");
        }
        if (integration.Installed && launch is not null
            && !(launch.LaunchOptions ?? string.Empty)
                .Contains("-disablemodding", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                "Steam's own launch options do not include -disablemodding; launching DRG "
                + "directly from Steam opens the built-in modding UI. Launch through: "
                + "rl drg play --allow-launch");
        }
        if (Layout.LocalModsDirectory is { } local && Directory.Exists(local)
            && Directory.EnumerateFileSystemEntries(local).Any())
        {
            warnings.Add(
                "FSD/Mods contains local test mods. They are ignored while the integration "
                + "disables the built-in mod manager.");
        }
        if (integration.Kind == DrgIntegrationKind.Foreign)
            warnings.Add(integration.Detail ?? "The installed pak is not managed by Rook.");
        else if (integration.Kind == DrgIntegrationKind.Stale)
            warnings.Add(
                "The installed pak is stale for the active profile, mod set, or game build; "
                + "run: rl drg mods apply --allow-write");
        else if (integration.Kind == DrgIntegrationKind.Invalid)
            warnings.Add(integration.Detail ?? "The installed pak cannot be inspected.");
        var next = Next(app, summary, enabled, integration, running, hookPresent, audit);
        return Task.FromResult(new DrgStatus(
            Environment is not null,
            Environment?.Root,
            Environment?.ClientState ?? SteamClientState.NotRunning("Steam was not found."),
            Environment?.Session ?? SteamSessionState.Unknown("Steam was not found."),
            Environment?.Ownership ?? SteamOwnershipState.Unknown,
            Discovery,
            app,
            summary,
            enabled,
            running,
            integration,
            hookPresent,
            hookBundled,
            next,
            warnings,
            audit,
            launch));
    }

    /// <summary>The Steam app's install and the required main pak.</summary>
    public DrgAppState AppState()
    {
        var app = Environment?.FindApp(DrgSteam.AppId);
        var install = string.IsNullOrWhiteSpace(app?.InstallDirectory)
            ? Layout.GameDirectory
            : app.InstallDirectory;
        var mainPak = string.IsNullOrWhiteSpace(install)
            ? Layout.MainPak
            : Path.Combine(install, DrgSteam.MainPak);
        var executable = string.IsNullOrWhiteSpace(install)
            ? Layout.Executable
            : Path.Combine(install, DrgSteam.Executable);
        var installed = app is { FullyInstalled: true }
            && !string.IsNullOrWhiteSpace(install)
            && Directory.Exists(install);
        return new DrgAppState(
            installed,
            install,
            executable,
            mainPak,
            mainPak is not null && File.Exists(mainPak),
            installed ? (OperatingSystem.IsWindows() ? "windows" : "proton") : "unknown",
            app?.InstallState ?? (Environment is null
                ? SteamInstallState.Unavailable
                : SteamInstallState.NotInstalled),
            app?.BuildId,
            app?.LastUpdated,
            app?.StateFlags ?? 0);
    }

    /// <summary>Whether a DRG client is visible to this account.</summary>
    public bool IsRunning() => _isGameRunning();

    private static string Next(
        DrgAppState app,
        DrgProfileSummary? profile,
        int enabled,
        DrgIntegrationState integration,
        bool running,
        bool hookPresent,
        DrgAuditReport? audit)
    {
        if (running)
            return "Close Deep Rock Galactic before changing mods or launching another session.";
        if (!app.Installed)
            return "Install Deep Rock Galactic in Steam, then run: rl drg status";
        if (!app.MainPakPresent)
            return "The main pak is missing; verify the Steam files, then run: rl drg status";
        if (integration.Kind == DrgIntegrationKind.Foreign)
            return "Remove the other integration (or use --force), then apply the Rook profile.";
        if (integration.Kind == DrgIntegrationKind.Invalid)
            return "Run: rl drg mods apply --allow-write --force";
        if (integration.Installed && !hookPresent)
            return "The integration pak is installed without its Mint hook; run: "
                + "rl drg mods apply --allow-write";
        if (enabled == 0 && integration.Kind == DrgIntegrationKind.None)
            return "rl drg mods add <path-or-url>, then: rl drg mods apply --allow-write";
        if (audit is { ErrorCount: > 0 })
            return "rl drg mods lint";
        if (enabled == 0 && integration.Installed)
            return "rl drg mods uninstall --yes";
        if (integration.Kind is DrgIntegrationKind.None or DrgIntegrationKind.Stale)
            return "rl drg mods apply --allow-write";
        if (profile is null)
            return "rl drg profiles use default --yes";
        return "rl drg play --allow-launch";
    }
}
