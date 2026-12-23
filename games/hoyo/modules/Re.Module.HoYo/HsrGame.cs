using Re.Eco.HoYo;

namespace Re.Module.HoYo;

/// <summary>Every Honkai: Star Rail fact that differs from another HoYo title. The shared ecosystem
/// reads this record and nothing else.</summary>
public static class HsrGame
{
    /// <summary>The single Honkai: Star Rail descriptor. It has no Steam app id: no Steam edition
    /// could be verified, so the shared Steam path stays inactive instead of guessing one.</summary>
    public static readonly HoYoGameDescriptor Descriptor = new()
    {
        EcosystemId = "eco:hsr",
        ModuleId = "hsr",
        DisplayName = "Honkai: Star Rail",
        BranchBiz = "hkrpg_global",
        BranchGameId = "4ziysqXOQ8",
        LauncherId = "VYTpXlbWo8",
        ExecutableName = "StarRail.exe",
        DataDirectoryName = "StarRail_Data",
        ConfigFileName = "config.ini",
        AppInfoFileName = null,
        MinimumExecutableBytes = 64 * 1024,
        DefaultInstallPaths = ["HoYoPlay/games/Star Rail Games"],
        ScreenshotDirectoryName = "StarRail_Data/ScreenShots",
        LogDirectorySegments = ["AppData", "LocalLow", "COGNOSPHERE", "Star Rail"],
        LogFileNames = ["Player.log", "output_log.txt"],
        CrashDirectorySegments = ["AppData", "Local", "Temp", "COGNOSPHERE", "Star Rail"],
        SteamAppId = null,
        SettingsNamespace = "hsr",
        GameDirectoryVariable = "RL_HSR_DIR",
        UserDataSegments = ["Low", "COGNOSPHERE", "Star Rail"],
    };
}
