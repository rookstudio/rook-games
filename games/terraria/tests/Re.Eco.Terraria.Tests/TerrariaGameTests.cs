using System.Text.Json;
using FluentAssertions;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaGameTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task StatusDistinguishesInstalledFromBootstrapPending()
    {
        var game = Game(tmodLoader: true, terraria: true);
        var pending = await game.StatusAsync(default);

        pending.Bootstrap.Known.Should().BeTrue();
        pending.Bootstrap.Pending.Should().BeTrue();
        pending.TModLoaderPlayable.Should().BeFalse();
        pending.Next.Should().Contain("first launch bootstraps");
        pending.Target.Supported.Should().BeTrue();
        pending.Target.WorkshopHint.Should().Contain("first launch completes");

        var install = pending.TModLoader.InstallDirectory!;
        Directory.CreateDirectory(Path.Combine(install, "dotnet"));
        Directory.CreateDirectory(Path.Combine(install, "tModLoader-Logs"));
        await File.WriteAllTextAsync(
            Path.Combine(install, "tModLoader-Logs", "client.log"), "started");
        var ready = await game.StatusAsync(default);

        ready.Bootstrap.Pending.Should().BeFalse();
        ready.TModLoaderPlayable.Should().BeTrue();
        ready.Next.Should().Be("rl terraria play --allow-launch");
    }

    [Fact]
    public async Task LaunchRefusesASecondTModLoaderSession()
    {
        var (game, runner) = GameWithRunner(
            tmodLoader: true,
            terraria: true,
            isGameRunning: () => true);

        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Error.Should().Contain("already running");
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task LaunchRefusesAManagedTModLoaderSession()
    {
        var (game, runner) = GameWithRunner(
            tmodLoader: true,
            terraria: true,
            processes: new ManagedRuntimeQuery());

        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Error.Should().Contain("already running");
        runner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PlayIsAPreviewUntilLaunchIsAllowed()
    {
        var game = Game(tmodLoader: true, terraria: true);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: false, null, default);

        result.Preview.Should().BeTrue();
        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().BeNull();
        result.InstallCommand.Should().Be(
            "rl terraria play --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task PlayAsksSteamOnlyWhenBothAppsAreInstalled()
    {
        var (game, runner) = GameWithRunner(tmodLoader: true, terraria: true);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeTrue();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.ExternalHandoff);
        result.Steam.Should().NotBeNull();
        result.Steam!.ExitCode.Should().Be(0);
        runner.Requests.Should().ContainSingle()
            .Which.Arguments.Should().Contain("steam://run/1281930");
    }

    [Fact]
    public async Task TModLoaderWithoutVanillaIsRefusedWithTheInstallCommand()
    {
        var game = Game(tmodLoader: true, terraria: false);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Error.Should().Contain("vanilla Terraria");
        result.InstallCommand.Should().Be(
            "rl terraria install --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task RejectedSteamLaunchIsRefusedWithoutAnExitCode()
    {
        var (game, _) = GameWithRunner(
            tmodLoader: true, terraria: true, new RecordingRunner { Accept = false });
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Steam!.AwaitingSteam.Should().BeFalse();
        result.Steam.ExitCode.Should().BeNull();
        result.Error.Should().Contain("Steam did not start");
    }

    [Fact]
    public void LaunchOutcomeIsCarriedByTheTypedPayload()
    {
        var result = new TerrariaActionResult(
            true, false, TerrariaEdition.TModLoader, "play", null, null, null)
        {
            LaunchOutcome = TerrariaLaunchOutcome.ExternalHandoff,
        };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(
            result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        document.RootElement.GetProperty("launchOutcome").GetString()
            .Should().Be(TerrariaLaunchOutcome.ExternalHandoff);
        document.RootElement.TryGetProperty("exitCode", out _).Should().BeFalse(
            "a Steam handoff has no launcher-owned exit code");
    }

    [Fact]
    public async Task InstallIsAPreviewWithoutConsent()
    {
        var game = Game(tmodLoader: false, terraria: false);
        var result = await game.InstallAsync(
            TerrariaEdition.TModLoader, allowLaunch: false, default);

        result.Preview.Should().BeTrue();
        result.InstallCommand.Should().Be(
            "rl terraria install --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task StatusExposesTheSteamInstallState()
    {
        var game = Game(tmodLoader: true, terraria: true);
        var status = await game.StatusAsync(default);

        status.TModLoader.InstallState.Should().Be(SteamInstallState.Installed);
        status.TModLoader.StateFlags.Should().Be(4);
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Installed);
        status.Vanilla.StateFlags.Should().Be(4);
        status.ReadyToPlay.Should().BeTrue();
        status.SteamClient.Running.Should().BeFalse();
        status.SteamClient.Detail.Should().Contain("no pid file");
        status.SteamOwnership.Known.Should().BeFalse();
        status.SteamOwnership.Owned.Should().BeFalse();
    }

    [Fact]
    public async Task StatusExposesLastLoginWithoutClaimingOwnership()
    {
        Directory.CreateDirectory(Path.Combine(_root, "steam", "config"));
        await File.WriteAllTextAsync(
            Path.Combine(_root, "steam", "config", "loginusers.vdf"),
            """
            "users"
            {
                "76561198000000002"
                {
                    "AccountName" "newer"
                    "PersonaName" "Newer Player"
                    "Timestamp" "1795703946"
                }
            }
            """);
        var game = Game(tmodLoader: true, terraria: true);

        var status = await game.StatusAsync(default);

        status.SteamSession.Known.Should().BeTrue();
        status.SteamSession.AccountName.Should().BeNull("the product path does not read identity");
        status.SteamSession.PersonaName.Should().BeNull("the product path does not read identity");
        status.SteamSession.Detail.Should().Contain("identity is not read");
        status.SteamOwnership.Known.Should().BeFalse();
        status.SteamOwnership.Owned.Should().BeFalse();
    }

    [Fact]
    public async Task StatusReportsNotInstalledWhenTheManifestIsAbsent()
    {
        var game = Game(tmodLoader: false, terraria: true);
        var status = await game.StatusAsync(default);

        status.TModLoader.InstallState.Should().Be(SteamInstallState.NotInstalled);
        status.TModLoader.StateFlags.Should().Be(0);
        status.TModLoader.Installed.Should().BeFalse();
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Installed);
    }

    [Fact]
    public async Task StatusReportsUnavailableWhenSteamIsAbsent()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var discovery = SteamEnvironment.Describe(new SteamDiscoveryOptions(
            Home: Path.Combine(_root, "empty-home"),
            XdgDataHome: Path.Combine(_root, "empty-data")));
        var game = new TerrariaGame(
            layout,
            environment: null,
            steam: null,
            mods: new TerrariaMods(layout, environment: null, steam: null, catalog: null),
            discovery);

        var status = await game.StatusAsync(default);

        status.SteamFound.Should().BeFalse();
        status.Vanilla.InstallState.Should().Be(SteamInstallState.Unavailable);
        status.TModLoader.InstallState.Should().Be(SteamInstallState.Unavailable);
        status.ReadyToPlay.Should().BeFalse();
        status.Discovery.Should().NotBeNull();
        status.Discovery!.Searched.Should().NotBeEmpty();
        status.Discovery.Detail.Should().Contain("not found");
    }

    private TerrariaGame Game(bool tmodLoader, bool terraria) =>
        GameWithRunner(tmodLoader, terraria).Game;

    private (TerrariaGame Game, RecordingRunner Runner) GameWithRunner(
        bool tmodLoader,
        bool terraria,
        RecordingRunner? runner = null,
        Func<bool>? isGameRunning = null,
        IProcessQuery? processes = null)
    {
        var root = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        SteamTestRoot.WriteWrapper(root);
        if (terraria)
            WriteApp(root, 105600, "Terraria");
        if (tmodLoader)
            WriteApp(root, 1281930, "tModLoader");
        var environment = SteamEnvironment.Discover(
            [105600, 1281930],
            new SteamDiscoveryOptions(Root: root, Home: _root))!;
        runner ??= new RecordingRunner();
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = new TerrariaMods(
            layout, environment, new SteamClient(environment, runner), catalog: null);
        return (
            new TerrariaGame(
                layout,
                environment,
                new SteamClient(environment, runner),
                mods,
                isGameRunning: isGameRunning,
                processes: processes),
            runner);
    }

    private sealed class ManagedRuntimeQuery : IProcessQuery
    {
        public ProcessQueryResult Find(string processName) =>
            Find(new ProcessQuerySpec([processName]));

        public ProcessQueryResult Find(ProcessQuerySpec query)
        {
            var running = query.CommandLines?.Any(clause =>
                clause.ProcessNames.Contains("dotnet")
                && clause.Arguments.Contains("tModLoader.dll")) == true;
            return running
                ? new ProcessQueryResult(true, [88])
                : new ProcessQueryResult(false, []);
        }
    }

    private static void WriteApp(string root, uint id, string name)
    {
        var install = Path.Combine(root, "steamapps", "common", name);
        Directory.CreateDirectory(install);
        File.WriteAllText(
            Path.Combine(root, "steamapps", $"appmanifest_{id}.acf"),
            $$"""
            "AppState"
            {
                "name" "{{name}}"
                "StateFlags" "4"
                "installdir" "{{name}}"
            }
            """);
    }

    private sealed class RecordingRunner : ISteamCommandRunner
    {
        public List<SteamCommandSpec> Requests { get; } = [];

        public bool Accept { get; init; } = true;

        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            Requests.Add(spec);
            return Task.FromResult(Accept
                ? new SteamCommandResult(true, 0, string.Empty, string.Empty)
                : new SteamCommandResult(false, null, string.Empty, "Steam did not start."));
        }
    }
}
