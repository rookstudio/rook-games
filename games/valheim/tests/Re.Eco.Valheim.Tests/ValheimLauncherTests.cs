using System.Diagnostics;
using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimLauncherTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task DirectPreviewUsesTheStartScriptAndSteamEnvironment()
    {
        var (launcher, layout, _) = Setup(withLoader: true);

        var result = await launcher.LaunchAsync(false, false, [], default);

        result.Preview.Should().BeTrue();
        result.Accepted.Should().BeFalse();
        result.Mode.Should().Be("direct-bepinex");
        result.Command.Should().Contain(ValheimSteam.StartScript);
        result.Environment["SteamAppId"].Should().Be("892970");
        result.Environment["SteamGameId"].Should().Be("892970");
        result.Next.Should().Contain("--allow-launch");
        layout.StartScriptPath.Should().NotBeNull();
    }

    [Fact]
    public async Task DirectLaunchStartsTheScriptWithTheGameDirectory()
    {
        var (launcher, layout, starter) = Setup(withLoader: true);

        var result = await launcher.LaunchAsync(true, false, ["-console"], default);

        result.Accepted.Should().BeTrue();
        result.ProcessId.Should().Be("42");
        starter.Started.Should().ContainSingle();
        var start = starter.Started[0];
        start.FileName.Should().EndWith(ValheimSteam.StartScript);
        start.ArgumentList[0].Should().Be(layout.GameDirectory);
        start.ArgumentList.Should().Contain("-console");
        start.Environment["SteamAppId"].Should().Be("892970");
    }

    [Fact]
    public async Task VanillaPreviewWorksWhenTheLoaderIsMissing()
    {
        var (launcher, _, _) = Setup(withLoader: false);

        var result = await launcher.LaunchAsync(false, false, [], default);

        result.Preview.Should().BeTrue();
        result.Mode.Should().Be("direct-vanilla");
        result.Command.Should().Contain(ValheimSteam.LinuxExecutable);
        result.Warning.Should().Contain("rl valheim loader install");
    }

    [Fact]
    public async Task ViaSteamPreviewUsesTheAppLaunchRequest()
    {
        var (launcher, _, _) = Setup(withLoader: true);

        var result = await launcher.LaunchAsync(false, true, [], default);

        result.Preview.Should().BeTrue();
        result.Mode.Should().Be("steam");
        result.Command.Should().Contain("-applaunch");
        result.Command.Should().Contain("892970");
        result.Warning.Should().Contain("never edits");
    }

    [Fact]
    public async Task RunningGameRefusesEveryLaunch()
    {
        var (launcher, _, _) = Setup(withLoader: false, running: () => true);

        var result = await launcher.LaunchAsync(true, false, [], default);

        result.Accepted.Should().BeFalse();
        result.Action.Should().Be("refused");
        result.Error.Should().Contain("already running");
    }

    [Fact]
    public async Task MissingGameRefusesDirectly()
    {
        var layout = ValheimLayout.Create(_tree.PathOf("data"), null);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, null, null, loader, profiles);
        var launcher = new ValheimLauncher(game, null, new RecordingStarter());

        var result = await launcher.LaunchAsync(true, false, [], default);

        result.Accepted.Should().BeFalse();
        result.Error.Should().Contain("not installed");
    }

    private (ValheimLauncher Launcher, ValheimLayout Layout, RecordingStarter Starter) Setup(
        bool withLoader,
        Func<bool>? running = null)
    {
        var install = _tree.PathOf("steam", "steamapps", "common", "Valheim");
        var environment = FakeSteam.Create(
            _tree.PathOf("steam"), install, ValheimSteam.LinuxExecutable);
        var layout = ValheimLayout.Create(_tree.PathOf("data"), install);
        var loader = new BepInExLoader(layout, running);
        if (withLoader)
        {
            loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default)
                .GetAwaiter().GetResult();
        }
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout), isGameRunning: running);
        profiles.EnsureDefaultActive();
        var game = new ValheimGame(layout, environment, null, loader, profiles, running);
        var starter = new RecordingStarter();
        var launcher = new ValheimLauncher(game, new Re.Steam.SteamClient(environment),
            starter, running);
        return (launcher, layout, starter);
    }

    private sealed class RecordingStarter : IValheimProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public string Start(ProcessStartInfo start)
        {
            Started.Add(start);
            return "42";
        }
    }
}
