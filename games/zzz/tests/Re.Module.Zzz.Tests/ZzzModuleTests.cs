using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/zzz.play",
        "re.product/zzz.setup",
        "re.product/zzz.status",
        "re.product/zzz.update.open",
    ];

    [Fact]
    public void DeclaresTheZzzCommandRoot()
    {
        var module = new ZzzModule();

        module.Id.Should().Be("zzz");
        module.Groups.Should().ContainSingle(group => group.Name == "zzz");
    }

    [Fact]
    public async Task ConformanceSeesOneGameAndEveryDeclaredRoute()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new ZzzModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("zzz");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
        fixture.Host.Games.Should().ContainSingle()
            .Which.Should().Match<IGameStatus>(game => game.Id == "eco:zzz");
    }

    [Fact]
    public void EveryCommandUsesTheZzzProductNamespace()
    {
        var commands = typeof(ZzzModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();

        commands.Should().NotBeEmpty();
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id =>
            id.StartsWith("re.product/zzz.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StatusReadsLocalFactsWithoutNetwork()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "zzz", "status");

        ZzzModuleFixture.PayloadType(run).Should().Be("HoYoStatusView");
        var payload = ZzzModuleFixture.Payload(run);
        payload.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
        payload.GetProperty("version").GetString().Should().Be("3.3.0");
        payload.GetProperty("branch").GetString().Should().Be("U5hbdsT9W7");
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("steamInstall").GetBoolean().Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("status is a local read");
    }

    [Fact]
    public async Task GameStatusPublishesTheMandatoryHoyoCapability()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.Id.Should().Be("eco:zzz");
        status.DisplayName.Should().Be("Zenless Zone Zero");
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
        status.ExternalIdentity.Should().BeNull("Zenless Zone Zero declares no Steam app id");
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
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var alternate = Path.Combine(fixture.Root, "alternate-game");
        fixture.WriteInstall(alternate, version: "3.4.0");

        var run = await fixture.Ok("--json", "zzz", "setup", "--game-dir", alternate);

        var payload = ZzzModuleFixture.Payload(run);
        payload.GetProperty("gameDirectory").GetString().Should().Be(alternate);
        payload.GetProperty("ready").GetBoolean().Should().BeTrue();
        payload.GetProperty("version").GetString().Should().Be("3.4.0");

        var status = ZzzModuleFixture.Payload(await fixture.Ok("--json", "zzz", "status"));
        status.GetProperty("installation").GetString().Should().Be(alternate);
        status.GetProperty("source").GetString().Should().Be("explicit");

        await fixture.Ok("--json", "zzz", "setup", "--clear");
        var cleared = ZzzModuleFixture.Payload(await fixture.Ok("--json", "zzz", "status"));
        cleared.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
    }

    [Fact]
    public async Task SetupRejectsADirectoryThatIsNotAnInstall()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        var empty = Path.Combine(fixture.Root, "not-a-game");
        Directory.CreateDirectory(empty);

        var run = await fixture.Fails("--json", "zzz", "setup", "--game-dir", empty);

        ZzzModuleFixture.ErrorCode(run).Should().Be("zzz.setup-invalid");
        ZzzModuleFixture.ErrorMessage(run).Should().Contain("ZenlessZoneZero.exe");
    }

    [Fact]
    public async Task TheLatestVersionSettingAvoidsTheHypRequest()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        await fixture.Ok("zzz", "setup", "--latest-version", "3.5.0");
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("3.3.0");
        check.AvailableVersion.Should().Be("3.5.0");
        check.Available.Should().BeTrue();
        check.Mandatory.Should().BeTrue();
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be("rl zzz update open");
        check.Detail.Should().Contain("pinned");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheHypBranchSuppliesTheAvailableVersion()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync();
        fixture.Http.Map(
            ZzzGame.Descriptor.GameBranchesUrl,
            """
            {
              "data": {
                "game_branches": [
                  {
                    "game": { "id": "U5hbdsT9W7", "biz": "nap_global" },
                    "main": { "tag": "3.4.0", "package_id": "qsoIbfMm4x" }
                  }
                ]
              }
            }
            """);
        var update = fixture.Host.Games.Single().Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("3.3.0");
        check.AvailableVersion.Should().Be("3.4.0");
        update.RequiresCurrentVersion.Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle();
    }
}
