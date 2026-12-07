using FluentAssertions;
using Re.Application.Saving;
using Re.Eco.RimWorld;
using Re.Kernel;
using Re.Product;
using Re.Testing;

namespace Re.Module.RimWorld.Tests;

/// <summary>RimWorld is the second real save adapter, so these tests exercise the platform engine
/// against its resolved local roots: the game has no instance model and still gets capture,
/// confinement and restore through the same engine Minecraft uses.</summary>
public sealed class RimWorldSaveTests
{
    [Fact]
    public async Task DeclaresOneLocalSetWithoutThePublisherManagedModsFolder()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);
        var game = new RimWorldGameStatus(workspace);

        var sets = await game.ListAsync();

        var set = sets.Should().ContainSingle().Subject;
        set.GameId.Should().Be("eco:rimworld");
        set.InstanceId.Should().Be(RimWorldSaveGame.LocalInstanceId);
        set.DisplayName.Should().Be("RimWorld");
        set.GameVersion.Should().Be("1.6");
        set.Roots.Select(root => root.Id).Should().Equal("saves", "config", "scenarios");
        set.Roots.Select(root => root.Path).Should().Equal(
            Path.Combine(fixture.GameConfig, "Saves"),
            Path.Combine(fixture.GameConfig, "Config"),
            Path.Combine(fixture.GameConfig, "Scenarios"));
        set.Roots.Should().OnlyContain(root => Path.IsPathFullyQualified(root.Path));
        set.Roots.Should().NotContain(root => root.Id == "mods");
        set.Facts["configRoot"].Should().Be(fixture.GameConfig);
    }

    [Fact]
    public async Task UnknownInstanceIsNullAndListIsStable()
    {
        using var fixture = new RimWorldFixture();
        var game = new RimWorldGameStatus(Workspace(fixture));

        (await game.GetAsync("not-local")).Should().BeNull();
        (await game.ListAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task CaptureAndRestoreRoundTripThroughThePlatformEngine()
    {
        using var fixture = new RimWorldFixture();
        var game = new RimWorldGameStatus(Workspace(fixture));
        var saves = Path.Combine(fixture.GameConfig, "Saves");
        var config = Path.Combine(fixture.GameConfig, "Config");
        var scenarios = Path.Combine(fixture.GameConfig, "Scenarios");
        Directory.CreateDirectory(Path.Combine(saves, "Colony"));
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(scenarios);
        var colony = Path.Combine(saves, "Colony", "Colony.rws");
        var prefs = Path.Combine(config, "KeyPrefs.xml");
        var scenario = Path.Combine(scenarios, "Custom.rsc");
        File.WriteAllText(colony, "v1");
        File.WriteAllText(prefs, "one");
        File.WriteAllText(scenario, "scenario-v1");

        var kernel = new KernelWorkspace(Path.Combine(fixture.Root, "kernel"));
        var workflow = new SaveSnapshotWorkflow(new InMemoryStore(), kernel);
        var capture = await workflow.CaptureAsync(
            game, RimWorldSaveGame.LocalInstanceId, "before");

        capture.Snapshot.Entries.Should().HaveCount(4);
        capture.Snapshot.Entries.Select(entry => entry.Target).Should().BeEquivalentTo(
            "saves/Colony/Colony.rws", "config/KeyPrefs.xml", "config/ModsConfig.xml",
            "scenarios/Custom.rsc");

        File.WriteAllText(colony, "v2");
        File.WriteAllText(prefs, "two");
        File.WriteAllText(scenario, "scenario-v2");
        await workflow.RestoreAsync(
            game, RimWorldSaveGame.LocalInstanceId, capture.Snapshot.SnapshotId,
            confirmed: true);

        File.ReadAllText(colony).Should().Be("v1");
        File.ReadAllText(prefs).Should().Be("one");
        File.ReadAllText(scenario).Should().Be("scenario-v1");
        (await workflow.ListAsync(game, RimWorldSaveGame.LocalInstanceId))
            .Should().HaveCount(2);
    }

    [Fact]
    public async Task BackupDeclaresConfigAndLocalModsWithoutGeneratedLogs()
    {
        using var fixture = new RimWorldFixture();
        Directory.CreateDirectory(Path.Combine(fixture.GameConfig, "Saves", "Colony"));
        File.WriteAllText(
            Path.Combine(fixture.GameConfig, "Saves", "Colony", "Colony.rws"), "save");
        fixture.CreateMod("LocalMod", "test.localmod");
        Directory.CreateDirectory(Path.Combine(fixture.GameConfig, "Logs"));
        File.WriteAllText(Path.Combine(fixture.GameConfig, "Logs", "Player.log"), "log");

        var game = new RimWorldGameStatus(Workspace(fixture))
            .Should().BeAssignableTo<IBackupGame>().Subject;
        var sets = await game.DescribeBackupAsync();

        sets.Select(set => set.Id).Should().BeEquivalentTo("config", "install");
        var config = sets.Single(set => set.Id == "config");
        config.Root.Should().Be(fixture.GameConfig);
        config.Items.Should().Contain(item =>
            item.SourcePath == Path.Combine(fixture.GameConfig, "Logs")
            && item.Class == BackupContentClass.Excluded);
        var install = sets.Single(set => set.Id == "install");
        install.Root.Should().Be(fixture.Game);
        install.Items.Should().ContainSingle(item =>
            item.SourcePath == Path.Combine(fixture.Game, "Mods"));
    }

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture) => new(
        fixture.Paths.Data,
        environmentGameDir: fixture.Game,
        environmentConfigDir: fixture.GameConfig,
        isGameRunning: () => false,
        platform: RimWorldPlatform.Linux,
        home: Path.Combine(fixture.Root, "home"));
}
