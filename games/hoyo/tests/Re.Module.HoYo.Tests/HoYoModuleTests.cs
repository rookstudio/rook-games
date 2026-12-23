using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.HoYo.Tests;

/// <summary>Shared module contract tests for the unified HoYo module from one game profile.</summary>
public abstract class HoYoModuleTests
{
    protected abstract HoYoModuleTestProfile Profile { get; }

    private string[] ExpectedExternalStores =>
        Profile.HasSteam ? ["hoyoplay", "steam"] : ["hoyoplay"];

    private string[] ExpectedRoutes =>
    [
        $"re.product/{Profile.ModuleId}.play",
        $"re.product/{Profile.ModuleId}.setup",
        $"re.product/{Profile.ModuleId}.status",
        $"re.product/{Profile.ModuleId}.update.open",
    ];

    [Fact]
    public async Task ConformanceSeesOneGameAndEveryDeclaredRoute()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);

        var report = ModuleConformance.Inspect(
            Profile.CreateModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be(Profile.ModulePackageId);
        var commandIds = report.Commands
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();
        commandIds.Should().HaveCount(HoYoModuleTestProfile.AllRoots.Length * 4);
        commandIds.Should().OnlyHaveUniqueItems();
        commandIds.Should().OnlyContain(id =>
            HoYoModuleTestProfile.AllRoots.Any(root =>
                id.StartsWith($"re.product/{root}.", StringComparison.Ordinal)));

        var hostRoutes = fixture.Host.Commands.Select(command => command.Route).ToArray();
        hostRoutes.Should().HaveCount(HoYoModuleTestProfile.AllRoots.Length * 4);
        hostRoutes.Should().OnlyHaveUniqueItems();
        hostRoutes.Should().BeEquivalentTo(commandIds);
        foreach (var root in HoYoModuleTestProfile.AllRoots)
        {
            hostRoutes.Where(route =>
                    route.StartsWith($"re.product/{root}.", StringComparison.Ordinal))
                .Should().HaveCount(4, $"the {root} command root publishes four routes");
        }
        hostRoutes.Where(route =>
                route.StartsWith($"re.product/{Profile.ModuleId}.", StringComparison.Ordinal))
            .Should().BeEquivalentTo(ExpectedRoutes);
        fixture.Host.Games.Should().HaveCount(HoYoModuleTestProfile.AllEcosystems.Length);
        fixture.Host.Games.Select(game => game.Id)
            .Should().BeEquivalentTo(HoYoModuleTestProfile.AllEcosystems);
        fixture.Host.Games.Should().ContainSingle(game => game.Id == Profile.EcosystemId);
    }

    [Fact]
    public async Task StatusReadsLocalFactsWithoutNetwork()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);

        var run = await fixture.Ok("--json", Profile.ModuleId, "status");

        var payload = HoYoModuleFixture.Payload(run);
        payload.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
        payload.GetProperty("version").GetString().Should().Be(Profile.DefaultVersion);
        payload.GetProperty("branch").GetString().Should().Be(Profile.BranchGameId);
        payload.GetProperty("source").GetString().Should().Be("default");
        payload.GetProperty("steamInstall").GetBoolean().Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("status is a local read");
    }

    [Fact]
    public async Task SetupPersistsAValidatedExplicitRoot()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var alternate = Path.Combine(fixture.Root, "alternate-game");
        fixture.WriteInstall(alternate, version: Profile.SetupAlternateVersion);

        var run = await fixture.Ok(
            "--json", Profile.ModuleId, "setup", "--game-dir", alternate);

        var payload = HoYoModuleFixture.Payload(run);
        payload.GetProperty("gameDirectory").GetString().Should().Be(alternate);
        payload.GetProperty("ready").GetBoolean().Should().BeTrue();
        payload.GetProperty("version").GetString().Should().Be(Profile.SetupAlternateVersion);

        var status = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "status"));
        status.GetProperty("installation").GetString().Should().Be(alternate);
        status.GetProperty("source").GetString().Should().Be("explicit");

        await fixture.Ok("--json", Profile.ModuleId, "setup", "--clear");
        var cleared = HoYoModuleFixture.Payload(
            await fixture.Ok("--json", Profile.ModuleId, "status"));
        cleared.GetProperty("installation").GetString().Should().Be(fixture.GameRoot);
    }

    [Fact]
    public async Task SetupRejectsADirectoryThatIsNotAnInstall()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var empty = Path.Combine(fixture.Root, "not-a-game");
        Directory.CreateDirectory(empty);

        var run = await fixture.Fails(
            "--json", Profile.ModuleId, "setup", "--game-dir", empty);

        HoYoModuleFixture.ErrorCode(run).Should().Be($"{Profile.ModuleId}.setup-invalid");
        HoYoModuleFixture.ErrorMessage(run).Should().Contain(Profile.ExecutableName);
    }

    [Fact]
    public async Task TheLatestVersionSettingAvoidsTheHypRequest()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        await fixture.Ok(Profile.ModuleId, "setup", "--latest-version", Profile.LatestVersion);
        var update = fixture.Host.Games.Single(game => game.Id == Profile.EcosystemId)
            .Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.AvailableVersion.Should().Be(Profile.LatestVersion);
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be(
            $"rl {Profile.ModuleId} update open --allow-launch");
        if (Profile.AssertsPinnedUpdateFacts)
        {
            check.InstalledVersion.Should().Be(Profile.DefaultVersion);
            check.Available.Should().BeTrue();
            check.Mandatory.Should().BeTrue();
            check.Detail.Should().Contain("pinned");
        }
        fixture.Http.Requests.Should().BeEmpty();
    }

    protected void AssertCommandRoot()
    {
        var module = Profile.CreateModule();

        module.Id.Should().Be(Profile.ModulePackageId);
        module.Groups.Select(group => group.Name)
            .Should().BeEquivalentTo(HoYoModuleTestProfile.AllRoots);
        module.Groups.Should().Contain(
            group => group.Name == Profile.ModuleId && group.Rank == Profile.GroupRank);
    }

    protected void AssertProductNamespace()
    {
        var commands = Profile.ModuleType.Assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CommandAttribute>())
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!.Id)
            .ToArray();

        commands.Should().HaveCount(HoYoModuleTestProfile.AllRoots.Length * 4);
        commands.Should().OnlyHaveUniqueItems();
        commands.Should().OnlyContain(id =>
            HoYoModuleTestProfile.AllRoots.Any(root =>
                id.StartsWith($"re.product/{root}.", StringComparison.Ordinal)));
        foreach (var root in HoYoModuleTestProfile.AllRoots)
        {
            commands.Where(id =>
                    id.StartsWith($"re.product/{root}.", StringComparison.Ordinal))
                .Should().HaveCount(4, $"the {root} command root publishes four routes");
        }
        commands.Where(id =>
                id.StartsWith($"re.product/{Profile.ModuleId}.", StringComparison.Ordinal))
            .Should().BeEquivalentTo(ExpectedRoutes);
    }

    protected async Task AssertGameStatusAsync()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        var game = fixture.Host.Games.Single(item => item.Id == Profile.EcosystemId);

        var status = await game.InspectAsync();

        status.Id.Should().Be(Profile.EcosystemId);
        status.DisplayName.Should().Be(Profile.DisplayName);
        status.Ready.Should().BeTrue();
        status.Steps.Should().HaveCount(4);
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.Capabilities.ExternalStores.Should().Equal(ExpectedExternalStores);
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeFalse(Profile.SupervisesProcessReason);
        status.Capabilities.RequiresCurrentVersion.Should().BeTrue();
        status.OwningStore.Should().Be("hoyoplay");
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be("game");
        if (Profile.HasSteam)
        {
            status.ExternalIdentity.Should().Be(new GameExternalIdentity(
                "steam-app", Profile.Descriptor.SteamAppId!));
        }
        else
        {
            status.ExternalIdentity.Should().BeNull(Profile.ExternalIdentityNullReason);
        }
        game.Should().BeAssignableTo<IExternalStoreGame>()
            .Which.ExternalStores.Should().Equal(ExpectedExternalStores);
        var update = game.Should().BeAssignableTo<IGameUpdate>();
        if (Profile.AssertsGameUpdateRequiresCurrentVersion)
            update.Which.RequiresCurrentVersion.Should().BeTrue();
        game.Should().BeAssignableTo<IGameVerify>();
        game.Should().BeAssignableTo<IDiagnostics>();
        game.Should().BeAssignableTo<ICaptureSource>();
    }

    protected async Task AssertHypBranchSuppliesTheAvailableVersionAsync()
    {
        await using var fixture = await HoYoModuleFixture.StartAsync(Profile);
        fixture.Http.Map(
            Profile.Descriptor.GameBranchesUrl,
            $$"""
            {
              "data": {
                "game_branches": [
                  {
                    "game": { "id": "{{Profile.BranchGameId}}", "biz": "{{Profile.BranchBiz}}" },
                    "main": { "tag": "{{Profile.SetupAlternateVersion}}", "package_id": "{{Profile.BranchPackageId}}" }
                  }
                ]
              }
            }
            """);
        var update = fixture.Host.Games.Single(game => game.Id == Profile.EcosystemId)
            .Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be(Profile.DefaultVersion);
        check.AvailableVersion.Should().Be(Profile.SetupAlternateVersion);
        update.RequiresCurrentVersion.Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle();
    }
}
