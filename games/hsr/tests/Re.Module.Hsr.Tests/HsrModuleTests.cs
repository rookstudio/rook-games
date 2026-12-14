using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Hsr.Tests;

public sealed class HsrModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/hsr.play",
        "re.product/hsr.setup",
        "re.product/hsr.status",
        "re.product/hsr.update.open",
    ];

    [Fact]
    public void DeclaresTheHsrCommandRoot()
    {
        var module = new HsrModule();

        module.Id.Should().Be("hsr");
        module.Groups.Should().ContainSingle(group => group.Name == "hsr");
    }

    [Fact]
    public async Task ConformanceSeesOneGameAndEveryDeclaredRoute()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new HsrModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("hsr");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
        fixture.Host.Games.Should().ContainSingle()
            .Which.Should().Match<IGameStatus>(game => game.Id == "eco:hsr");
    }

    [Fact]
    public void EveryCommandUsesTheHsrProductNamespace()
    {
        var commands = typeof(HsrModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();

        commands.Should().NotBeEmpty();
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id =>
            id.StartsWith("re.product/hsr.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusReadsLocalFactsWithoutNetwork()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "hsr", "status");

        HsrModuleFixture.PayloadType(run).Should().Be("HoYoStatusView");
        var payload = HsrModuleFixture.Payload(run);
        payload.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
        payload.GetProperty("version").GetString().Should().Be("4.6.0");
        payload.GetProperty("branch").GetString().Should().Be("4ziysqXOQ8");
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("steamInstall").GetBoolean().Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("status is a local read");
    }

    [Fact]
    public async Task GameStatusPublishesTheMandatoryHoyoCapability()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.Id.Should().Be("eco:hsr");
        status.DisplayName.Should().Be("Honkai: Star Rail");
        status.Ready.Should().BeTrue();
        status.Steps.Should().HaveCount(4);
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.Capabilities.ExternalStores.Should().Equal("hoyoplay");
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeFalse(
            "Play hands the launch to HoYoPlay, so Rook never supervises the game process");
        status.Capabilities.RequiresCurrentVersion.Should().BeTrue();
        status.OwningStore.Should().Be("hoyoplay");
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be("game");
        status.ExternalIdentity.Should().BeNull("Honkai: Star Rail has no verified Steam app id");
        game.Should().BeAssignableTo<IExternalStoreGame>()
            .Which.ExternalStores.Should().Equal("hoyoplay");
        game.Should().BeAssignableTo<IGameUpdate>()
            .Which.RequiresCurrentVersion.Should().BeTrue();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<ICaptureSource>();
    }

    [Fact]
    public async Task SetupPersistsAValidatedExplicitRoot()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var alternate = Path.Combine(fixture.Root, "alternate-game");
        fixture.WriteInstall(alternate, version: "4.7.0");

        var run = await fixture.Ok("--json", "hsr", "setup", "--game-dir", alternate);

        var payload = HsrModuleFixture.Payload(run);
        payload.GetProperty("gameDirectory").GetString().Should().Be(alternate);
        payload.GetProperty("ready").GetBoolean().Should().BeTrue();
        payload.GetProperty("version").GetString().Should().Be("4.7.0");

        var status = HsrModuleFixture.Payload(await fixture.Ok("--json", "hsr", "status"));
        status.GetProperty("installation").GetString().Should().Be(alternate);
        status.GetProperty("source").GetString().Should().Be("explicit");

        await fixture.Ok("--json", "hsr", "setup", "--clear");
        var cleared = HsrModuleFixture.Payload(await fixture.Ok("--json", "hsr", "status"));
        cleared.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
    }

    [Fact]
    public async Task SetupRejectsADirectoryThatIsNotAnInstall()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        var empty = Path.Combine(fixture.Root, "not-a-game");
        Directory.CreateDirectory(empty);

        var run = await fixture.Fails("--json", "hsr", "setup", "--game-dir", empty);

        HsrModuleFixture.ErrorCode(run).Should().Be("hsr.setup-invalid");
        HsrModuleFixture.ErrorMessage(run).Should().Contain("StarRail.exe");
    }

    [Fact]
    public async Task TheLatestVersionSettingAvoidsTheHypRequest()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        await fixture.Ok("hsr", "setup", "--latest-version", "4.8.0");
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("4.6.0");
        check.AvailableVersion.Should().Be("4.8.0");
        check.Available.Should().BeTrue();
        check.Mandatory.Should().BeTrue();
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be("rl hsr update open");
        check.Detail.Should().Contain("pinned");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheHypBranchSuppliesTheAvailableVersion()
    {
        await using var fixture = await HsrModuleFixture.StartAsync();
        fixture.Http.Map(
            HsrGame.Descriptor.GameBranchesUrl,
            """
            {
              "data": {
                "game_branches": [
                  {
                    "game": { "id": "4ziysqXOQ8", "biz": "hkrpg_global" },
                    "main": { "tag": "4.7.0", "package_id": "PePf9OoV54" }
                  }
                ]
              }
            }
            """);
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("4.6.0");
        check.AvailableVersion.Should().Be("4.7.0");
        update.RequiresCurrentVersion.Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle();
    }
}
