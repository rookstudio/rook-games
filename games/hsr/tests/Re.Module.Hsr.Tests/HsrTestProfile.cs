using Re.Module.HoYo.Tests;

namespace Re.Module.Hsr.Tests;

internal static class HsrTestProfile
{
    public static HoYoModuleTestProfile Instance { get; } = new()
    {
        ModuleId = "hsr",
        PascalName = "Hsr",
        ModuleType = typeof(HsrModule),
        CreateModule = static () => new HsrModule(),
        Descriptor = HsrGame.Descriptor,
        EcosystemId = "eco:hsr",
        DisplayName = "Honkai: Star Rail",
        BranchBiz = "hkrpg_global",
        BranchGameId = "4ziysqXOQ8",
        LauncherId = "VYTpXlbWo8",
        Region = "global",
        ExecutableName = "StarRail.exe",
        DataDirectoryName = "StarRail_Data",
        ConfigFileName = "config.ini",
        GameDirectoryVariable = "RL_HSR_DIR",
        ScreenshotDirectoryName = "StarRail_Data/ScreenShots",
        LogDirectorySegments = ["AppData", "LocalLow", "COGNOSPHERE", "Star Rail"],
        LogFileNames = ["Player.log", "output_log.txt"],
        DefaultInstallPath = ["HoYoPlay", "games", "Star Rail Games"],
        UserDataSegments = ["Low", "COGNOSPHERE", "Star Rail"],
        FixtureGameRoot = Path.Combine("HoYoPlay", "games", "Star Rail Games"),
        DefaultVersion = "4.6.0",
        FixtureConfigTemplate =
            "[general]\r\n"
            + "channel = 1\r\n"
            + "sub_channel = 0\r\n"
            + "cps = hyp_hoyoverse\r\n"
            + "game_version = {version}\r\n",
        SetupAlternateVersion = "4.7.0",
        GuestAlternateVersion = "4.7.0",
        LatestVersion = "4.8.0",
        GroupRank = 33,
        GuestGameFolder = "Star Rail Games",
        BranchPackageId = "PePf9OoV54",
        AssertsPinnedUpdateFacts = true,
        AssertsGameUpdateRequiresCurrentVersion = true,
        SupervisesProcessReason =
            "Play hands the launch to HoYoPlay, so Rook never supervises the game process",
        ExternalIdentityNullReason = "Honkai: Star Rail has no verified Steam app id",
        NoSteamLaunchableReason =
            "the descriptor has no Steam app id, so it never declares an external-URI handoff",
    };
}
