using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimLayoutTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void DiscoversTheXdgConfigGameDataRoot()
    {
        var root = ValheimLayout.GameDataRootFor(
            home: _tree.PathOf("home"),
            xdgConfigHome: _tree.PathOf("xdg"));

        root.Should().Be(Path.Combine(
            _tree.PathOf("xdg"), "unity3d", "IronGate", "Valheim"));
    }

    [Fact]
    public void CreateKeepsLauncherAndGameDirectoriesSeparate()
    {
        var layout = ValheimLayout.Create(
            _tree.PathOf("data"), _tree.PathOf("game"),
            home: _tree.PathOf("home"), xdgConfigHome: _tree.PathOf("xdg"));

        layout.LauncherRoot.Should().Be(Path.GetFullPath(_tree.PathOf("data")));
        layout.GameDirectory.Should().Be(Path.GetFullPath(_tree.PathOf("game")));
        layout.ProfilesRoot.Should().EndWith("profiles");
        layout.LoaderFile.Should().EndWith("loader.json");
        layout.StartScriptPath.Should().EndWith("start_game_bepinex.sh");
    }

    [Fact]
    public void FindExecutablePrefersTheNativeLinuxBuild()
    {
        var game = _tree.PathOf("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, ValheimSteam.WindowsExecutable), "exe");
        File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "native");

        ValheimGame.FindExecutable(game).Should().EndWith(ValheimSteam.LinuxExecutable);
    }

    [Fact]
    public async Task StatusDoesNotThrowWithoutSteamOrTheGame()
    {
        var layout = ValheimLayout.Create(_tree.PathOf("data"), null);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, null, null, loader, profiles);

        var status = await game.StatusAsync(default);

        status.SteamFound.Should().BeFalse();
        status.App.Installed.Should().BeFalse();
        status.Loader.Installed.Should().BeFalse();
        status.ActiveProfile.Should().NotBeNull();
        status.ActiveProfile!.Name.Should().Be(ValheimProfileNames.DefaultName);
        status.Next.Should().StartWith("Install Valheim in Steam");
    }

    [Fact]
    public async Task StatusReportsInstalledNativeGameAndNextLoaderStep()
    {
        var install = _tree.PathOf("steam", "steamapps", "common", "Valheim");
        var environment = FakeSteam.Create(
            _tree.PathOf("steam"), install, ValheimSteam.LinuxExecutable);
        var layout = ValheimLayout.Create(_tree.PathOf("data"), install);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, environment, null, loader, profiles);

        var status = await game.StatusAsync(default);

        status.SteamFound.Should().BeTrue();
        status.App.Installed.Should().BeTrue();
        status.App.Runtime.Should().Be("native");
        status.App.Executable.Should().EndWith(ValheimSteam.LinuxExecutable);
        status.Next.Should().Be("rl valheim loader install --allow-network --allow-write");
    }

    [Fact]
    public void ProcessNamesCoverEveryPlatformSpelling()
    {
        ValheimProcess.IsGameProcessName("valheim").Should().BeTrue();
        ValheimProcess.IsGameProcessName("valheim.x86_64").Should().BeTrue();
        ValheimProcess.IsGameProcessName("VALHEIM.EXE").Should().BeTrue();
        ValheimProcess.IsGameProcessName("valheim_server").Should().BeFalse();
        ValheimProcess.IsGameProcessName("notepad").Should().BeFalse();
    }
}
