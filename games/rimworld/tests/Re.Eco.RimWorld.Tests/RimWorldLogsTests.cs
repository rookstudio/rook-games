using FluentAssertions;

namespace Re.Eco.RimWorld.Tests;

/// <summary>The declared log paths follow the documented Unity player-log layout and the 1.7
/// Waylith <c>Logs</c> directory. The adapter still checks existence before declaring a source.</summary>
public sealed class RimWorldLogsTests
{
    [Theory]
    [InlineData(RimWorldPlatform.Windows)]
    [InlineData(RimWorldPlatform.Linux)]
    [InlineData(RimWorldPlatform.MacOS)]
    public void CandidatesCoverTheUnityAndWaylithRoots(RimWorldPlatform platform)
    {
        var root = Path.Combine(Path.GetTempPath(), "re-rimworld-logs", Guid.NewGuid().ToString("n"));
        var home = Path.Combine(root, "home");
        var config = Path.Combine(root, "config");
        var install = new RimWorldInstall(
            Path.Combine(root, "game"),
            config,
            "1.6.4633 rev1270",
            "1.6",
            "environment",
            null,
            FromSteam: false,
            SteamInstallDir: null);

        var candidates = RimWorldLogs.Candidates(install, home, platform);

        candidates.Should().Contain(Path.Combine(config, "Player.log"))
            .And.Contain(Path.Combine(config, "Logs", "Player.log"));
        if (platform == RimWorldPlatform.MacOS)
        {
            candidates.Should().Contain(Path.Combine(
                home,
                "Library",
                "Logs",
                "Ludeon Studios",
                "RimWorld by Ludeon Studios",
                "Player.log"));
        }

        RimWorldLogs.Candidates(install, home, platform, previous: true)
            .Should().Contain(Path.Combine(config, "Player-prev.log"));
    }
}
