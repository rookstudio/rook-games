using Re.Eco.HoYo;

namespace Re.Module.HoYo;

/// <summary>Every Zenless Zone Zero fact that differs from another HoYo title. The shared ecosystem
/// reads this record and nothing else.</summary>
public static class ZzzGame
{
    /// <summary>The single Zenless Zone Zero descriptor for the global client. Steam has shipped the
    /// game since 2026-06-17, but its library layout and uninstall key are not verified here, so the
    /// shared Steam path stays inactive instead of claiming a hand-off that was never tested. No
    /// <c>app.info</c> is declared: the file exists, but the two-line format the verifier enforces is
    /// documented only for Honkai Impact 3rd.</summary>
    public static readonly HoYoGameDescriptor Descriptor = new()
    {
        EcosystemId = "eco:zzz",
        ModuleId = "zzz",
        DisplayName = "Zenless Zone Zero",
        BranchBiz = "nap_global",
        BranchGameId = "U5hbdsT9W7",
        LauncherId = "VYTpXlbWo8",
        ExecutableName = "ZenlessZoneZero.exe",
        DataDirectoryName = "ZenlessZoneZero_Data",
        ConfigFileName = "config.ini",
        AppInfoFileName = null,
        MinimumExecutableBytes = 64 * 1024,
        DefaultInstallPaths = ["HoYoPlay/games/ZenlessZoneZero Game"],
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "ZenlessZoneZero"],
        CrashDirectorySegments =
            ["AppData", "Local", "Temp", "miHoYo", "ZenlessZoneZero", "Crashes"],
        SteamAppId = null,
        SettingsNamespace = "zzz",
        GameDirectoryVariable = "RL_ZZZ_DIR",
        // No user-data segments: the LocalLow company folder differs between global and CN builds,
        // so nothing is claimed until one path is verified.
    };
}
