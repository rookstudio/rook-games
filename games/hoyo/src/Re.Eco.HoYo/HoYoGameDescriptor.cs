using Re.GameKit;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>Everything the shared HoYo ecosystem needs to know about one game. A fact that differs
/// between Honkai Impact 3rd, Honkai: Star Rail or a future title belongs here and nowhere else: the
/// INI reader, HYP client, discovery, update, verify, launcher finder and command operations are
/// described entirely in terms of this record. An empty member means the fact is unknown or does
/// not exist for that game, never that the shared code may guess it.</summary>
public sealed record HoYoGameDescriptor
{
    /// <summary>Stable ecosystem id shared by status, update and verify, such as <c>eco:honkai</c>.</summary>
    public required string EcosystemId { get; init; }

    /// <summary>Module id and command root, such as <c>honkai</c>; it names the plugin and the
    /// <c>rl &lt;root&gt;</c> surface.</summary>
    public required string ModuleId { get; init; }

    /// <summary>Display name every surface shows.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The HYP business id the supported branch must carry, such as <c>bh3_global</c>.</summary>
    public required string BranchBiz { get; init; }

    /// <summary>The HYP branch <c>game.id</c> of the supported global client.</summary>
    public required string BranchGameId { get; init; }

    /// <summary>The public HoYoPlay launcher id used by the branch and config endpoints.</summary>
    public string LauncherId { get; init; } = "VYTpXlbWo8";

    /// <summary>The region token this descriptor speaks to, such as <c>global</c> or <c>cn</c>. It is
    /// display evidence; <see cref="BranchBiz"/> and <see cref="HypApiBase"/> carry the routing.</summary>
    public string Region { get; init; } = "global";

    /// <summary>The HYP API base for this region. The default is the global endpoint; a CN descriptor
    /// overrides the host instead of adding a branch in the client.</summary>
    public string HypApiBase { get; init; } =
        "https://sg-hyp-api.hoyoverse.com/hyp/hyp-connect/api";

    /// <summary>The game executable relative to the install root.</summary>
    public required string ExecutableName { get; init; }

    /// <summary>The Unity data folder relative to the install root.</summary>
    public required string DataDirectoryName { get; init; }

    /// <summary>The local version document relative to the install root.</summary>
    public string ConfigFileName { get; init; } = "config.ini";

    /// <summary>The vendor document inside the data folder, or null when that file is not a verified
    /// part of this game's layout. HSR declares null: nobody may invent an <c>app.info</c> check.</summary>
    public string? AppInfoFileName { get; init; }

    /// <summary>The largest executable that is still a stub; a real client must be larger. The
    /// descriptor uses an exclusive floor so an exactly-at-the-boundary file stays suspicious.</summary>
    public long MinimumExecutableBytes { get; init; } = 64 * 1024;

    /// <summary>Install roots relative to a program-files folder, in probe order, using <c>/</c> as
    /// the separator. The first existing tree that looks like the game wins; nothing is invented.</summary>
    public IReadOnlyList<string> DefaultInstallPaths { get; init; } = [];

    /// <summary>The Steam application id, or null when the game is not distributed on Steam. A null
    /// value disables the Steam registry, hand-off and not-owned paths for that game.</summary>
    public string? SteamAppId { get; init; }

    /// <summary>The namespace of this game's journaled settings entities.</summary>
    public required string SettingsNamespace { get; init; }

    /// <summary>The environment variable that overrides discovery with an explicit root.</summary>
    public required string GameDirectoryVariable { get; init; }

    /// <summary>User-data path segments under the per-user local application data folder. Empty when
    /// the folder is unknown or not applicable.</summary>
    public IReadOnlyList<string> UserDataSegments { get; init; } = [];

    /// <summary>The screenshot folder relative to the install root, or null when no verified folder
    /// exists. HYP publishes it as <c>game_screenshot_dir</c>.</summary>
    public string? ScreenshotDirectoryName { get; init; }

    /// <summary>Log-folder path segments under the user profile (<c>%USERPROFILE%</c>), taken from
    /// HYP <c>game_log_gen_dir</c>. Empty when the game declares no log folder.</summary>
    public IReadOnlyList<string> LogDirectorySegments { get; init; } = [];

    /// <summary>Known log file names inside the log folder, most current first. The first is the
    /// session log; later ones are auxiliary game logs. Empty means the game does not publish a
    /// fixed name, so the newest existing <c>.log</c>/<c>.txt</c> file is the session log.</summary>
    public IReadOnlyList<string> LogFileNames { get; init; } = [];

