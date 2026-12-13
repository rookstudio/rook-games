using Re.Eco.HoYo;

namespace Re.Module.Honkai;

/// <summary>Every Honkai Impact 3rd fact that differs from another HoYo title. The shared ecosystem
/// reads this record and nothing else; a change here must not require a branch in shared code.</summary>
public static class HonkaiGame
{
    /// <summary>The single Honkai Impact 3rd descriptor.</summary>
    public static readonly HoYoGameDescriptor Descriptor = new()
    {
        EcosystemId = "eco:honkai",
        ModuleId = "honkai",
        DisplayName = "Honkai Impact 3rd",
        BranchBiz = "bh3_global",
        BranchGameId = "5TIVvvcwtM",
        LauncherId = "VYTpXlbWo8",
        ExecutableName = "BH3.exe",
        DataDirectoryName = "BH3_Data",
        ConfigFileName = "config.ini",
        AppInfoFileName = "app.info",
        MinimumExecutableBytes = 64 * 1024,
        DefaultInstallPaths =
        [
            "HoYoPlay/games/Honkai Impact 3rd game",
            "Honkai Impact 3rd glb/Games",
            "Honkai Impact 3rd/Games",
        ],
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd"],
        CrashDirectorySegments =
            ["AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd", "Crashes"],
        SteamAppId = "1671200",
        SettingsNamespace = "honkai",
        GameDirectoryVariable = "RL_HONKAI_DIR",
        UserDataSegments = ["Low", "miHoYo", "Honkai Impact 3rd"],
    };
}
