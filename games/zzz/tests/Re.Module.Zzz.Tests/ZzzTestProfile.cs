using Re.Module.HoYo.Tests;

namespace Re.Module.Zzz.Tests;

internal static class ZzzTestProfile
{
    public static HoYoModuleTestProfile Instance { get; } = new()
    {
        ModuleId = "zzz",
        PascalName = "Zzz",
        ModuleType = typeof(ZzzModule),
        CreateModule = static () => new ZzzModule(),
        Descriptor = ZzzGame.Descriptor,
        EcosystemId = "eco:zzz",
        DisplayName = "Zenless Zone Zero",
        BranchBiz = "nap_global",
        BranchGameId = "U5hbdsT9W7",
        LauncherId = "VYTpXlbWo8",
        Region = "global",
        ExecutableName = "ZenlessZoneZero.exe",
        DataDirectoryName = "ZenlessZoneZero_Data",
        ConfigFileName = "config.ini",
        GameDirectoryVariable = "RL_ZZZ_DIR",
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "ZenlessZoneZero"],
        LogFileNamesReason =
            "HYP publishes no fixed file name, so only files that exist are declared",
        DefaultInstallPath = ["HoYoPlay", "games", "ZenlessZoneZero Game"],
        UserDataReason = "the LocalLow company folder differs between global and CN builds",
        FixtureGameRoot = Path.Combine("HoYoPlay", "games", "ZenlessZoneZero Game"),
        DefaultVersion = "3.3.0",
        FixtureConfigTemplate =
            "[general]\r\n"
            + "channel = 1\r\n"
            + "sub_channel = 0\r\n"
            + "cps = hyp_hoyoverse\r\n"
            + "game_version = {version}\r\n",
        SetupAlternateVersion = "3.4.0",
        GuestAlternateVersion = "3.4.0",
        LatestVersion = "3.5.0",
        GroupRank = 35,
        GuestGameFolder = "ZenlessZoneZero Game",
        BranchPackageId = "qsoIbfMm4x",
        AssertsPinnedUpdateFacts = true,
        AssertsGameUpdateRequiresCurrentVersion = true,
        SupervisesProcessReason =
            "Play hands the launch to HoYoPlay, so Rook never supervises the game process",
        ExternalIdentityNullReason = "Zenless Zone Zero declares no Steam app id",
        NoSteamLaunchableReason =
            "the descriptor has no Steam app id, so it never declares an external-URI handoff",
    };
}
