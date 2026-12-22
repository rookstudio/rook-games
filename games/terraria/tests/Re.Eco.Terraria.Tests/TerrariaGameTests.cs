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
        var (game, handoff) = GameWithHandoff(
            tmodLoader: true,
            terraria: true,
            isGameRunning: () => true);

        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Error.Should().Contain("already running");
        handoff.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task LaunchRefusesAManagedTModLoaderSession()
    {
        var (game, handoff) = GameWithHandoff(
            tmodLoader: true,
            terraria: true,
            processes: new ManagedRuntimeQuery());

        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Error.Should().Contain("already running");
        handoff.Requests.Should().BeEmpty();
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
        var (game, handoff) = GameWithHandoff(tmodLoader: true, terraria: true);
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeTrue();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.ExternalHandoff);
        result.Steam.Should().NotBeNull();
        result.Steam!.AwaitingSteam.Should().BeTrue();
        result.Steam.ExitCode.Should().BeNull("a Steam handoff has no launcher-owned exit code");
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be("steam://run/1281930");
        request.Scheme.Should().Be("steam");
        request.Name.Should().Be(TerrariaSteamHandoff.SteamUriName);
        request.Arguments.Should().BeNull();
    }

    [Fact]
    public async Task LaunchWithArgumentsHandsOffTheStoreAppInvocation()
    {
        var (game, handoff) = GameWithHandoff(tmodLoader: true, terraria: true);

        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader,
            allowLaunch: true,
            ["-join", "127.0.0.1", "-port", "7777"],
            default);

        result.Accepted.Should().BeTrue();
        var request = handoff.Requests.Should().ContainSingle().Subject;
        Path.GetDirectoryName(request.Target).Should().Be(game.Environment!.Root);
        request.Target.Should().EndWith(
            OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh");
        request.Arguments.Should().Equal(
            "-applaunch", "1281930", "-join", "127.0.0.1", "-port", "7777");
        request.Name.Should().Be(TerrariaSteamHandoff.TModLoaderStoreAppName);
        request.Scheme.Should().BeNull();
    }

    [Fact]
    public async Task InstallWithConsentHandsOffBothSteamInstallUris()
    {
        var (game, handoff) = GameWithHandoff(tmodLoader: false, terraria: false);

        var result = await game.InstallAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, default);

        result.Accepted.Should().BeTrue();
        result.Preview.Should().BeFalse();
        result.Steam.Should().NotBeNull();
        result.Steam!.AwaitingSteam.Should().BeTrue();
        handoff.Requests.Select(request => request.Target)
            .Should().Equal("steam://install/105600", "steam://install/1281930");
        handoff.Requests.Should().OnlyContain(request =>
            request.Scheme == "steam"
            && request.Name == TerrariaSteamHandoff.SteamUriName
            && request.Arguments == null);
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
        var (game, handoff) = GameWithHandoff(
            tmodLoader: true,
            terraria: true,
            handoff: new FakeExternalHandoff
            {
                Accept = false,
                Error = "Steam did not start.",
            });
        var result = await game.LaunchAsync(
            TerrariaEdition.TModLoader, allowLaunch: true, null, default);

        result.Accepted.Should().BeFalse();
        result.LaunchOutcome.Should().Be(TerrariaLaunchOutcome.Refused);
        result.Steam!.AwaitingSteam.Should().BeFalse();
        result.Steam.ExitCode.Should().BeNull();
        result.Error.Should().Contain("Steam did not start");
        handoff.Requests.Should().ContainSingle()
            .Which.Target.Should().Be("steam://run/1281930");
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
        status.SteamClient.Detail.Should().Contain("not running");
        status.SteamOwnership.Known.Should().BeFalse();
        status.SteamOwnership.Owned.Should().BeFalse();
    }

    [Fact]
    public async Task StatusClientStateUsesTheHostProcessQuery()
    {
        var processes = new StubProcessQuery().Running("steam", 55);
        var (game, _) = GameWithHandoff(
            tmodLoader: true, terraria: true, processes: processes);

        var status = await game.StatusAsync(default);

        status.SteamClient.Running.Should().BeTrue();
        status.SteamClient.Pid.Should().Be(55);
        status.SteamClient.Detail.Should().Contain("55");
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
            handoff: null,
            mods: new TerrariaMods(layout, environment: null, handoff: null, catalog: null),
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
        GameWithHandoff(tmodLoader, terraria).Game;

    private (TerrariaGame Game, FakeExternalHandoff Handoff) GameWithHandoff(
        bool tmodLoader,
        bool terraria,
        FakeExternalHandoff? handoff = null,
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
        handoff ??= new FakeExternalHandoff();
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        var mods = new TerrariaMods(layout, environment, handoff, catalog: null);
        return (
            new TerrariaGame(
                layout,
                environment,
                handoff,
                mods,
                isGameRunning: isGameRunning,
                processes: processes ?? new StubProcessQuery()),
            handoff);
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

}
