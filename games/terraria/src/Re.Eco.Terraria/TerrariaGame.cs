using System.Runtime.InteropServices;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>The Steam-only game boundary. There is deliberately no fallback executable: Terraria
/// and tModLoader must be installed and started through the Steam client so Workshop content,
/// updates and the client's own session remain authoritative.</summary>
public sealed class TerrariaGame(
    TerrariaLayout layout,
    SteamEnvironment? environment,
    IExternalHandoff? handoff,
    TerrariaMods mods,
    SteamDiscoveryReport? discovery = null,
    Func<bool>? isGameRunning = null,
    IProcessQuery? processes = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning
        ?? (() => TerrariaProcess.IsRunning(processes));
    /// <summary>The save/mod layout this game reads.</summary>
    public TerrariaLayout Layout { get; } = layout;

    /// <summary>The Steam installation, or null when Steam is absent.</summary>
    public SteamEnvironment? Environment { get; } = environment;

    /// <summary>What discovery searched, including when no Steam root exists.</summary>
    public SteamDiscoveryReport? Discovery { get; } = discovery;

    /// <summary>First-launch runtime/log evidence for tModLoader. Pending does not mean the Steam
    /// install is broken: the first Play may download tModLoader's private runtime.</summary>
    public TerrariaBootstrapState Bootstrap => InspectBootstrap(App(TerrariaEdition.TModLoader));

    /// <summary>The installed tModLoader build (for example <c>2026.1.3.3</c>), or null when the
    /// app/files are absent or carry no tModLoader build identifier. This is local evidence used
    /// only to annotate catalog compatibility; it is never the Terraria assembly version.</summary>
    public string? InstalledTModLoaderVersion =>
        TerrariaInstallProbe.InstalledBuild(App(TerrariaEdition.TModLoader).InstallDirectory);

    /// <summary>Reads only local Steam manifests and mod files; no network and no writes.</summary>
    public async Task<TerrariaStatus> StatusAsync(CancellationToken ct)
    {
        var modView = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        return new TerrariaStatus(
            Environment is not null,
            Environment?.Root,
            TerrariaProcess.ClientState(Environment?.Root, processes),
            Environment?.Session ?? SteamSessionState.Unknown("Steam is not installed."),
            Environment?.Ownership ?? SteamOwnershipState.Unknown,
            App(TerrariaEdition.Vanilla),
            App(TerrariaEdition.TModLoader),
            Layout,
            modView.Mods)
        {
            Discovery = Discovery,
            ManifestIssues = Environment?.ManifestIssues ?? [],
            ModIssues = modView.Issues,
            WorkshopIssues = WorkshopIssues(),
            Bootstrap = Bootstrap,
            Target = Target(Bootstrap, App(TerrariaEdition.TModLoader)),
        };
    }

    private IReadOnlyList<TerrariaWorkshopIssue> WorkshopIssues()
    {
        if (Environment is null)
            return [];
        var state = Environment.WorkshopState(TerrariaSteam.TModLoaderAppId);
        var issues = new List<TerrariaWorkshopIssue>();
        foreach (var item in state.Items)
        {
            if (Environment.WorkshopItem(TerrariaSteam.TModLoaderAppId, item.ItemId) is null)
            {
                issues.Add(new TerrariaWorkshopIssue(
                    TerrariaSteam.TModLoaderAppId,
                    item.ItemId,
                    null,
                    "Steam records this Workshop item but its content directory is missing."));
            }
        }
        return issues;
    }

    /// <summary>Opens Steam's direct-install deep link. For tModLoader it also requests vanilla
    /// Terraria, because tModLoader is an add-on app that needs the base game files.</summary>
    public async Task<TerrariaActionResult> InstallAsync(
        TerrariaEdition edition,
        bool allowLaunch,
        CancellationToken ct)
    {
        var app = App(edition);
        if (app.Installed && (edition == TerrariaEdition.Vanilla || App(TerrariaEdition.Vanilla).Installed))
        {
            return new TerrariaActionResult(
                true, false, edition, "install", null, null, null);
        }
        if (Environment is null || handoff is null)
        {
            return TerrariaActionResult.Refuse(
                edition, "install",
                "Steam was not found. This game is supported only through Steam.");
        }
        if (!allowLaunch)
        {
            return TerrariaActionResult.Describe(
                edition, "install", InstallCommand(edition));
        }

        var results = new List<SteamCommandResult>();
        if (!App(TerrariaEdition.Vanilla).Installed)
            results.Add(await InstallAppAsync(TerrariaSteam.VanillaAppId, ct).ConfigureAwait(false));
        if (edition == TerrariaEdition.TModLoader && !app.Installed)
            results.Add(await InstallAppAsync(TerrariaSteam.TModLoaderAppId, ct).ConfigureAwait(false));

        var failed = results.FirstOrDefault(result => !result.AwaitingSteam);
        if (failed is not null)
        {
            return new TerrariaActionResult(
                false, false, edition, "install", InstallCommand(edition),
                string.IsNullOrWhiteSpace(failed.Error) ? failed.Output : failed.Error,
                failed);
        }
        return new TerrariaActionResult(
            results.Count > 0 && results.All(result => result.AwaitingSteam),
            false, edition, "install", null, null,
            results.Count == 0 ? null : results[^1]);
    }

    /// <summary>Asks Steam to start the selected app. Steam owns the game process; this returns as
    /// soon as the client accepts the request.</summary>
    public async Task<TerrariaActionResult> LaunchAsync(
        TerrariaEdition edition,
        bool allowLaunch,
        IReadOnlyList<string>? arguments,
        CancellationToken ct)
    {
        // A missing Steam client is the first truth: without it no manifest could be read, so
        // "the app is not installed" would misdescribe why nothing can be launched.
        if (Environment is null || handoff is null)
        {
            return TerrariaActionResult.Refuse(
                edition, "play",
                "Steam was not found. This game is supported only through Steam.");
        }
        var app = App(edition);
        if (!app.Installed
            || (edition == TerrariaEdition.TModLoader
                && !App(TerrariaEdition.Vanilla).Installed))
        {
            return TerrariaActionResult.Refuse(
                edition, "play",
                edition == TerrariaEdition.TModLoader
                    && !App(TerrariaEdition.Vanilla).Installed
                        ? "tModLoader needs the vanilla Terraria app files; Steam has not installed "
                            + "Terraria."
                        : $"{TerrariaSteam.DisplayName(edition)} is not installed in Steam.",
                InstallCommand(TerrariaEdition.TModLoader));
        }
        if (!allowLaunch)
        {
            return TerrariaActionResult.Describe(
                edition, "play", PlayCommand(edition));
        }
        if (edition == TerrariaEdition.TModLoader && _isGameRunning())
        {
            return TerrariaActionResult.Refuse(
                edition, "play",
                "tModLoader is already running. Close it before launching another session.");
        }

        var request = TerrariaSteamHandoff.Launch(
            Environment, TerrariaSteam.AppId(edition), arguments);
        if (string.IsNullOrWhiteSpace(request.Target))
        {
            return new TerrariaActionResult(
                false, false, edition, "play", null,
                "The Steam client executable is unavailable.",
                new SteamCommandResult(
                    false, null, string.Empty, "The Steam client executable is unavailable."))
            {
                LaunchOutcome = TerrariaLaunchOutcome.Refused,
            };
        }
        var raw = await handoff.HandoffAsync(request, ct).ConfigureAwait(false);
        var result = TerrariaSteamHandoff.ToSteamCommandResult(raw);
        var accepted = result.AwaitingSteam;
        return new TerrariaActionResult(
            accepted,
            false,
            edition,
            "play",
            null,
            accepted
                ? null
                : string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error,
            result)
        {
            LaunchOutcome = accepted
                ? TerrariaLaunchOutcome.ExternalHandoff
                : TerrariaLaunchOutcome.Refused,
        };
    }

    private async Task<SteamCommandResult> InstallAppAsync(
        uint appId,
        CancellationToken ct)
    {
        var raw = await handoff!.HandoffAsync(TerrariaSteamHandoff.Install(appId), ct)
            .ConfigureAwait(false);
        return TerrariaSteamHandoff.ToSteamCommandResult(raw);
    }

    /// <summary>The exact install request for an edition.</summary>
    public static string InstallCommand(TerrariaEdition edition) =>
        $"rl terraria install --edition {Token(edition)} --allow-launch";

    /// <summary>The exact Play request for an edition.</summary>
    public static string PlayCommand(TerrariaEdition edition) =>
        $"rl terraria play --edition {Token(edition)} --allow-launch";

    /// <summary>The CLI token for an edition, matching Respect's lowercase enum names.</summary>
    public static string Token(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? "vanilla" : "tmodloader";

    private static TerrariaTarget Target(
        TerrariaBootstrapState bootstrap,
        TerrariaApp app)
    {
        var runtime = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "windows-x64"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                ? "linux-x64"
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                    ? "macos"
                    : RuntimeInformation.RuntimeIdentifier;
        var supported = runtime is "windows-x64" or "linux-x64";
        var integration = runtime switch
        {
            "linux-x64" => "native Steam client; Steam Linux Runtime",
            "windows-x64" => "native Steam client; Windows service",
            _ => "unsupported host target",
        };
        var hint = !app.Installed
            ? "Install tModLoader before Workshop content can be read."
            : bootstrap.Pending
                ? "Steam Workshop content appears only after tModLoader's first launch completes; "
                    + "run Play once, then refresh."
                : "Workshop content is readable under steamapps/workshop/content/1281930.";
        return new TerrariaTarget(runtime, integration, supported, hint);
    }

    private static TerrariaBootstrapState InspectBootstrap(TerrariaApp app)
    {
        if (!app.Installed || string.IsNullOrWhiteSpace(app.InstallDirectory))
            return TerrariaBootstrapState.Unknown("tModLoader is not installed.");

        var install = app.InstallDirectory;
        var runtime = Path.Combine(install, "dotnet");
        if (!Directory.Exists(runtime))
        {
            return new TerrariaBootstrapState(
                true,
                true,
                "tModLoader is installed but its first launch will download the private .NET "
                + $"runtime under {runtime}.");
        }

        var logs = Path.Combine(install, "tModLoader-Logs");
        if (!Directory.Exists(logs)
            || !Directory.EnumerateFiles(logs, "*.log", SearchOption.TopDirectoryOnly).Any())
        {
            return new TerrariaBootstrapState(
                true,
                true,
                "tModLoader has no launch log yet; the first Play will finish its bootstrap.");
        }

        return new TerrariaBootstrapState(
            true,
            false,
            "tModLoader bootstrap runtime and launch log are present.");
    }

    private TerrariaApp App(TerrariaEdition edition)
    {
        var id = TerrariaSteam.AppId(edition);
        var app = Environment?.FindApp(id);
        var installed = app?.FullyInstalled == true;
        return new TerrariaApp(
            edition,
            id,
            TerrariaSteam.DisplayName(edition),
            installed,
            app?.InstallDirectory,
            app?.BuildId,
            app?.LastUpdated,
            app?.InstallState
                ?? (Environment is null
                    ? SteamInstallState.Unavailable
                    : SteamInstallState.NotInstalled),
            app?.StateFlags ?? 0)
        {
            DlcAppIds = app?.DlcAppIds ?? [],
        };
    }
}
