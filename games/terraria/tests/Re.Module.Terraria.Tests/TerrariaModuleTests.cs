using System.Net;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Eco.Terraria;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Product.Sharing;
using Re.Steam;

namespace Re.Module.Terraria.Tests;

/// <summary>The product module must conform as a game, declare the exact command surface, and run
/// every use case through the real host, parser, dispatcher and product adapters with typed
/// payloads. Only Steam, the catalog HTTP endpoint and the process table are substituted.</summary>
public sealed class TerrariaModuleTests
{
    [Fact]
    public void SandboxGrantsDeclareStorageRootsOriginAndLaunchables()
    {
        var directory = Path.GetDirectoryName(typeof(TerrariaModule).Assembly.Location)!;
        var grantsPath = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(grantsPath).Should().BeTrue(
            "the module output must copy sandbox.grants.json");

        ModuleSandboxGrants.TryParse(File.ReadAllText(grantsPath), out var grants, out var error)
            .Should().BeTrue(error);
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.State[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.Cache[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Roots.Select(root => (root.Name, root.Role, root.Access, root.Optional))
            .Should().BeEquivalentTo(new[]
            {
                ("terraria-data", "user-config", "write", true),
                ("relib-steam-root", "library", "read", true),
                ("steam-root", "library", "read", true),
            });
        parsed.Origins.Select(origin => (origin.Host, origin.Port, origin.PathPrefix))
            .Should().Equal(("tmlapis.le0n.dev", 443, "/1.4"));
        parsed.Launchables.Select(grant => (
                grant.Name,
                grant.Target,
                grant.Schemes is null ? null : string.Join(",", grant.Schemes)))
            .Should().Equal(
                ("terraria-vanilla-steam", "store-app", (string?)null),
                ("terraria-tmodloader-steam", "store-app", (string?)null),
                ("steam-uri", "external-uri", "steam"));

        var manifestPath = Path.Combine(directory, "module.json");
        File.Exists(manifestPath).Should().BeTrue("the module output must copy module.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var settings = manifest.RootElement.GetProperty("settings").EnumerateArray()
            .Select(setting => setting.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        settings.Should().Contain(["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_TERRARIA_DATA"]);
        foreach (var root in parsed.Roots)
        {
            var setting = root.Name.StartsWith("relib-", StringComparison.Ordinal)
                ? "RELIB_" + root.Name[6..].Replace('-', '_').ToUpperInvariant()
                : "RL_" + root.Name.Replace('-', '_').ToUpperInvariant();
            settings.Should().Contain(setting,
                $"root grant '{root.Name}' must resolve from a declared manifest setting");
        }
    }
    [Fact]
    public async Task BackupDeclaresWorldsPlayersModsAndExcludesLogs()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        var worlds = fixture.Layout.Worlds;
        var logs = Path.Combine(fixture.Layout.DataRoot, "tModLoader-Logs");
        Directory.CreateDirectory(worlds);
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(worlds, "Home.wld"), "world");
        File.WriteAllText(Path.Combine(logs, "client.log"), "log");
        fixture.WriteLocalMod("Example");

        var backup = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IBackupGame>().Subject;
        var set = (await backup.DescribeBackupAsync()).Should().ContainSingle().Subject;

        set.Id.Should().Be("state");
        set.Root.Should().Be(fixture.Layout.DataRoot);
        set.Items.Should().Contain(item =>
            item.SourcePath == worlds
            && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().Contain(item =>
            item.SourcePath == logs
            && item.Class == BackupContentClass.Excluded);
    }

    [Fact]
    public async Task PassesGameConformanceAndDeclaresEveryRoute()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new TerrariaModule(), fixture.Host.Services, ModuleKind.Game);
        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("terraria");

        var declared = typeof(TerrariaProductPlugin).Assembly.GetTypes()
            .Where(type => !type.IsAbstract)
            .Select(type => (
                Type: type,
                Attribute: type.GetCustomAttribute<CommandAttribute>()))
            .Where(item => item.Attribute is not null)
            .ToArray();
        declared.Should().NotBeEmpty();
        declared.Select(item => item.Attribute!.Id).Should().OnlyHaveUniqueItems();
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(declared.Select(item => item.Attribute!.Id));
        fixture.Host.Commands.Should().HaveCount(declared.Length);
        fixture.Host.Games.Should().ContainSingle()
            .Which.Id.Should().Be(TerrariaGameStatus.EcosystemId);
        fixture.Host.DoctorProbes.Should().ContainSingle()
            .Which.Id.Should().Be("terraria.steam");
        fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier).Should().NotBeNull();
        fixture.Host.DaemonKinds.Should().BeEmpty("Terraria runs no supervised work");

        foreach (var (type, attribute) in declared)
        {
            var payload = type.GetCustomAttribute<PayloadAttribute>();
            if (payload is null)
                continue;
            fixture.Host.Commands.Single(command => command.Route == attribute!.Id)
                .Declaration.PayloadType.Should().Be(payload.PayloadType.Name, attribute!.Id);
        }
    }

