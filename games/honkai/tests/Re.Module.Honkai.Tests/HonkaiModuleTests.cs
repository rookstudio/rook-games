using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Honkai.Tests;

public sealed class HonkaiModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/honkai.play",
        "re.product/honkai.setup",
        "re.product/honkai.status",
        "re.product/honkai.update.open",
    ];

    [Fact]
    public void DeclaresTheHonkaiCommandRoot()
    {
        var module = new HonkaiModule();

        module.Id.Should().Be("honkai");
        module.Groups.Should().ContainSingle(group => group.Name == "honkai");
    }

    [Fact]
    public async Task ConformanceSeesOneGameAndEveryDeclaredRoute()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new HonkaiModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("honkai");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
        fixture.Host.Games.Should().ContainSingle()
            .Which.Should().Match<IGameStatus>(game => game.Id == "eco:honkai");
    }

    [Fact]
    public void EveryCommandUsesTheHonkaiProductNamespace()
    {
        var commands = typeof(HonkaiModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();

        commands.Should().NotBeEmpty();
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id =>
            id.StartsWith("re.product/honkai.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusReadsLocalFactsWithoutNetwork()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "honkai", "status");

        HonkaiModuleFixture.PayloadType(run).Should().Be("HoYoStatusView");
        var payload = HonkaiModuleFixture.Payload(run);
        payload.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
        payload.GetProperty("version").GetString().Should().Be("9.0.0");
        payload.GetProperty("branch").GetString().Should().Be(HonkaiGame.Descriptor.BranchGameId);
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("steamInstall").GetBoolean().Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("status is a local read");
    }

    [Fact]
    public async Task GameStatusPublishesOneInstalledCapability()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.Id.Should().Be("eco:honkai");
        status.DisplayName.Should().Be("Honkai Impact 3rd");
        status.Ready.Should().BeTrue();
        status.Steps.Should().HaveCount(4);
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.Capabilities.ExternalStores.Should().Equal("hoyoplay", "steam");
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeFalse(
            "Play hands the launch to HoYoPlay or Steam, so Rook never supervises the process");
        status.Capabilities.RequiresCurrentVersion.Should().BeTrue();
        status.OwningStore.Should().Be("hoyoplay");
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be("game");
        status.ExternalIdentity.Should().Be(new GameExternalIdentity(
            GameExternalIdentityKinds.SteamApp, HonkaiGame.Descriptor.SteamAppId!));
        game.Should().BeAssignableTo<IExternalStoreGame>()
            .Which.ExternalStores.Should().Equal("hoyoplay", "steam");
        game.Should().BeAssignableTo<IGameUpdate>();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<ICaptureSource>();
    }

    [Fact]
    public async Task Hi3DiscoveryPrefersTheModernHoYoPlayRoot()
    {
        HonkaiGame.Descriptor.DefaultInstallPaths[0]
            .Should().Be("HoYoPlay/games/Honkai Impact 3rd game");
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        var modern = Path.Combine(
            fixture.Root, "HoYoPlay", "games", "Honkai Impact 3rd game");
        fixture.WriteInstall(modern, version: "9.5.0");

        var payload = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "status"));

        payload.GetProperty("installation").GetString().Should().Be(modern);
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("version").GetString().Should().Be("9.5.0");
    }

    [Fact]
    public async Task SetupPersistsAValidatedExplicitRoot()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var alternate = Path.Combine(fixture.Root, "alternate-game");
        fixture.WriteInstall(alternate, version: "9.4.0");

        var run = await fixture.Ok("--json", "honkai", "setup", "--game-dir", alternate);

        var payload = HonkaiModuleFixture.Payload(run);
        payload.GetProperty("gameDirectory").GetString().Should().Be(alternate);
        payload.GetProperty("ready").GetBoolean().Should().BeTrue();
        payload.GetProperty("version").GetString().Should().Be("9.4.0");

        var status = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "status"));
        status.GetProperty("installation").GetString().Should().Be(alternate);
        status.GetProperty("source").GetString().Should().Be("explicit");

        await fixture.Ok("--json", "honkai", "setup", "--clear");
        var cleared = HonkaiModuleFixture.Payload(
            await fixture.Ok("--json", "honkai", "status"));
        cleared.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
    }

    [Fact]
    public async Task SetupRejectsADirectoryThatIsNotAnInstall()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        var empty = Path.Combine(fixture.Root, "not-a-game");
        Directory.CreateDirectory(empty);

        var run = await fixture.Fails("--json", "honkai", "setup", "--game-dir", empty);

        HonkaiModuleFixture.ErrorCode(run).Should().Be("honkai.setup-invalid");
        HonkaiModuleFixture.ErrorMessage(run).Should().Contain("BH3.exe");
    }

    [Fact]
    public async Task TheLatestVersionSettingAvoidsTheHypRequest()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync();
        await fixture.Ok("honkai", "setup", "--latest-version", "9.3.0");
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.AvailableVersion.Should().Be("9.3.0");
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be("rl honkai update open");
        fixture.Http.Requests.Should().BeEmpty();
    }
}
