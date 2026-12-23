using Re.Module.HoYo.Tests;

namespace Re.Module.Honkai.Tests;

internal static class HonkaiTestProfile
{
    public static HoYoModuleTestProfile Instance { get; } = new()
    {
        ModuleId = "honkai",
        PascalName = "Honkai",
        ModuleType = typeof(HonkaiModule),
        CreateModule = static () => new HonkaiModule(),
        Descriptor = HonkaiGame.Descriptor,
        EcosystemId = "eco:honkai",
        DisplayName = "Honkai Impact 3rd",
        BranchBiz = "bh3_global",
        BranchGameId = "5TIVvvcwtM",
        LauncherId = "VYTpXlbWo8",
        Region = "global",
        ExecutableName = "BH3.exe",
        DataDirectoryName = "BH3_Data",
        ConfigFileName = "config.ini",
        GameDirectoryVariable = "RL_HONKAI_DIR",
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd"],
        UserDataSegments = ["Low", "miHoYo", "Honkai Impact 3rd"],
        AppInfoFileName = "app.info",
        AppInfoContent = "miHoYo\nbh3_global",
        SteamAppId = "1671200",
        FixtureGameRoot = Path.Combine("Honkai Impact 3rd glb", "Games"),
        DefaultVersion = "9.0.0",
        FixtureConfigTemplate =
            "[General]\r\n"
            + "game_version = {version}\r\n"
            + "channel = 1\r\n",
        SetupAlternateVersion = "9.4.0",
        GuestAlternateVersion = "9.1.0",
        LatestVersion = "9.3.0",
        GroupRank = 32,
        GuestGameFolder = "Honkai Impact 3rd game",
        AssertsPinnedUpdateFacts = false,
        AssertsGameUpdateRequiresCurrentVersion = false,
        SupervisesProcessReason =
            "Play hands the launch to HoYoPlay or Steam, so Rook never supervises the process",
    };
}
