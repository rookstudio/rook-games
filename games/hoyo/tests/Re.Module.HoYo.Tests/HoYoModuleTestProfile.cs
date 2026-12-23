using Re.Eco.HoYo;
using Re.Module.Sdk;

namespace Re.Module.HoYo.Tests;

/// <summary>Pins every fact the shared HoYo module suites assert for one game.</summary>
public sealed class HoYoModuleTestProfile
{
    public const string SharedModuleId = "hoyo";

    public static readonly string[] AllRoots = ["genshin", "honkai", "hsr", "zzz"];

    public static readonly string[] AllEcosystems =
        ["eco:genshin", "eco:honkai", "eco:hsr", "eco:zzz"];

    public static readonly string[] ManifestSettings =
    [
        "RL_GENSHIN_DIR",
        "RL_HONKAI_DIR",
        "RL_HSR_DIR",
        "RL_ZZZ_DIR",
        "RL_HOYOPLAY_DIR",
    ];

    public string ModuleId { get; init; } = "";

    public string ModulePackageId { get; init; } = SharedModuleId;

    public Type ModuleType { get; init; } = null!;

    public Func<ILauncherModule> CreateModule { get; init; } = null!;

    public HoYoGameDescriptor Descriptor { get; init; } = null!;

    public string EcosystemId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string BranchBiz { get; init; } = "";

    public string BranchGameId { get; init; } = "";

    public string LauncherId { get; init; } = "";

    public string Region { get; init; } = "";

    public string ExecutableName { get; init; } = "";

    public string DataDirectoryName { get; init; } = "";

    public string ConfigFileName { get; init; } = "config.ini";

    public string GameDirectoryVariable { get; init; } = "";

    public string ScreenshotDirectoryName { get; init; } = "";

    public string[] LogDirectorySegments { get; init; } = [];

    public string[] LogFileNames { get; init; } = [];

    public string LogFileNamesReason { get; init; } = "";

    public string? CrashFilePrefix { get; init; }

    public string[] DefaultInstallPath { get; init; } = [];

    public string[]? UserDataSegments { get; init; }

    public string UserDataReason { get; init; } = "";

    public string? AppInfoFileName { get; init; }

    public string AppInfoContent { get; init; } = "";

    public string? SteamAppId { get; init; }

    public bool HasSteam => SteamAppId is not null;

    public string FixtureGameRoot { get; init; } = "";

    public string DefaultVersion { get; init; } = "";

    public string FixtureConfigTemplate { get; init; } = "";

    public string SetupAlternateVersion { get; init; } = "";

    public string GuestAlternateVersion { get; init; } = "";

    public string LatestVersion { get; init; } = "";

    public int GroupRank { get; init; }

    public string GuestGameFolder { get; init; } = "";

    public string BranchPackageId { get; init; } = "";

    public bool AssertsPinnedUpdateFacts { get; init; } = true;

    public bool AssertsGameUpdateRequiresCurrentVersion { get; init; } = true;

    public string SupervisesProcessReason { get; init; } = "";

    public string ExternalIdentityNullReason { get; init; } = "";
}