    /// <summary>Known log file names at the install root, such as a driver error log. Empty when the
    /// game publishes none.</summary>
    public IReadOnlyList<string> InstallLogFileNames { get; init; } = [];

    /// <summary>Crash-folder path segments under the user profile, taken from HYP
    /// <c>game_crash_file_gen_dir</c>. Empty when the game declares no crash folder.</summary>
    public IReadOnlyList<string> CrashDirectorySegments { get; init; } = [];

    /// <summary>The crash-file or dump-folder prefix the game writes in its crash folder, or null
    /// when the folder holds ordinary crash files.</summary>
    public string? CrashFilePrefix { get; init; }

    /// <summary>The one instance token this single-install family publishes everywhere; it is the
    /// platform's shared <c>install</c> token, never a per-game invention.</summary>
    public string InstanceId => ContentInstanceIds.Single;

    /// <summary>The plugin id this descriptor's product surface registers under.</summary>
    public string PluginId => $"re.product.{ModuleId}";

    /// <summary>The command that hands an update to the official launcher.</summary>
    public string UpdateCommand => $"rl {ModuleId} update open --allow-launch";

    /// <summary>The command that names how to persist an explicit install root.</summary>
    public string SetupCommand => $"rl {ModuleId} setup --game-dir <install-root>";

    /// <summary>The command that runs the mandatory gate and launches.</summary>
    public string PlayCommand => $"rl {ModuleId} play --allow-launch";

    /// <summary>The platform command that verifies this game's install.</summary>
    public string VerifyCommand => $"rl game verify --game {EcosystemId}";

    /// <summary>The public endpoint that lists this launcher's game branches.</summary>
    public string GameBranchesUrl =>
        $"{HypApiBase}/getGameBranches?launcher_id={LauncherId}&language=en-us";

    /// <summary>The public endpoint that lists this launcher's game configurations.</summary>
    public string GameConfigsUrl =>
        $"{HypApiBase}/getGameConfigs?launcher_id={LauncherId}&language=en-us";

    /// <summary>The Steam uninstall registry key, when the game has a Steam app id.</summary>
    public string? SteamRegistryKey => SteamAppId is null
        ? null
        : $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App {SteamAppId}";

    /// <summary>The Steam hand-off URL, when the game has a Steam app id.</summary>
    public string? SteamRunUrl => SteamAppId is null ? null : $"steam://rungameid/{SteamAppId}";

    /// <summary>The declarative install layout a probe checks for this game.</summary>
    public InstallProbeLayout ProbeLayout => new(
        ExecutableName,
        MinimumExecutableBytes + 1,
        Directories: [DataDirectoryName],
        Files: [ConfigFileName]);

    /// <summary>The user-data folder the game creates on its first run, or null when the segments
    /// are unknown.</summary>
    public string? UserDataRoot(string? localAppData) =>
        string.IsNullOrWhiteSpace(localAppData) || UserDataSegments.Count == 0
            ? null
            : Path.Combine([localAppData, .. UserDataSegments]);

    /// <summary>Every documented default root under one program-files folder.</summary>
    public IEnumerable<string> DefaultRoots(string? programFiles) =>
        string.IsNullOrWhiteSpace(programFiles)
            ? []
            : DefaultInstallPaths.Select(relative => HoYoPaths.Under(programFiles, relative));

    /// <summary>Refuses an incomplete descriptor instead of silently probing an empty layout.</summary>
    /// <exception cref="InvalidOperationException">A required fact is empty.</exception>
    public void Validate()
    {
        foreach (var (name, value) in new[]
                 {
                     (nameof(EcosystemId), EcosystemId),
                     (nameof(ModuleId), ModuleId),
                     (nameof(DisplayName), DisplayName),
                     (nameof(BranchBiz), BranchBiz),
                     (nameof(BranchGameId), BranchGameId),
                     (nameof(LauncherId), LauncherId),
                     (nameof(HypApiBase), HypApiBase),
                     (nameof(ExecutableName), ExecutableName),
                     (nameof(DataDirectoryName), DataDirectoryName),
                     (nameof(ConfigFileName), ConfigFileName),
                     (nameof(SettingsNamespace), SettingsNamespace),
                     (nameof(GameDirectoryVariable), GameDirectoryVariable),
                 })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException(
                    $"The HoYo descriptor member '{name}' must not be empty.");
            }
        }
    }
}
