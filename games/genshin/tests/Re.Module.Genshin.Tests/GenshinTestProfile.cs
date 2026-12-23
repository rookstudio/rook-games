using Re.Module.HoYo.Tests;

namespace Re.Module.Genshin.Tests;

internal static class GenshinTestProfile
{
    public static HoYoModuleTestProfile Instance { get; } = new()
    {
        ModuleId = "genshin",
        PascalName = "Genshin",
        ModuleType = typeof(GenshinModule),
        CreateModule = static () => new GenshinModule(),
        Descriptor = GenshinGame.Descriptor,
        EcosystemId = "eco:genshin",
        DisplayName = "Genshin Impact",
        BranchBiz = "hk4e_global",
        BranchGameId = "gopR6Cufr3",
        LauncherId = "VYTpXlbWo8",
        Region = "global",
        ExecutableName = "GenshinImpact.exe",
        DataDirectoryName = "GenshinImpact_Data",
        ConfigFileName = "config.ini",
        GameDirectoryVariable = "RL_GENSHIN_DIR",
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "Genshin Impact"],
        LogFileNames = ["output_log.txt"],
        CrashFilePrefix = "mihoyocrash",
        DefaultInstallPath = ["HoYoPlay", "games", "Genshin Impact game"],
        UserDataSegments = ["Low", "miHoYo", "Genshin Impact"],
        FixtureGameRoot = Path.Combine("HoYoPlay", "games", "Genshin Impact game"),
        DefaultVersion = "7.1.0",
        FixtureConfigTemplate =
            "[general]\r\n"
            + "channel = 1\r\n"
            + "sub_channel = 0\r\n"
            + "cps = hyp_hoyoverse\r\n"
            + "game_version = {version}\r\n",
        SetupAlternateVersion = "7.2.0",
        GuestAlternateVersion = "7.2.0",
        LatestVersion = "7.3.0",
        GroupRank = 34,
        GuestGameFolder = "Genshin Impact game",
        BranchPackageId = "ScSYQBFhu9",
        AssertsPinnedUpdateFacts = true,
        AssertsGameUpdateRequiresCurrentVersion = true,
        SupervisesProcessReason =
            "Play hands the launch to HoYoPlay, so Rook never supervises the game process",
        ExternalIdentityNullReason = "Genshin Impact has no Steam app id",
        NoSteamLaunchableReason =
            "Genshin Impact has no Steam app id, so it never declares an external-URI handoff",
    };
}
