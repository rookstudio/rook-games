using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/genshin.play",
        "re.product/genshin.setup",
        "re.product/genshin.status",
        "re.product/genshin.update.open",
    ];

    [Fact]
    public void DeclaresTheGenshinCommandRoot()
    {
        var module = new GenshinModule();

        module.Id.Should().Be("genshin");
        module.Groups.Should().ContainSingle(group => group.Name == "genshin");
    }

    [Fact]
    public async Task ConformanceSeesOneGameAndEveryDeclaredRoute()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new GenshinModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("genshin");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
        fixture.Host.Games.Should().ContainSingle()
            .Which.Should().Match<IGameStatus>(game => game.Id == "eco:genshin");
    }

    [Fact]
    public void EveryCommandUsesTheGenshinProductNamespace()
    {
        var commands = typeof(GenshinModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();

        commands.Should().NotBeEmpty();
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id =>
            id.StartsWith("re.product/genshin.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusReadsLocalFactsWithoutNetwork()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "genshin", "status");

        GenshinModuleFixture.PayloadType(run).Should().Be("HoYoStatusView");
        var payload = GenshinModuleFixture.Payload(run);
        payload.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
        payload.GetProperty("version").GetString().Should().Be("7.1.0");
        payload.GetProperty("branch").GetString().Should().Be("gopR6Cufr3");
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("steamInstall").GetBoolean().Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("status is a local read");
    }

    [Fact]
    public async Task GameStatusPublishesTheMandatoryHoyoCapability()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.Id.Should().Be("eco:genshin");
        status.DisplayName.Should().Be("Genshin Impact");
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
        status.ExternalIdentity.Should().BeNull("Genshin Impact has no Steam app id");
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
        await using var fixture = await GenshinModuleFixture.StartAsync();
        var alternate = Path.Combine(fixture.Root, "alternate-game");
        fixture.WriteInstall(alternate, version: "7.2.0");

        var run = await fixture.Ok("--json", "genshin", "setup", "--game-dir", alternate);

        var payload = GenshinModuleFixture.Payload(run);
        payload.GetProperty("gameDirectory").GetString().Should().Be(alternate);
        payload.GetProperty("ready").GetBoolean().Should().BeTrue();
        payload.GetProperty("version").GetString().Should().Be("7.2.0");

        var status = GenshinModuleFixture.Payload(await fixture.Ok("--json", "genshin", "status"));
        status.GetProperty("installation").GetString().Should().Be(alternate);
        status.GetProperty("source").GetString().Should().Be("explicit");

        await fixture.Ok("--json", "genshin", "setup", "--clear");
        var cleared = GenshinModuleFixture.Payload(await fixture.Ok("--json", "genshin", "status"));
        cleared.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
    }

    [Fact]
    public async Task SetupRejectsADirectoryThatIsNotAnInstall()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();
        var empty = Path.Combine(fixture.Root, "not-a-game");
        Directory.CreateDirectory(empty);

        var run = await fixture.Fails("--json", "genshin", "setup", "--game-dir", empty);

        GenshinModuleFixture.ErrorCode(run).Should().Be("genshin.setup-invalid");
        GenshinModuleFixture.ErrorMessage(run).Should().Contain("GenshinImpact.exe");
    }

    [Fact]
    public async Task TheLatestVersionSettingAvoidsTheHypRequest()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();
        await fixture.Ok("genshin", "setup", "--latest-version", "7.3.0");
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("7.1.0");
        check.AvailableVersion.Should().Be("7.3.0");
        check.Available.Should().BeTrue();
        check.Mandatory.Should().BeTrue();
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be("rl genshin update open");
        check.Detail.Should().Contain("pinned");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheHypBranchSuppliesTheAvailableVersion()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync();
        fixture.Http.Map(
            GenshinGame.Descriptor.GameBranchesUrl,
            """
            {
              "data": {
                "game_branches": [
                  {
                    "game": { "id": "gopR6Cufr3", "biz": "hk4e_global" },
                    "main": { "tag": "7.2.0", "package_id": "ScSYQBFhu9" }
                  }
                ]
              }
            }
            """);
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("7.1.0");
        check.AvailableVersion.Should().Be("7.2.0");
        update.RequiresCurrentVersion.Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle();
    }
}
