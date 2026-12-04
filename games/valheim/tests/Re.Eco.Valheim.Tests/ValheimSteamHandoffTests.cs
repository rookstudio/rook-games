using FluentAssertions;
using Re.Steam;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimSteamHandoffTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task ViaSteamPreviewUsesTheAppLaunchRequest()
    {
        var (handoff, _) = Setup(withLoader: true);

        var result = await handoff.LaunchAsync(false, [], default);

        result.Preview.Should().BeTrue();
        result.Accepted.Should().BeFalse();
        result.Mode.Should().Be("steam");
        result.Command.Should().Contain("-applaunch");
        result.Command.Should().Contain("892970");
        result.Environment["SteamAppId"].Should().Be("892970");
        result.Warning.Should().Contain("never edits");
    }

    [Fact]
    public async Task MissingSteamClientRefusesTheHandoff()
    {
        var install = _tree.PathOf("steam", "steamapps", "common", "Valheim");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, ValheimSteam.LinuxExecutable), string.Empty);
        var environment = FakeSteam.Create(
            _tree.PathOf("steam"), install, ValheimSteam.LinuxExecutable);
        var layout = ValheimLayout.Create(_tree.PathOf("data"), install);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, environment, null, loader, profiles);
        var handoff = new ValheimSteamHandoff(game, null);

        var result = await handoff.LaunchAsync(true, [], default);

        result.Accepted.Should().BeFalse();
        result.Action.Should().Be("refused");
        result.Error.Should().Contain("Steam client was not found");
    }

    [Fact]
    public async Task RunningGameRefusesTheHandoff()
    {
        var (handoff, _) = Setup(withLoader: false, running: () => true);

        var result = await handoff.LaunchAsync(true, [], default);

        result.Accepted.Should().BeFalse();
        result.Action.Should().Be("refused");
        result.Error.Should().Contain("already running");
    }

    [Fact]
    public async Task MissingGameRefusesTheHandoff()
    {
        var layout = ValheimLayout.Create(_tree.PathOf("data"), null);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, null, null, loader, profiles);
        var handoff = new ValheimSteamHandoff(game, null);

        var result = await handoff.LaunchAsync(true, [], default);

        result.Accepted.Should().BeFalse();
        result.Error.Should().Contain("not installed");
    }

    private (ValheimSteamHandoff Handoff, ValheimLayout Layout) Setup(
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
        var profiles = new ValheimProfiles(
            layout, loader, TestWrites.Writer(layout), isGameRunning: running);
        profiles.EnsureDefaultActive();
        var game = new ValheimGame(layout, environment, null, loader, profiles, running);
        return (new ValheimSteamHandoff(game, new SteamClient(environment), running), layout);
    }
}
