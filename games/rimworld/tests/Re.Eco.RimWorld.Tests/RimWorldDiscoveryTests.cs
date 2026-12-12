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

    [Fact]
    public void FindsANestedGogGameDirectoryAndRecordsItsContentDir()
    {
        var game = _tree.CreateGame("home/GOG Games/RimWorld/game");

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.Linux));

        var parent = Path.GetFullPath(_tree.Combine("home/GOG Games/RimWorld"));
        install.GameDir.Should().Be(parent);
        install.ContentDir.Should().Be(Path.GetFullPath(game));
        install.ContentRoot.Should().Be(Path.GetFullPath(game));
        install.ModsDir.Should().Be(Path.Combine(Path.GetFullPath(game), "Mods"));
        install.Source.Should().Be("known-path");
        install.Found.Should().BeTrue();
    }

    [Fact]
    public void FindsAMacApplicationBundleAndItsContentDirectory()
    {
        var bundle = _tree.Combine("home/Applications/RimWorld.app");
        var resources = Path.Combine(bundle, "Contents", "Resources");
        Directory.CreateDirectory(Path.Combine(resources, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(resources, "Data", "Core", "About", "About.xml"),
            TestTree.AboutXml("ludeon.rimworld", "Core"));
        File.WriteAllText(Path.Combine(resources, "Version.txt"), "1.7.0 rev1");
        Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(bundle, "Contents", "MacOS", "RimWorld"), string.Empty);

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.MacOS));

        install.GameDir.Should().Be(Path.GetFullPath(bundle));
        install.ContentDir.Should().Be(Path.GetFullPath(resources));
        install.BundleDir.Should().Be(Path.GetFullPath(bundle));
        install.Version.Should().Be("1.7.0 rev1");
        install.GameVersion.Should().Be("1.7");
        install.Source.Should().Be("known-path");
    }

    [Fact]
    public void FindsAContentDirectoryBelowASelectedFolderThatHoldsTheBundle()
    {
        var parent = _tree.Combine("home/GOG Games/RimWorld");
        var bundle = Path.Combine(parent, "RimWorld.app");
        _tree.Write(
            "home/GOG Games/RimWorld/RimWorld.app/Contents/Resources/Data/Core/About/About.xml",
            TestTree.AboutXml("ludeon.rimworld", "Core"));
        _tree.Write(
            "home/GOG Games/RimWorld/RimWorld.app/Contents/Resources/Version.txt",
            "1.7.0 rev1");
        _tree.Write(
            "home/GOG Games/RimWorld/RimWorld.app/Contents/MacOS/RimWorld",
            string.Empty);

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: _tree.Combine("home"),
            Platform: RimWorldPlatform.MacOS));

        install.Found.Should().BeTrue();
        install.GameDir.Should().Be(Path.GetFullPath(parent));
        install.ContentDir.Should().Be(Path.GetFullPath(
            Path.Combine(bundle, "Contents", "Resources")));
        install.GameVersion.Should().Be("1.7");
    }

    [Fact]
    public void PrefersTheWindows17ConfigRootWhenItHoldsModsConfig()
    {
        var home = _tree.Combine("home");
        var root = Path.Combine(
            home, "AppData", "LocalLow", "Ludeon Studios", "RimWorld");
        _tree.Write(
            "home/AppData/LocalLow/Ludeon Studios/RimWorld/Config/ModsConfig.xml",
            "<ModsConfigData />");

        var install = RimWorldDiscovery.Resolve(new RimWorldDiscoveryOptions(
            Home: home,
            Platform: RimWorldPlatform.Windows));

        install.ConfigDir.Should().Be(Path.GetFullPath(root));
        install.Detail.Should().Contain("ModsConfig.xml");
        install.ModsConfigPath.Should().Be(
            Path.Combine(Path.GetFullPath(root), "Config", "ModsConfig.xml"));
    }

    [Fact]
    public void ContentResolutionFindsABundleFromItsExecutable()
    {
        var bundle = _tree.Combine("split/RimWorld.app");
        var resources = Path.Combine(bundle, "Contents", "Resources");
        Directory.CreateDirectory(Path.Combine(resources, "Data", "Core"));
        Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS"));
        var binary = Path.Combine(bundle, "Contents", "MacOS", "RimWorld");
        File.WriteAllText(binary, string.Empty);

        RimWorldDiscovery.FindBundleDir(binary).Should().Be(Path.GetFullPath(bundle));
        RimWorldDiscovery.ResolveContentDir(binary).Should().Be(Path.GetFullPath(resources));
    }
}