    [Fact]
    public async Task StatusPublishesTypedNextWithoutInventingAnIdentity()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);

        var status = await fixture.Host.Games.Should().ContainSingle().Subject.InspectAsync();

        status.SelectedIdentity.Should().BeNull(
            "the Steam persona is not a launcher account or offline profile");
        status.OwningStore.Should().Be("steam");
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be(ModuleKinds.Game);
        status.ExternalIdentity.Should().Be(new GameExternalIdentity(
            SteamIdentity.AppKind, "105600"));
        status.Capabilities.HasMods.Should().BeTrue();
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeFalse(
            "Steam owns the process and its exit");
        status.Capabilities.ExternalStores.Should().Equal("steam");
        status.Capabilities.ManagesInstall.Should().BeFalse();
        fixture.Host.Games.Single()
            .Should().BeAssignableTo<IExternalStoreGame>()
            .Which.ExternalStores.Should().Equal("steam");
        status.Next.Should().Be("rl terraria play --allow-launch");
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("terraria play");
        status.NextCommand!.Arguments.Should().Equal("--allow-launch");
        var vanilla = status.Targets.Single(t => t.Id == "vanilla");
        vanilla.Facts["launch.subject"].Should().Be("105600");
        vanilla.HasCapability(GameTargetCapabilities.Content).Should().BeFalse();
        var target = status.Targets.Single(t => t.Active);
        target.Facts["launch.subject"].Should().Be("1281930");
        foreach (var edition in status.Targets)
        {
            var preview = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget(edition.Facts["launch.subject"], edition.Facts["launch.kind"])));
            preview.Refusal.Should().BeNull();
            preview.Preview!.Description.Arguments.Should().Equal("steam://run/" + edition.Facts["launch.subject"]);
        }
        target.HasCapability(GameTargetCapabilities.Launch).Should().BeTrue();
        target.Id.Should().Be("install");
        target.Kind.Should().Be(GameTargetKind.Global);
        target.HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
        target.HasCapability(GameTargetCapabilities.Content).Should().BeTrue();
        target.HasCapability(GameTargetCapabilities.Backup).Should().BeTrue();
        target.Rules.AllowsAutoApply.Should().BeFalse();
    }

    [Fact]
    public async Task TypedNextTracksInstallBootstrapAndMissingSteam()
    {
        await using (var install = await TerrariaModuleFixture.StartAsync(appsInstalled: false))
        {
            var status = await install.Host.Games.Single().InspectAsync();
            status.NextCommand.Should().NotBeNull();
            status.NextCommand!.Route.Should().Be("terraria install");
            status.NextCommand!.Arguments.Should()
                .Equal("--edition", "tmodloader", "--allow-launch");
        }

        await using (var pending = await TerrariaModuleFixture.StartAsync())
        {
            var status = await pending.Host.Games.Single().InspectAsync();
            status.Next.Should().Contain("first launch bootstraps");
            status.NextCommand.Should().NotBeNull();
            status.NextCommand!.Route.Should().Be("terraria play");
            status.NextCommand!.Arguments.Should()
                .Equal("--edition", "tmodloader", "--allow-launch");
        }

        await using (var noSteam = await TerrariaModuleFixture.StartAsync(withSteam: false))
        {
            var status = await noSteam.Host.Games.Single().InspectAsync();
            status.Next.Should().StartWith("Install Steam");
            status.NextCommand.Should().BeNull(
                "no launcher command can install Steam");
        }
    }

    [Fact]
    public async Task StatusWithoutSteamIsLocalTypedAndNamesTheMissingClient()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var run = await fixture.Ok("--json", "terraria", "status");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("steamFound").GetBoolean().Should().BeFalse();
        payload.GetProperty("vanilla").GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("tModLoader").GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().StartWith("Install Steam");
        payload.GetProperty("layout").GetProperty("dataRoot").GetString()
            .Should().Be(fixture.Layout.DataRoot);
        fixture.Http.Requests.Should().Be(0, "status is a local read");

        var probe = fixture.Host.DoctorProbes.Should().ContainSingle().Subject;
        var findings = await probe.InspectAsync();
        findings.Should().ContainSingle(finding =>
            finding.Code == TerrariaDoctorProbe.SteamMissing);
    }

    [Fact]
    public async Task StatusDiscoversEveryLibraryAndReportsWorkshopMods()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);
        fixture.WriteWorkshopMod(2562953970, "CalamityMod", "2.0.3");
        fixture.WriteEnabled("CalamityMod");

        var run = await fixture.Ok("--json", "terraria", "status");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("steamFound").GetBoolean().Should().BeTrue();
        payload.GetProperty("steamRoot").GetString().Should().Be(fixture.SteamRoot);
        payload.GetProperty("discovery").GetProperty("libraries").GetArrayLength().Should().Be(2);
        payload.GetProperty("tModLoader").GetProperty("installed").GetBoolean().Should().BeTrue();
        payload.GetProperty("bootstrap").GetProperty("pending").GetBoolean().Should().BeFalse();
        payload.GetProperty("tModLoaderPlayable").GetBoolean().Should().BeTrue();
        payload.GetProperty("next").GetString().Should().Be("rl terraria play --allow-launch");

        var mod = payload.GetProperty("mods").EnumerateArray().Should().ContainSingle().Subject;
        mod.GetProperty("name").GetString().Should().Be("CalamityMod");
        mod.GetProperty("source").GetString().Should().Be("workshop");
        mod.GetProperty("enabled").GetBoolean().Should().BeTrue();
        mod.GetProperty("workshopId").GetUInt64().Should().Be(2562953970);
    }

    [Fact]
    public async Task InjectedLayoutWinsOverADiscoveredSteamBetaBranch()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(
            tmodLoaderBetaKey: "preview-v2026.1");

        fixture.Layout.TModLoaderRoot.Should().Be(
            Path.Combine(fixture.Layout.DataRoot, "tModLoader"));
        fixture.Layout.BetaKey.Should().BeNull();
        var run = await fixture.Ok("--json", "terraria", "status");
        var layout = TerrariaModuleFixture.Payload(run.StandardOutput)
            .GetProperty("layout");
        layout.GetProperty("tModLoaderRoot").GetString().Should().Be(
            fixture.Layout.TModLoaderRoot);
    }

    [Fact]
    public async Task StatusAndDoctorReportAPendingFirstLaunchBootstrap()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "terraria", "status");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("bootstrap").GetProperty("pending").GetBoolean().Should().BeTrue();
        payload.GetProperty("tModLoaderPlayable").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Contain("first launch bootstraps");

        var findings = await fixture.Host.DoctorProbes.Single().InspectAsync();
        findings.Should().Contain(finding =>
            finding.Code == TerrariaDoctorProbe.BootstrapPending);
    }

    [Fact]
    public async Task DoctorWarnsWhenTheSteamAppsAreMissing()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(appsInstalled: false);

        var findings = await fixture.Host.DoctorProbes.Single().InspectAsync();

        findings.Count(finding => finding.Code == TerrariaDoctorProbe.AppMissing)
            .Should().Be(2, "both the vanilla app and tModLoader are absent");
        findings.Should().Contain(finding =>
            finding.Code == TerrariaDoctorProbe.ModsDirectoryAbsent);
    }

    [Fact]
    public async Task PlayWithoutConsentIsAPreviewThatStartsNothing()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);

        var run = await fixture.Ok("--json", "terraria", "play");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("launchOutcome").ValueKind.Should().Be(JsonValueKind.Null);
        payload.GetProperty("installCommand").GetString()
            .Should().Be("rl terraria play --edition tmodloader --allow-launch");
        fixture.Http.Requests.Should().Be(0);
    }

    [Fact]
    public async Task PlayRefusesWithoutSteamWithATypedLaunchOutcome()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var run = await fixture.Fails(
            "--json", "terraria", "play", "--edition", "tmodloader", "--allow-launch");

        run.StandardError.Should().Contain("Steam was not found");
        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("launchOutcome").GetString().Should().Be("refused");
        fixture.Http.Requests.Should().Be(0);
    }

    [Fact]
    public async Task PlayRefusesASecondTModLoaderSessionBeforeHandoff()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);
        fixture.Processes.Set("tModLoader", 4242);

        var run = await fixture.Fails(
            "--json", "terraria", "play", "--edition", "tmodloader", "--allow-launch");

        run.StandardError.Should().Contain("already running");
        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("launchOutcome").GetString().Should().Be("refused");
        fixture.Http.Requests.Should().Be(0);
    }

    [Fact]
    public async Task PlayStopsWhenTheComposedLaunchGateBlocks()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance install"));
        await using var fixture = await TerrariaModuleFixture.StartAsync(
            bootstrapReady: true, launchGate: gate);

        var run = await fixture.Fails(
            "--json", "terraria", "play", "--edition", "tmodloader", "--allow-launch");

        var error = TerrariaModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString()
            .Should().Be("terraria.launch-blocked");
        error.GetProperty("message").GetString()
            .Should().Contain("could not be recovered")
            .And.NotContain("rl content status");
        TerrariaModuleFixture.Payload(run.StandardOutput)
            .GetProperty("installCommand").GetString()
            .Should().Be("rl content status --instance install");
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:terraria");
        gate.InstanceIds.Should().Equal(ContentInstanceIds.Single);
        fixture.Plays.Started.Should().BeEmpty(
            "the blocked gate must not hand the game to Steam");
    }

    [Fact]
    public async Task PlayLaunchesAndSurfacesWarningsWhenTheComposedLaunchGateAllows()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        await using var fixture = await TerrariaModuleFixture.StartAsync(
            bootstrapReady: true, launchGate: gate);

        var run = await fixture.Ok(
            "--json", "terraria", "play", "--edition", "tmodloader", "--allow-launch");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        payload.GetProperty("launchOutcome").GetString()
            .Should().Be("external-handoff");
        payload.GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(warning =>
                warning!.Contains("interrupted deployment was completed"));
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:terraria");
        gate.InstanceIds.Should().Equal(ContentInstanceIds.Single);
    }

    [Fact]
    public async Task PlayAcceptedHandoffStartsAnExternalPlayWatch()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);

        var run = await fixture.Ok(
            "--json", "terraria", "play", "--edition", "tmodloader", "--allow-launch");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        payload.GetProperty("launchOutcome").GetString().Should().Be("external-handoff");
        var watch = fixture.Plays.Started.Should().ContainSingle().Subject;
        watch.Start.GameId.Should().Be("eco:terraria");
        watch.Start.InstanceId.Should().Be(ContentInstanceIds.Single);
        watch.Start.InstanceName.Should().Be("tModLoader");
        watch.Start.Loader.Should().Be("tModLoader");
        watch.Start.Source.Should().Be(PlaySessionSources.External);
        watch.Start.Tracking.Should().Be(PlayTrackingModes.External);
        watch.Evidence.Names.Should().Contain("tModLoader");
    }

    [Fact]
    public async Task VanillaPlayAcceptedHandoffWatchesTheTerrariaProcess()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);

        var run = await fixture.Ok(
            "--json", "terraria", "play", "--edition", "vanilla", "--allow-launch");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        var watch = fixture.Plays.Started.Should().ContainSingle().Subject;
        watch.Start.InstanceName.Should().Be("Terraria");
        watch.Start.Loader.Should().BeNull();
        watch.Evidence.Names.Should().Contain("Terraria");
        watch.Evidence.CommandLines.Should().BeNull();
    }

    [Fact]
    public async Task InstallIsAPreviewUntilLaunchConsent()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(appsInstalled: false);

        var run = await fixture.Ok(
            "--json", "terraria", "install", "--edition", "tmodloader");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("installCommand").GetString()
            .Should().Be("rl terraria install --edition tmodloader --allow-launch");
    }

    [Fact]
    public async Task InstallWithoutSteamRefusesInsteadOfPretending()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var run = await fixture.Fails(
            "--json", "terraria", "install", "--allow-launch");

        run.StandardError.Should().Contain("Steam was not found");
        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("error").GetString().Should().Contain("Steam was not found");
    }

    [Fact]
    public async Task ModsInstallRequiresBothConsentsBeforeAnyNetworkRequest()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var without = await fixture.Fails("--json", "terraria", "mods", "install", "CalamityMod");

        without.StandardOutput.Should().Contain("--allow-sources")
            .And.Contain("--allow-launch");
        fixture.Http.Requests.Should().Be(0);

        var onlySources = await fixture.Fails(
            "--json", "terraria", "mods", "install", "CalamityMod", "--allow-sources");

        onlySources.StandardOutput.Should().Contain("missing --allow-launch");
        fixture.Http.Requests.Should().Be(0);
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task ModsInstallWithoutSteamRefusesBeforeResolvingTheCatalog()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var run = await fixture.Fails(
            "--json", "terraria", "mods", "install", "CalamityMod",
            "--allow-sources", "--allow-launch");

        run.StandardOutput.Should().Contain("Steam was not found");
        fixture.Http.Requests.Should().Be(0, "the refusal precedes catalog resolution");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task ModsListReportsLocalFilesAndSkipsUnsafeNames()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");
        fixture.WriteLocalMod(" bad");
        fixture.WriteEnabled("CalamityMod");

        var run = await fixture.Ok("--json", "terraria", "mods", "list");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        var mod = payload.GetProperty("mods").EnumerateArray().Should().ContainSingle().Subject;
        mod.GetProperty("name").GetString().Should().Be("CalamityMod");
        mod.GetProperty("source").GetString().Should().Be("local");
        mod.GetProperty("enabled").GetBoolean().Should().BeTrue();

        var issue = payload.GetProperty("issues").EnumerateArray().Should()
            .ContainSingle().Subject;
        issue.GetProperty("file").GetString().Should().EndWith(" bad.tmod");
        issue.GetProperty("reason").GetString().Should().Contain("whitespace");
    }

    [Fact]
    public async Task ModsSearchUsesTheCatalogAndLabelsItsSource()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "terraria", "mods", "search", "Calamity");

        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("source").GetString().Should().Be("network");
        var results = payload.GetProperty("mods").EnumerateArray().ToArray();
        results.Should().HaveCount(2, "both catalog entries contain the query");
        var mod = results.Single(item =>
            item.GetProperty("internalName").GetString() == "CalamityMod");
        mod.GetProperty("workshopId").GetUInt64().Should().Be(2562953970);
        mod.GetProperty("references").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("CalamityModMusic");
        fixture.Http.Paths.Should().ContainSingle()
            .Which.Should().EndWith("/list");
    }

    [Fact]
    public async Task ModsSearchSurfacesACatalogFailureInsteadOfInventingResults()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.Http.ListStatus = HttpStatusCode.InternalServerError;

        var run = await fixture.Fails("--json", "terraria", "mods", "search", "Calamity");

        run.StandardOutput.Should().Contain("500");
        fixture.Http.Requests.Should().Be(1);
    }

    [Fact]
    public async Task EnablingAnUnknownModFailsWithTheNextCommand()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var run = await fixture.Fails("--json", "terraria", "mods", "enable", "Nope");

        var error = TerrariaModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("terraria.mod.missing");
        error.GetProperty("message").GetString()
            .Should().Contain("tModLoader mod")
            .And.NotContain("rl terraria mods list");
        TerrariaModuleFixture.Payload(run.StandardOutput).GetProperty("next").GetString()
            .Should().Be("rl terraria mods list");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task ModSetEditsRefuseWhileTModLoaderIsRunning()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");
        fixture.Processes.Set("tModLoader", 771);

        var run = await fixture.Fails(
            "--json", "terraria", "mods", "enable", "CalamityMod");

        run.StandardError.Should().Contain("tModLoader is running");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task ModSetEditsRefuseWhileManagedTModLoaderIsRunning()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");
        fixture.Processes.SetCommandLine("dotnet", ["/opt/tModLoader/tModLoader.dll"], 772);

        var run = await fixture.Fails(
            "--json", "terraria", "mods", "enable", "CalamityMod");

        run.StandardError.Should().Contain("tModLoader is running");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task UnrelatedManagedRuntimeDoesNotRefuseModSetEdits()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");
        fixture.Processes.SetCommandLine("dotnet", ["/opt/tools/Other.dll"], 773);

        await fixture.Ok("terraria", "mods", "enable", "CalamityMod");

        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["CalamityMod"]));
    }

    [Fact]
    public async Task EnablingAndDisablingWritesEnabledJsonThroughTheKernel()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");

        var enabled = await fixture.Ok(
            "--json", "terraria", "mods", "enable", "CalamityMod");
        var enabledPayload = TerrariaModuleFixture.Payload(enabled.StandardOutput);
        enabledPayload.GetProperty("mod").GetString().Should().Be("CalamityMod");
        enabledPayload.GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["CalamityMod"]));

        var disabled = await fixture.Ok(
            "--json", "terraria", "mods", "disable", "CalamityMod");
        var disabledPayload = TerrariaModuleFixture.Payload(disabled.StandardOutput);
        disabledPayload.GetProperty("mod").GetString().Should().Be("CalamityMod");
        disabledPayload.GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render([]));
    }

    [Fact]
    public async Task AFailedKernelApplyReportsTheStepAndLeavesTheTargetUntouched()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("CalamityMod");
        Directory.CreateDirectory(fixture.Layout.Mods);
        // A directory at the file target makes the kernel write fail after its intent is recorded.
        Directory.CreateDirectory(fixture.Layout.EnabledFile);

        var run = await fixture.Fails(
            "--json", "terraria", "mods", "enable", "CalamityMod");

        run.StandardOutput.Should().Contain("was not written")
            .And.Contain("mods/enabled");
        Directory.Exists(fixture.Layout.EnabledFile).Should().BeTrue(
            "a failed apply must not half-replace the target");

        Directory.Delete(fixture.Layout.EnabledFile);
        await fixture.Ok("terraria", "mods", "enable", "CalamityMod");
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["CalamityMod"]));
    }

    [Fact]
    public async Task ShareCapturePinsModsAndRefusesAForeignTarget()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteWorkshopMod(2562953970, "CalamityMod", "2.0.3");
        fixture.WriteLocalMod("CalamityModMusic");
        fixture.WriteEnabled("CalamityMod");
        var share = fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier)!;

        var targets = await share.ListTargetsAsync();
        var target = targets.Should().ContainSingle().Subject;
        target.Id.Should().Be(TerrariaShareGame.TargetId);
        target.ContentCount.Should().Be(2);
        target.Detail.Should().Contain("1 of 2");

        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "My Mods", null, null, false));

        share.Should().BeAssignableTo<IShareGamePayloadContract>()
            .Which.PayloadContract.Should().Be(SharePayloadContract.Normalized);

        capture.Payload.Kind.Should().Be(TerrariaShareGame.PayloadKind);
        using var payload = JsonDocument.Parse(capture.Payload.Json);
        var mods = payload.RootElement.GetProperty("mods");
        mods.GetArrayLength().Should().Be(2);
        mods.EnumerateArray().Select(mod => mod.GetProperty("name").GetString())
            .Should().BeEquivalentTo("CalamityMod", "CalamityModMusic");
        mods.EnumerateArray().Any(mod => mod.TryGetProperty("path", out var ignored))
            .Should().BeFalse("a share payload names mods, never local paths");

        capture.Payload.References.Should().NotBeNull();
        var references = capture.Payload.References!;
        references.Should().HaveCount(2);
        capture.Manifest.Should().NotBeNull();
        var manifest = capture.Manifest!;
        manifest.Policy.Should().Be("exact");
        manifest.Entries.Select(entry => entry.Id).Should().Equal(
            references.Select(entry => entry.Id));
        manifest.Entries.Should().OnlyContain(entry => !entry.Required);
        var workshop = references.Single(entry => entry.Id == "workshop:2562953970");
        workshop.Name.Should().Be("CalamityMod");
        workshop.Kind.Should().Be(ShareContentKinds.Mod);
        workshop.Version.Should().Be("2.0.3");
        workshop.Provider.Should().Be("steam-workshop");
        workshop.ProjectId.Should().Be("2562953970");
        workshop.Required.Should().BeTrue();
        workshop.InstallHint.Should().Be(
            "rl terraria mods install 2562953970 --allow-sources --allow-launch");
        var local = references.Single(entry => entry.Id == "tmodloader:CalamityModMusic");
        local.Name.Should().Be("CalamityModMusic");
        local.Provider.Should().Be("local");
        local.ProjectId.Should().BeNull();
        local.InstallHint.Should().BeNull();
        local.Side.Should().BeNull("tModLoader does not expose per-mod side metadata");

        var foreign = new ShareLocalTarget(
            "eco:minecraft", "Minecraft", "instance", "Instance", null, "detail", 0);
        var refused = () => share.CaptureAsync(
            new ShareCaptureRequest(foreign, "x", null, null, false));

        (await refused.Should().ThrowAsync<ShareException>())
            .Which.Code.Should().Be(ShareCodes.ProfileNotFound);
    }

    [Fact]
    public async Task SharePreviewRefusesWhileTModLoaderRunsAndNamesMissingItems()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLocalMod("CalamityMod");
        fixture.WriteEnabled("CalamityMod");
        fixture.Processes.Set("tModLoader", 9001);
        var share = fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier)!;
        var profile = Profile(
            """{"mods":[{"name":"MissingMod","workshopId":42,"version":"1.0","enabled":true},{"name":"CalamityMod","workshopId":null,"version":"local","enabled":true}]}""");
        profile.Payload.References.Should().BeNull(
            "a v1 record written by an earlier build carries no normalized references");

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, TerrariaShareGame.TargetId, Replace: false));

        preview.Summary.Should().Contain("2 mods");
        preview.CanApply.Should().BeFalse();
        preview.Conflicts.Should().Contain(conflict => conflict.Contains("tModLoader is running"));
        preview.Steps.Should().Contain(step => step.Contains("Install 1 Workshop mods"));
        preview.Steps.Should().Contain(step => step.Contains("Enable 2 mods"));

        var foreignTarget = () => share.PreviewAsync(
            new SharePreviewRequest(profile, "instance", Replace: false));
        (await foreignTarget.Should().ThrowAsync<ShareException>())
            .Which.Code.Should().Be(ShareCodes.ProfileNotFound);
    }

    [Fact]
    public async Task SharePreviewReportsPerModAddUpdateAndKeepRows()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteWorkshopMod(2562953970, "CalamityMod", "2.0.3");
        fixture.WriteLocalMod("CalamityModMusic", "1.0.0");
        fixture.WriteEnabled("CalamityMod");
        var share = fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier)!;
        var profile = Profile(
            """
            {"mods":[
              {"name":"MissingMod","workshopId":42,"version":"1.0","enabled":true},
              {"name":"CalamityMod","workshopId":2562953970,"version":"2.0.3","enabled":false},
              {"name":"CalamityModMusic","workshopId":null,"version":"1.0.0","enabled":false}
            ]}
            """);

        var preview = await share.PreviewAsync(
            new SharePreviewRequest(profile, TerrariaShareGame.TargetId, Replace: false));

        var rows = preview.Files.ToDictionary(row => row.Id);
        rows["workshop:42"].Change.Should().Be(ShareFileChanges.Add);
        rows["workshop:2562953970"].Change.Should().Be(ShareFileChanges.Update);
        rows["tmodloader:CalamityModMusic"].Change.Should().Be(ShareFileChanges.Keep);
        rows.Values.Should().OnlyContain(row => !row.Required);
        rows["workshop:42"].Trusted.Should().BeTrue();
        rows["tmodloader:CalamityModMusic"].Trusted.Should().BeFalse();
    }

    [Fact]
    public async Task SelectionFiltersCapturedSetBeforeNetworkConsentAndApply()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        fixture.WriteLocalMod("Alpha");
        fixture.WriteLocalMod("Beta");
        fixture.WriteEnabled("Alpha", "Beta");
        var share = fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier)!;
        var target = (await share.ListTargetsAsync()).Should().ContainSingle().Subject;
        var capture = await share.CaptureAsync(
            new ShareCaptureRequest(target, "Both", null, null, false));
        var profile = Document(capture);

        var preview = await share.PreviewAsync(new SharePreviewRequest(
            profile, TerrariaShareGame.TargetId, Replace: false)
        {
            Exclude = ["TMODLOADER:BETA"],
        });
        preview.Summary.Should().Contain("1 mods");
        preview.Steps.Should().Contain(step => step.Contains("Enable 1 mods"));

        var skipped = await share.ApplyAsync(new ShareApplyRequest(
            profile, TerrariaShareGame.TargetId, false, true, false, false, false, null,
            Exclude: ["TMODLOADER:BETA"]));
        skipped.Succeeded.Should().BeTrue(skipped.Detail);
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["Alpha"]));

        var included = await share.ApplyAsync(new ShareApplyRequest(
            profile, TerrariaShareGame.TargetId, false, true, false, false, false, null,
            Include: ["tmodloader:alpha"]));
        included.Succeeded.Should().BeTrue(included.Detail);
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["Alpha"]));

        var withMissing = Profile(
            """
            {"mods":[
              {"name":"Alpha","workshopId":null,"version":"1.0.0","enabled":true},
              {"name":"MissingMod","workshopId":42,"version":"1.0","enabled":true}
            ]}
            """);
        var withoutMissing = await share.ApplyAsync(new ShareApplyRequest(
            withMissing, TerrariaShareGame.TargetId, false, true, false, false, false, null,
            Exclude: ["WORKSHOP:42"]));
        withoutMissing.Succeeded.Should().BeTrue(withoutMissing.Detail);

        var legacy = Profile(
            """{"mods":[{"name":"Alpha","workshopId":null,"version":"1.0.0","enabled":true}]}""");
        legacy.Payload.References.Should().BeNull();
        var applied = await share.ApplyAsync(new ShareApplyRequest(
            legacy, TerrariaShareGame.TargetId, false, true, false, false, false, null));
        applied.Succeeded.Should().BeTrue(applied.Detail);
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["Alpha"]));
    }

    private static ShareProfileDocument Document(ShareCapture capture) => new(
        SchemaVersion: 1,
        ProfileId: "terraria-captured",
        Name: capture.Payload.Kind,
        Description: null,
        Author: null,
        GameId: TerrariaShareGame.GameIdentifier,
        GameName: "Terraria",
        Revision: 1,
        RevisionId: "rev-captured",
        CreatedAt: DateTimeOffset.UnixEpoch,
        UpdatedAt: DateTimeOffset.UnixEpoch,
        Payload: capture.Payload,
        Attachments: capture.Attachments,
        Sources: capture.Sources,
        ApproximateBytes: capture.ApproximateBytes)
    {
        Manifest = capture.Manifest,
    };

    [Fact]
    public async Task ShareApplyRefusesWriteAndNetworkConsentBeforeTouchingTheFile()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        var share = fixture.Host.ShareGames.Find(TerrariaShareGame.GameIdentifier)!;
        var profile = Profile(
            """{"mods":[{"name":"MissingMod","workshopId":42,"version":"1.0","enabled":true}]}""");

        var noWrite = await share.ApplyAsync(new ShareApplyRequest(
            profile, TerrariaShareGame.TargetId,
            AllowNetwork: true, AllowWrite: false, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: null));

        noWrite.Succeeded.Should().BeFalse();
        noWrite.Detail.Should().Contain("not allowed");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();

        var noNetwork = await share.ApplyAsync(new ShareApplyRequest(
            profile, TerrariaShareGame.TargetId,
            AllowNetwork: false, AllowWrite: true, AllowUserData: false,
            Replace: false, Force: false, LocalTargetName: null));

        noNetwork.Succeeded.Should().BeFalse();
        noNetwork.Detail.Should().Contain("steam://");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task LocalWorldsStayInsideTheSaveRootAndRequireDestructiveConsent()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        var worlds = fixture.Layout.Worlds;
        Directory.CreateDirectory(worlds);
        await File.WriteAllTextAsync(Path.Combine(worlds, "Main.wld"), "world");

        var listed = await fixture.Ok("--json", "terraria", "worlds", "list");
        var listing = TerrariaModuleFixture.Payload(listed.StandardOutput);
        listing.GetProperty("kind").GetString().Should().Be("world");
        listing.GetProperty("files").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("name").GetString().Should().Be("Main");

        var renamed = await fixture.Ok(
            "--json", "terraria", "worlds", "rename", "Main", "--to", "Other");
        TerrariaModuleFixture.Payload(renamed.StandardOutput)
            .GetProperty("name").GetString().Should().Be("Other");
        File.Exists(Path.Combine(worlds, "Other.wld")).Should().BeTrue();

        var escape = await fixture.Fails(
            "terraria", "worlds", "rename", "Other", "--to", "../escape");
        escape.StandardOutput.Should().Contain("not a safe file name");
        File.Exists(Path.Combine(worlds, "Other.wld")).Should().BeTrue();
        File.Exists(Path.Combine(fixture.Layout.TModLoaderRoot, "escape.wld")).Should().BeFalse();

        var unconfirmed = await fixture.Fails(
            "--json", "terraria", "worlds", "delete", "Other");
        unconfirmed.StandardOutput.Should().Contain("--yes");
        var unconfirmedPayload = TerrariaModuleFixture.Payload(unconfirmed.StandardOutput);
        unconfirmedPayload.GetProperty("kind").GetString().Should().Be("world");
        unconfirmedPayload.GetProperty("name").GetString().Should().Be("Other");
        unconfirmedPayload.GetProperty("deleted").GetBoolean().Should().BeFalse();
        File.Exists(Path.Combine(worlds, "Other.wld")).Should().BeTrue();

        var deleted = await fixture.Ok(
            "--json", "terraria", "worlds", "delete", "Other", "--yes");
        var deletedPayload = TerrariaModuleFixture.Payload(deleted.StandardOutput);
        deletedPayload.GetProperty("kind").GetString().Should().Be("world");
        deletedPayload.GetProperty("name").GetString().Should().Be("Other");
        deletedPayload.GetProperty("deleted").GetBoolean().Should().BeTrue();
        File.Exists(Path.Combine(worlds, "Other.wld")).Should().BeFalse();
    }

    [Fact]
    public async Task ServerConfigurationIsRedactedAndNeverStarted()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        Directory.CreateDirectory(fixture.Layout.DataRoot);
        await File.WriteAllTextAsync(
            Path.Combine(fixture.Layout.DataRoot, "serverconfig.txt"),
            "world=Worlds/Main.wld\npass=super-secret\nport=7777\n");

        var config = await fixture.Ok("--json", "terraria", "server", "config");

        var payload = TerrariaModuleFixture.Payload(config.StandardOutput);
        payload.GetProperty("hasWorld").GetBoolean().Should().BeTrue();
        var values = payload.GetProperty("values");
        values.GetProperty("world").GetString().Should().Be("Worlds/Main.wld");
        values.GetProperty("pass").GetString().Should().Be("<redacted>");
        payload.GetProperty("warnings").GetArrayLength().Should().Be(0);
        config.StandardOutput.Should().NotContain("super-secret");

        var command = await fixture.Fails("--json", "terraria", "server", "command");
        command.StandardOutput.Should().Contain("server entrypoint was not found");
    }

    [Fact]
    public async Task ServerCommandAndLogsExposeTypedPayloads()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(bootstrapReady: true);
        var install = Path.Combine(fixture.SteamRoot, "steamapps", "common", "tModLoader");
        var script = Path.Combine(
            install,
            OperatingSystem.IsWindows()
                ? "start-tModLoaderServer.bat"
                : "start-tModLoaderServer.sh");
        await File.WriteAllTextAsync(script, string.Empty);
        fixture.WriteLog("client.log", "line one\nline two\nline three\n");

        var command = await fixture.Ok("--json", "terraria", "server", "command");
        var commandPayload = TerrariaModuleFixture.Payload(command.StandardOutput);
        commandPayload.GetProperty("command").GetString().Should().Be(script);
        commandPayload.GetProperty("workingDirectory").GetString().Should().Be(install);

        var logs = await fixture.Ok("--json", "terraria", "logs", "--lines", "2");
        var logPayload = TerrariaModuleFixture.Payload(logs.StandardOutput);
        logPayload.GetProperty("lines").EnumerateArray().Select(line => line.GetString())
            .Should().Equal("line two", "line three");
    }

    [Fact]
    public async Task LocalPlayersAndModpackRoundTripExposeTypedPayloads()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        Directory.CreateDirectory(fixture.Layout.Players);
        await File.WriteAllTextAsync(Path.Combine(fixture.Layout.Players, "Alex.plr"), "player");

        var listed = await fixture.Ok("--json", "terraria", "players", "list");
        var listPayload = TerrariaModuleFixture.Payload(listed.StandardOutput);
        listPayload.GetProperty("kind").GetString().Should().Be("player");
        listPayload.GetProperty("files").EnumerateArray()
            .Should().ContainSingle().Which.GetProperty("name").GetString().Should().Be("Alex");

        var renamed = await fixture.Ok(
            "--json", "terraria", "players", "rename", "Alex", "--to", "Steve");
        TerrariaModuleFixture.Payload(renamed.StandardOutput)
            .GetProperty("name").GetString().Should().Be("Steve");
        File.Exists(Path.Combine(fixture.Layout.Players, "Steve.plr")).Should().BeTrue();

        var deleted = await fixture.Ok(
            "--json", "terraria", "players", "delete", "Steve", "--yes");
        var deletedPayload = TerrariaModuleFixture.Payload(deleted.StandardOutput);
        deletedPayload.GetProperty("kind").GetString().Should().Be("player");
        deletedPayload.GetProperty("name").GetString().Should().Be("Steve");
        deletedPayload.GetProperty("deleted").GetBoolean().Should().BeTrue();

        fixture.WriteLocalMod("CalamityMod");
        fixture.WriteEnabled("CalamityMod");
        var selected = Path.Combine(
            Path.GetDirectoryName(fixture.Layout.DataRoot)!, "selected");
        Directory.CreateDirectory(selected);
        var packFile = Path.Combine(selected, "mods.tmodpack");
        var exported = await fixture.Ok(
            "--json", "terraria", "mods", "export", packFile, "--allow-write");
        var exportPayload = TerrariaModuleFixture.Payload(exported.StandardOutput);
        exportPayload.GetProperty("format").GetString().Should().Be(TerrariaModpack.CurrentFormat);
        exportPayload.GetProperty("mods").EnumerateArray().Select(mod =>
                mod.GetProperty("name").GetString())
            .Should().Equal("CalamityMod");

        File.Delete(fixture.Layout.EnabledFile);
        var imported = await fixture.Ok(
            "--json", "terraria", "mods", "import", packFile, "--allow-write");
        var importPayload = TerrariaModuleFixture.Payload(imported.StandardOutput);
        importPayload.GetProperty("enabled").EnumerateArray().Select(name => name.GetString())
            .Should().Equal("CalamityMod");
        importPayload.GetProperty("missing").GetArrayLength().Should().Be(0);
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["CalamityMod"]));
        fixture.SelectedFiles.Exports.Should().ContainSingle()
            .Which.DestinationPath.Should().Be(Path.GetFullPath(packFile));
        fixture.SelectedFiles.Stages.Should().ContainSingle()
            .Which.SourcePath.Should().Be(Path.GetFullPath(packFile));
    }

    [Fact]
    public async Task ModsInstallWithInstalledWorkshopContentExposesTypedPayload()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteWorkshopMod(2562953970, "CalamityMod", "2.0.3");
        fixture.WriteWorkshopMod(2562953971, "CalamityModMusic", "2.0.3");

        var run = await fixture.Ok(
            "--json", "terraria", "mods", "install", "2562953970",
            "--allow-sources", "--allow-launch");
        var payload = TerrariaModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("requested").EnumerateArray()
            .Should().ContainSingle().Which.GetProperty("internalName").GetString()
            .Should().Be("CalamityMod");
        payload.GetProperty("enabled").EnumerateArray().Select(name => name.GetString())
            .Should().Contain("CalamityMod")
            .And.Contain("CalamityModMusic");
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile))
            .Should().Equal(TerrariaEnabledFile.Render(["CalamityMod", "CalamityModMusic"]));
    }

    private static ShareProfileDocument Profile(string json) => new(
        SchemaVersion: 1,
        ProfileId: "terraria-mods",
        Name: "Shared tModLoader mods",
        Description: null,
        Author: null,
        GameId: TerrariaShareGame.GameIdentifier,
        GameName: "Terraria",
        Revision: 1,
        RevisionId: "rev-1",
        CreatedAt: DateTimeOffset.UnixEpoch,
        UpdatedAt: DateTimeOffset.UnixEpoch,
        Payload: new ShareGamePayload(TerrariaShareGame.PayloadKind, json),
        Attachments: [],
        Sources: [],
        ApproximateBytes: 0);

    [Fact]
    public async Task UpdateCapabilityNeverClaimsAClaimedSteamVersion()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLocalMod("Example");

        var update = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IContentUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.GameId.Should().Be("eco:terraria");
        check.InstanceId.Should().Be(ContentInstanceIds.Single);
        check.Available.Should().BeFalse();
        check.Changes.Should().BeEmpty();
        check.Summary.Should().Contain("Workshop");

        var unconfirmed = () => update.ApplyAsync(new ContentUpdateApplyRequest("eco:terraria"));
        await unconfirmed.Should().ThrowAsync<ContentUpdateException>()
            .Where(exception => exception.Code == ContentUpdateErrorCodes.ConfirmationRequired);
    }

    private sealed class ScriptedLaunchGate(LaunchGateDecision decision) : IGameLaunchGate
    {
        public int Calls { get; private set; }

        public List<string> GameIds { get; } = [];

        public List<string?> InstanceIds { get; } = [];

        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default)
        {
            Calls++;
            GameIds.Add(gameId);
            InstanceIds.Add(instanceId);
            return Task.FromResult(decision);
        }
    }
}
