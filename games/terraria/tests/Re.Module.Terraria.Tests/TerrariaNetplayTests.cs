using FluentAssertions;
using Re.Eco.Terraria;
using Re.Module.Sdk;
using Re.Steam;

namespace Re.Module.Terraria.Tests;

/// <summary>The netplay seam is driven through its shipping adapter with deterministic status and
/// launch delegates, so no Steam install or network is involved.</summary>
public sealed class TerrariaNetplayTests
{
    [Fact]
    public async Task DiscoveryReportsNoLanBeacon()
    {
        var harness = new Harness(Status());

        harness.Game.GameId.Should().Be("terraria");
        (await harness.Game.DiscoverHostAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task JoinStartsPreferredEditionWithDocumentedArguments()
    {
        var harness = new Harness(Status());

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        var launch = harness.Launches.Should().ContainSingle().Subject;
        launch.Edition.Should().Be(TerrariaEdition.TModLoader);
        launch.Arguments.Should().Equal("-join", "127.0.0.1", "-port", "7777");
    }

    [Theory]
    [InlineData("vanilla", TerrariaEdition.Vanilla)]
    [InlineData("Terraria", TerrariaEdition.Vanilla)]
    [InlineData("tmodloader", TerrariaEdition.TModLoader)]
    [InlineData("TML", TerrariaEdition.TModLoader)]
    public async Task ExplicitInstanceOverridesThePreferredEdition(
        string instance,
        TerrariaEdition expected)
    {
        // Default status prefers tModLoader, so the vanilla rows prove the override both ways.
        var harness = new Harness(Status());

        var result = await harness.Game.LaunchJoinAsync(
            instance, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        harness.Launches.Should().ContainSingle().Which.Edition.Should().Be(expected);
    }

    [Fact]
    public async Task WithoutInstanceFallsBackToThePreferredEdition()
    {
        var harness = new Harness(Status(tmodLoaderInstalled: false));

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        harness.Launches.Should().ContainSingle().Which.Edition.Should().Be(TerrariaEdition.Vanilla);
    }

    [Fact]
    public async Task UnknownInstanceRefusesBeforeLaunching()
    {
        var harness = new Harness(Status());

        var result = await harness.Game.LaunchJoinAsync(
            "forge", "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Contain("forge");
        result.Next.Should().Be("rl terraria play --allow-launch");
        harness.Launches.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingSteamRefusesWithAnActionableNextStep()
    {
        var harness = new Harness(Status(
            steamFound: false, vanillaInstalled: false, tmodLoaderInstalled: false));

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be(
            "Steam was not found. This game is supported only through Steam.");
        result.Next.Should().Be("Install Steam, then run: rl terraria status");
        harness.Launches.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingSelectedAppRefusesWithTheInstallCommand()
    {
        var harness = new Harness(Status(tmodLoaderInstalled: false, vanillaInstalled: false));

        var result = await harness.Game.LaunchJoinAsync(
            "vanilla", "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("Terraria is not installed in Steam.");
        result.Next.Should().Be("rl terraria install --edition vanilla --allow-launch");
        harness.Launches.Should().BeEmpty();
    }

    [Fact]
    public async Task TModLoaderWithoutVanillaRefuses()
    {
        var harness = new Harness(Status(vanillaInstalled: false));

        var result = await harness.Game.LaunchJoinAsync(
            "tmodloader", "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Contain("tModLoader needs the vanilla Terraria app files");
        result.Next.Should().Be("rl terraria install --edition tmodloader --allow-launch");
        harness.Launches.Should().BeEmpty();
    }

    [Fact]
    public async Task PendingBootstrapBlocksOnlyTheTModLoaderJoin()
    {
        var harness = new Harness(Status(bootstrapPending: true));

        var tmodLoader = await harness.Game.LaunchJoinAsync(
            "tmodloader", "127.0.0.1", 7777, null!, CancellationToken.None);

        tmodLoader.Started.Should().BeFalse();
        tmodLoader.Error.Should().Contain("runtime bootstrap");
        tmodLoader.Next.Should().Be("rl terraria play --edition tmodloader --allow-launch");
        harness.Launches.Should().BeEmpty();

        var vanilla = await harness.Game.LaunchJoinAsync(
            "vanilla", "127.0.0.1", 7777, null!, CancellationToken.None);

        vanilla.Started.Should().BeTrue();
        harness.Launches.Should().ContainSingle().Which.Edition.Should().Be(TerrariaEdition.Vanilla);
    }

    [Fact]
    public async Task SteamHandoffMapsToStarted()
    {
        var harness = new Harness(Status());

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Should().Be(new NetplayJoinResult(true));
    }

    [Fact]
    public async Task SteamRefusalMapsToErrorAndNext()
    {
        const string error = "tModLoader is already running. Close it before launching another session.";
        var harness = new Harness(Status())
        {
            Result = TerrariaActionResult.Refuse(
                TerrariaEdition.TModLoader, "play", error),
        };

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be(error);
        result.Next.Should().Be("rl terraria play --allow-launch");
    }

    [Fact]
    public async Task RefusalWithAnInstallCommandUsesItAsNext()
    {
        const string install = "rl terraria install --edition tmodloader --allow-launch";
        var harness = new Harness(Status())
        {
            Result = new TerrariaActionResult(
                false, false, TerrariaEdition.TModLoader, "play", install,
                "tModLoader is not installed in Steam.", null)
            {
                LaunchOutcome = TerrariaLaunchOutcome.Refused,
            },
        };

        var result = await harness.Game.LaunchJoinAsync(
            null, "127.0.0.1", 7777, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("tModLoader is not installed in Steam.");
        result.Next.Should().Be(install);
    }

    [Fact]
    public async Task ModuleRegistersTheAdapterForTerraria()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var registry = fixture.Host.Services.Find<NetplayGameRegistry>();
        registry.Should().NotBeNull();
        var adapter = registry!.Find("terraria");
        adapter.Should().NotBeNull().And.BeOfType<TerrariaNetplayGame>();
        (await adapter!.DiscoverHostAsync(CancellationToken.None)).Should().BeNull();
    }

    private static TerrariaStatus Status(
        bool steamFound = true,
        bool vanillaInstalled = true,
        bool tmodLoaderInstalled = true,
        bool bootstrapPending = false)
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(
            Path.GetTempPath(), "re-terraria-netplay", Guid.NewGuid().ToString("n")));
        return new TerrariaStatus(
            steamFound,
            steamFound ? "/steam" : null,
            SteamClientState.NotRunning("Steam is not running (test)."),
            SteamSessionState.Unknown("No test login."),
            SteamOwnershipState.Unknown,
            App(TerrariaEdition.Vanilla, vanillaInstalled),
            App(TerrariaEdition.TModLoader, tmodLoaderInstalled),
            layout,
            [])
        {
            Bootstrap = new TerrariaBootstrapState(true, bootstrapPending, "test bootstrap"),
        };
    }

    private static TerrariaApp App(TerrariaEdition edition, bool installed) =>
        new(
            edition,
            TerrariaSteam.AppId(edition),
            TerrariaSteam.DisplayName(edition),
            installed,
            installed ? $"/steam/{TerrariaGame.Token(edition)}" : null,
            installed ? "1" : null,
            null,
            installed ? "installed" : "not installed",
            0);

    private sealed class Harness
    {
        private readonly TerrariaStatus _status;

        public Harness(TerrariaStatus status)
        {
            _status = status;
            Game = new TerrariaNetplayGame(
                _ => Task.FromResult(_status),
                (edition, arguments, _) =>
                {
                    Launches.Add((edition, arguments));
                    return Task.FromResult(Result ?? Accepted(edition));
                });
        }

        public TerrariaActionResult? Result { get; set; }

        public List<(TerrariaEdition Edition, IReadOnlyList<string> Arguments)> Launches
        { get; } = [];

        public TerrariaNetplayGame Game { get; }

        private static TerrariaActionResult Accepted(TerrariaEdition edition) =>
            new(true, false, edition, "play", null, null, null)
            {
                LaunchOutcome = TerrariaLaunchOutcome.ExternalHandoff,
            };
    }
}
