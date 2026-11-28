using FluentAssertions;
using Re.Steam;

namespace Re.Eco.RimWorld.Tests;

/// <summary>Discovery must work for a GOG/direct install with no Steam at all, and use Steam only
/// as the last candidate when a library already holds app 294100.</summary>
public sealed class RimWorldDiscoveryTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void ExplicitSettingsBeatEveryOtherCandidate()
    {
        var explicitGame = _tree.CreateGame("explicit");
        var envGame = _tree.CreateGame("from-env");

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Settings: new RimWorldSettings(explicitGame, null),
            EnvironmentGameDir: envGame,
            Home: _tree.Combine("home"),
            XdgConfigHome: _tree.Combine("config"),
            Platform: RimWorldPlatform.Linux));

        install.GameDir.Should().Be(Path.GetFullPath(explicitGame));
        install.Source.Should().Be("settings");
        install.GameVersion.Should().Be("1.6");
        install.Version.Should().Be("1.6.4633 rev1270");
        install.ConfigDir.Should().Be(
            Path.Combine(
                _tree.Combine("config"),
                "unity3d",
                "Ludeon Studios",
                "RimWorld by Ludeon Studios"));
    }

    [Fact]
    public void EnvironmentCandidateIsUsedWhenNoOverrideIsStored()
    {
        var envGame = _tree.CreateGame("from-env");

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            EnvironmentGameDir: envGame,
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.Linux));

        install.GameDir.Should().Be(Path.GetFullPath(envGame));
        install.Source.Should().Be("environment");
    }

    [Fact]
    public void FindsTheGogInstallUnderTheHomeDirectory()
    {
        var game = _tree.CreateGame("home/GOG Games/RimWorld");

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.Linux));

        install.GameDir.Should().Be(Path.GetFullPath(game));
        install.Source.Should().Be("known-path");
        install.Found.Should().BeTrue();
    }

    [Fact]
    public void FallsBackToAValveLibraryThatAlreadyHoldsApp294100()
    {
        var root = _tree.Combine("steam");
        var game = _tree.CreateGame("steam/steamapps/common/RimWorld");
        _tree.Write("steam/steamapps/appmanifest_294100.acf", """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "123"
                "LastUpdated" "1795704300"
            }
            """);
        var steam = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: root, Home: _tree.Root));

        steam.Should().NotBeNull();
        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Steam: steam,
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.Linux));

        install.GameDir.Should().Be(Path.GetFullPath(game));
        install.Source.Should().Be("steam");
        install.FromSteam.Should().BeTrue();
        install.SteamInstallDir.Should().Be(Path.GetFullPath(game));
    }

    [Fact]
    public void ReportsMissingGameWithoutThrowing()
    {
        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.Linux));

        install.Found.Should().BeFalse();
        install.Source.Should().Be("none");
        install.Detail.Should().Contain("No RimWorld");
        install.ModsConfigPath.Should().EndWith(
            Path.Combine("Config", "ModsConfig.xml"));
    }

    [Theory]
    [InlineData(RimWorldPlatform.Linux)]
    [InlineData(RimWorldPlatform.Windows)]
    [InlineData(RimWorldPlatform.MacOS)]
    public void MapsThePlatformConfigurationRoot(RimWorldPlatform platform)
    {
        var home = _tree.Combine("home");
        var xdg = _tree.Combine("xdg");

        var config = RimWorldDiscovery.DefaultConfigDir(platform, home, xdg);

        var expected = platform switch
        {
            RimWorldPlatform.Windows => Path.Combine(
                home, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios"),
            RimWorldPlatform.MacOS => Path.Combine(
                home, "Library", "Application Support", "RimWorld"),
            _ => Path.Combine(
                xdg, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios"),
        };
        config.Should().Be(expected);
    }

    [Fact]
    public void KnownWindowsAndMacPathsAreConsidered()
    {
        var windows = RimWorldDiscovery.KnownGameDirs(
            RimWorldPlatform.Windows, _tree.Combine("user"));
        var mac = RimWorldDiscovery.KnownGameDirs(
            RimWorldPlatform.MacOS, _tree.Combine("user"));

        windows.Should().Contain(path => path.EndsWith(
            Path.Combine("GOG Games", "RimWorld"), StringComparison.Ordinal));
        mac.Should().Contain(path => path.EndsWith(
            Path.Combine("Applications", "RimWorld.app"), StringComparison.Ordinal));
    }
}
