using Re.Eco.HoYo;

namespace Re.Module.Genshin;

/// <summary>Every Genshin Impact fact that differs from another HoYo title. The shared ecosystem
/// reads this record and nothing else.</summary>
public static class GenshinGame
{
    /// <summary>The single Genshin Impact descriptor for the global client. It has no Steam app id:
    /// Genshin ships through HoYoPlay and the Epic Games Store, not Steam, so the shared Steam
    /// path stays inactive instead of guessing one.</summary>
    public static readonly HoYoGameDescriptor Descriptor = new()
    {
        EcosystemId = "eco:genshin",
        ModuleId = "genshin",
        DisplayName = "Genshin Impact",
        BranchBiz = "hk4e_global",
        BranchGameId = "gopR6Cufr3",
        LauncherId = "VYTpXlbWo8",
        ExecutableName = "GenshinImpact.exe",
        DataDirectoryName = "GenshinImpact_Data",
        ConfigFileName = "config.ini",
        AppInfoFileName = null,
        MinimumExecutableBytes = 64 * 1024,
        DefaultInstallPaths = ["HoYoPlay/games/Genshin Impact game"],
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "Genshin Impact"],
        LogFileNames = ["output_log.txt"],
        InstallLogFileNames = ["driverError.log"],
        CrashDirectorySegments = ["AppData", "Local", "Temp"],
        CrashFilePrefix = "mihoyocrash",
        SteamAppId = null,
        SettingsNamespace = "genshin",
        GameDirectoryVariable = "RL_GENSHIN_DIR",
        UserDataSegments = ["Low", "miHoYo", "Genshin Impact"],
    };
}
