using System.Reflection;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Contracts.Commands;
using Re.Eco.Sunrise;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Module.Sunrise.Tests;

/// <summary>The Sunrise module must pass game conformance, declare the exact command surface, and
/// drive the real host for consent, install, prepare, instance, Play and refusal behavior. Only
/// HTTP, accounts, Java probing and the clock are substituted; every command goes through the
/// shipping parser, dispatcher and adapters.</summary>
public sealed class SunriseModuleTests
{
    [Fact]
    public async Task BackupDeclaresInstanceHomeAndExcludesDiagnostics()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var home = Path.Combine(fixture.SunriseRoot, "game");
        var saves = Path.Combine(home, "saves");
        var logs = Path.Combine(home, "logs");
        Directory.CreateDirectory(saves);
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(saves, "world.dat"), "world");
        File.WriteAllText(Path.Combine(logs, "client.log"), "log");

        var backup = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IBackupGame>().Subject;
        var set = (await backup.DescribeBackupAsync()).Should().ContainSingle().Subject;

        set.Id.Should().Be("default");
        set.Root.Should().Be(home);
        set.Items.Should().Contain(item =>
            item.SourcePath == saves && item.Class == BackupContentClass.LocalContent);
        set.Items.Should().Contain(item =>
            item.SourcePath == logs && item.Class == BackupContentClass.Excluded);
    }

    private static readonly string[] ExpectedRoutes = typeof(ISunriseOperations).Assembly
        .GetTypes()
        .Select(type => type.GetCustomAttribute<CommandAttribute>()?.Id)
        .Where(route => route is not null)
        .Select(route => route!)
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static readonly Dictionary<string, string> ExpectedPayloadTypes =
        new(StringComparer.Ordinal)
        {
            ["re.product/sunrise.status"] = "SunriseStatusView",
            ["re.product/sunrise.instances"] = "SunriseInstanceList",
            ["re.product/sunrise.show"] = "SunriseInstanceView",
            ["re.product/sunrise.create"] = "SunriseInstanceView",
            ["re.product/sunrise.select"] = "SunriseInstanceView",
            ["re.product/sunrise.remove"] = "SunriseRemoveView",
            ["re.product/sunrise.server.command"] = "SunriseServerCommandView",
            ["re.product/sunrise.install"] = "SunriseResultView",
            ["re.product/sunrise.prepare"] = "SunriseResultView",
            ["re.product/sunrise.play"] = "SunrisePlayView",
            ["re.product/sunrise.setup"] = "SunriseResultView",
            ["re.product/sunrise.import"] = "SunriseImportView",
            ["re.product/sunrise.versions"] = "SunriseVersionList",
            ["re.product/sunrise.accounts"] = "SunriseAccountView",
            ["re.product/sunrise.packs"] = "SunrisePackList",
            ["re.product/sunrise.mods"] = "SunriseModList",
        };

    [Fact]
    public async Task ConformanceDeclaresEveryRouteAndItsTypedPayload()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();

        var report = ModuleConformance.Inspect(
            new SunriseModule(), fixture.Host.Services, ModuleKind.Game);
        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("sunrise");
        report.Commands.Should().HaveCount(ExpectedRoutes.Length);

        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);

        var payloads = fixture.Host.Commands
            .Where(command => command.Declaration.PayloadType is { Length: > 0 })
            .ToDictionary(command => command.Route, command => command.Declaration.PayloadType!,
                StringComparer.Ordinal);
        payloads.Should().BeEquivalentTo(ExpectedPayloadTypes);

        fixture.Host.Games.Should().ContainSingle()
            .Which.Should().Match<IGameStatus>(game => game.Id == "eco:sunrise");
    }

    [Fact]
    public void SandboxGrantsDeclareStorageAndRequiredOrigins()
    {
        var directory = Path.GetDirectoryName(typeof(SunriseModule).Assembly.Location)!;
        var path = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(path).Should().BeTrue("the module output must copy sandbox.grants.json");

        ModuleSandboxGrants.TryParse(File.ReadAllText(path), out var grants, out var error)
            .Should().BeTrue(error);
        grants.Should().NotBeNull();
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.State[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Cache[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Roots.Should().BeEmpty();
        parsed.Credentials.Should().BeEmpty();
        parsed.Origins
            .Select(origin => (origin.Host, origin.Port, origin.PathPrefix))
            .Should().BeEquivalentTo(new[]
            {
                ("github.com", 443, "/sunrise-org/sunrise/releases.atom"),
                ("github.com", 443, "/sunrise-org/sunrise/releases/download"),
                ("api.adoptium.net", 443, "/v3/assets/latest"),
                ("github.com", 443, "/adoptium/"),
                ("release-assets.githubusercontent.com", 443, "/"),
                ("objects.githubusercontent.com", 443, "/"),
                ("piston-meta.mojang.com", 443, "/v1/packages"),
                ("piston-data.mojang.com", 443, "/v1/objects"),
                ("libraries.minecraft.net", 443, "/"),
                ("resources.download.minecraft.net", 443, "/"),
            });
    }

    [Fact]
    public async Task PreparationConsentFlagsAdvertiseTheHelperProcessEffect()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        foreach (var route in new[] { "re.product/sunrise.prepare", "re.product/sunrise.setup" })
        {
            var flag = fixture.Host.Commands
                .Single(command => command.Route == route)
                .Declaration.Params
                .Single(parameter => parameter.Name == "allow-write");
            flag.Effect.Should().HaveFlag(ParamEffect.Write);
            flag.Effect.Should().HaveFlag(ParamEffect.Process);
        }

        var install = fixture.Host.Commands
            .Single(command => command.Route == "re.product/sunrise.install")
            .Declaration.Params
            .Single(parameter => parameter.Name == "allow-write");
        install.Effect.Should().HaveFlag(ParamEffect.Write);
        install.Effect.Should().NotHaveFlag(ParamEffect.Process);
    }

    [Fact]
    public async Task StatusIsLocalTypedAndNamesTheSetupCommand()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "sunrise", "status");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("installation").GetString()
            .Should().Be(fixture.SunriseRoot);
        payload.GetProperty("launcherVersion").GetString().Should().Be("rl built-in");
        payload.GetProperty("build").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        payload.GetProperty("prepared").GetBoolean().Should().BeFalse();
        payload.GetProperty("selectedInstanceId").GetString().Should().Be("sunrise");
        payload.GetProperty("next").GetString().Should()
            .Be("rl account login-capability minecraft:java-session");
        payload.GetProperty("notice").GetString().Should().Contain("UNOFFICIAL");
        payload.GetProperty("instances").GetArrayLength().Should().Be(1);
        fixture.Http.Requests.Should().BeEmpty("status reads local state only");

        var game = fixture.Host.Games.Single();
        var initial = await game.InspectAsync();
        initial.Ready.Should().BeFalse();
        initial.Summary.Should().Be("No Microsoft account that owns Minecraft: Java Edition");
        initial.Steps.Should().HaveCount(4);
        initial.Steps[0].Done.Should().BeFalse();
        initial.Next.Should().Be("rl account login-capability minecraft:java-session");
        initial.NextCommand!.Route.Should().Be("account login-capability");
        initial.NextCommand.Arguments.Should().Equal("minecraft:java-session");
        initial.SelectedIdentity.Should().BeNull();
        initial.InstallState.Should().Be(LauncherGameInstallState.NotInstalled);
        initial.Capabilities.CanLaunch.Should().BeTrue();
        initial.Capabilities.SupervisesProcess.Should().BeTrue();
        initial.Capabilities.ExternalStores.Should().BeEmpty();
        initial.OwningStore.Should().BeNull();
        initial.Source.Should().Be(GameCardSources.Module);
        initial.Kind.Should().Be("game");
        initial.Facts.Should().NotContainKey("accountHealth");
    }

    [Fact]
    public async Task FreshAccountHealthFactsCarryStateExpiryAndRefreshability()
    {
        var expiry = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync("vault:fresh", expiry);

        var status = await fixture.Host.Games.Single().InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Fresh);
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts.Should().NotContainKey("accountNext");
    }

    [Fact]
    public async Task ExpiredAccountHealthFactsCarryTheBrokerNextAction()
    {
        var expiry = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        await using var fixture = await SunriseModuleFixture.StartAsync(
            wrapBroker: inner => new FixedHealthBroker(
                inner,
                new AccountHealth(
                    AccountHealthStates.Expired,
                    expiry,
                    CanRefresh: true,
                    Next: "rl account refresh Alex")));
        await fixture.SelectOnlineAccountAsync("vault:stale", expiry);

        var status = await fixture.Host.Games.Single().InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Expired);
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts["accountNext"].Should().Be("rl account refresh Alex");
    }

    [Fact]
    public async Task NeedsSignInAccountHealthFactsNameTheLoginCommand()
    {
        var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync(seedCredential: false);

        var status = await fixture.Host.Games.Single().InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.NeedsSignIn);
        status.Facts["accountExpiry"].Should().BeEmpty();
        status.Facts["accountRefreshable"].Should().Be("no");
        status.Facts["accountNext"].Should().Be("rl account login official");
    }

    [Fact]
    public async Task InstanceTargetsBindOnlySunriseBuildsNotMinecraftInstances()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sunrise-targets", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var layout = new SunriseLayout(root);
            var buildHome = Path.Combine(root, "instances", "build");
            var javaHome = Path.Combine(root, "instances", "java");
            SunriseInstance[] instances =
            [
                new(
                    "build", "Build", "own", buildHome, null, null, true, null, "v-test",
                    null, 0, null),
                new(
                    "java", "Java", "port", javaHome, null, null, false, "1.21.1", "1.21.1",
                    new SunriseJava("1.21.1", javaHome, 4096, string.Empty, null, null, null),
                    0, null),
            ];
            var versions = new SunriseVersions(
                [new SunriseVersion("v-test", null, null, Installed: true, AvailableHere: true, Prerelease: false)],
                "v-test");
            var status = new SunriseGameStatus(
                new StatusLauncher(instances, versions),
                new SessionSource(canProvide: false),
                new SunriseBackupGame(layout));

            var inspected = await status.InspectAsync();

            var build = inspected.Targets.Single(target => target.Id == "build");
            build.Facts["launch.kind"].Should().Be(SunrisePlugin.Kind);
            build.Facts.Should().NotContainKey("launch.subject");
            inspected.Targets.Single(target => target.Id == "java")
                .Facts.Should().NotContainKey("launch.kind");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TargetLifecycleCreatesAndDeletesAnInstance()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        await game.InspectAsync();
        var lifecycle = game.Should().BeAssignableTo<IGameTargetLifecycle>().Subject;

        var created = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("Second"));
        var afterCreate = await game.InspectAsync();
        afterCreate.Targets.Should().Contain(target => target.Id == created.Id);
        afterCreate.Targets.Single(target => target.Id == created.Id)
            .Rules.CanDelete.Should().BeTrue();

        await lifecycle.DeleteTargetAsync(created.Id);
        (await game.InspectAsync()).Targets
            .Should().NotContain(target => target.Id == created.Id);
    }

    [Fact]
    public async Task GameStatusTracksAnInstalledButUnpreparedBuild()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        fixture.WriteFakeBuild(prepared: false);

        var game = fixture.Host.Games.Single();
        var installed = await game.InspectAsync();

        installed.Ready.Should().BeFalse();
        installed.Summary.Should().Be("Build installed but not prepared");
        installed.InstallState.Should().Be(LauncherGameInstallState.Installed);
        installed.InstallDetail.Should().Be(SunriseModuleFixture.Tag);
        installed.Targets.Should().ContainSingle()
            .Which.Kind.Should().Be(GameTargetKind.Instance);
        installed.Targets.Single().Active.Should().BeTrue();
        installed.Next.Should().Be(
            $"rl sunrise prepare --build {SunriseModuleFixture.Tag} --allow-network --allow-write");
        installed.NextCommand!.Route.Should().Be("sunrise prepare");
        installed.NextCommand.Arguments.Should().Equal(
            "--build", SunriseModuleFixture.Tag, "--allow-network", "--allow-write");
        installed.SelectedIdentity.Should().NotBeNull();
        installed.Steps[0].Done.Should().BeTrue();
        installed.Steps[1].Done.Should().BeTrue();
        installed.Steps[2].Done.Should().BeFalse();

        var versionDir = Path.Combine(
            fixture.VersionsRoot, SunriseModuleFixture.Tag, ".local", "sunrise-client", "26.3");
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, "sunrise-resources.json"), "{}");

        var ready = await game.InspectAsync();
        ready.Ready.Should().BeTrue();
        ready.Summary.Should().Be("Ready to play");
        ready.Next.Should().Be("rl sunrise play --allow-launch");
        ready.NextCommand!.Route.Should().Be("sunrise play");
        ready.NextCommand.Arguments.Should().Equal("--allow-launch");
    }

    [Fact]
    public async Task ReadyStatusPublishesTheSelectedAccountAndOnlinePlayNext()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        fixture.WriteFakeBuild();

        var ready = await fixture.Host.Games.Single().InspectAsync();

        ready.Ready.Should().BeTrue();
        ready.SelectedIdentity.Should().NotBeNull();
        ready.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Account);
        ready.SelectedIdentity.Id.Should().Be(SunriseModuleFixture.AccountId);
        ready.SelectedIdentity.DisplayName.Should().Be(SunriseModuleFixture.AccountName);
        ready.Next.Should().Be("rl sunrise play --allow-launch");
        ready.NextCommand!.Route.Should().Be("sunrise play");
        ready.NextCommand.Arguments.Should().Equal("--allow-launch");
    }

    [Fact]
    public async Task InstallRefusesWithoutConsentAndTouchesNothing()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.ServeInstall();

        var run = await fixture.Fails(
            "--json", "sunrise", "install", "--build", SunriseModuleFixture.Tag);

        SunriseModuleFixture.ErrorCode(run.StandardOutput)
            .Should().Be("sunrise.install-not-allowed");
        fixture.Http.Requests.Should().BeEmpty();
        Directory.Exists(fixture.SunriseRoot).Should().BeFalse();
    }

    [Fact]
    public async Task InstallVerifiesAndMarksTheBuild()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.ServeInstall();

        var run = await fixture.Ok(
            "--json", "sunrise", "install", "--build", SunriseModuleFixture.Tag,
            "--allow-network", "--allow-write");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("operation").GetString().Should().Be("install");
        payload.GetProperty("tag").GetString().Should().Be(SunriseModuleFixture.Tag);
        payload.GetProperty("minecraft").GetString().Should().Be("26.3");
        payload.GetProperty("resources").ValueKind
            .Should().Be(System.Text.Json.JsonValueKind.Null);
        payload.GetProperty("next").GetString().Should().Be(
            $"rl sunrise prepare --build {SunriseModuleFixture.Tag} --allow-network --allow-write");

        var versionDir = Path.Combine(fixture.VersionsRoot, SunriseModuleFixture.Tag);
        File.Exists(Path.Combine(versionDir, ".installed")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "sunrise-client")).Should().BeTrue();
        File.Exists(Path.Combine(versionDir, "sunrise-prepare")).Should().BeTrue();
        File.ReadAllText(Path.Combine(fixture.VersionsRoot, "selected"))
            .Should().Be(SunriseModuleFixture.Tag);
        fixture.Http.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task InstallRefusesAMissingChecksumSignatureBeforeDownloadingTheArchive()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.ServeInstall(withSignature: false);

        var run = await fixture.Fails(
            "--json", "sunrise", "install", "--build", SunriseModuleFixture.Tag,
            "--allow-network", "--allow-write");

        SunriseModuleFixture.ErrorCode(run.StandardOutput).Should().Be("sunrise.install-failed");
        SunriseModuleFixture.ErrorMessage(run.StandardOutput).Should().Contain("SHA256SUMS.sig");
        fixture.Http.Requests.Select(request => request.RequestUri!.ToString())
            .Should().NotContain(uri => uri.EndsWith(
                "/" + SunriseInstaller.GameAsset(), StringComparison.Ordinal));
        Directory.Exists(Path.Combine(fixture.VersionsRoot, SunriseModuleFixture.Tag))
            .Should().BeFalse();
    }

    [Fact]
    public async Task InstallRefusesAChecksumMismatchAndKeepsNoBuild()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.ServeInstall(sumsOverride: new string('0', 64) + "  "
            + SunriseInstaller.GameAsset() + "\n");

        var run = await fixture.Fails(
            "--json", "sunrise", "install", "--build", SunriseModuleFixture.Tag,
            "--allow-network", "--allow-write");

        SunriseModuleFixture.ErrorCode(run.StandardOutput).Should().Be("sunrise.install-failed");
        var error = SunriseModuleFixture.Error(run.StandardOutput);
        error.GetProperty("message").GetString().Should().Contain("SHA256")
            .And.NotContain("rl sunrise install");
        error.GetProperty("details").GetProperty("cause").GetString()
            .Should().Be("content.checksum-mismatch");
        SunriseModuleFixture.Payload(run.StandardOutput).GetProperty("next").GetString()
            .Should().Be($"rl sunrise install --build {SunriseModuleFixture.Tag} "
                + "--allow-network --allow-write");
        Directory.Exists(Path.Combine(fixture.VersionsRoot, SunriseModuleFixture.Tag))
            .Should().BeFalse();
    }

    [Fact]
    public async Task InstallRejectsAnUnsafeReleaseTagBeforeAnyRequest()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();

        var run = await fixture.Fails(
            "--json", "sunrise", "install", "--build", "../../escape",
            "--allow-network", "--allow-write");

        (run.StandardOutput + run.StandardError).Should().Contain("not a usable Sunrise release tag");
        fixture.Http.Requests.Should().BeEmpty();
        Directory.Exists(Path.Combine(fixture.Paths.Data, "escape")).Should().BeFalse();
        Directory.Exists(fixture.SunriseRoot).Should().BeFalse();
    }

    [Fact]
    public async Task PrepareRefusesBeforeNetworkOrAMissingBuild()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();

        var noBuild = await fixture.Fails(
            "--json", "sunrise", "prepare", "--allow-network", "--allow-write");
        (noBuild.StandardOutput + noBuild.StandardError)
            .Should().Contain("No Sunrise build is installed");
        fixture.Http.Requests.Should().BeEmpty();

        fixture.WriteFakeBuild(prepared: false);
        var noConsent = await fixture.Fails(
            "--json", "sunrise", "prepare", "--build", SunriseModuleFixture.Tag);
        SunriseModuleFixture.ErrorCode(noConsent.StandardOutput)
            .Should().Be("sunrise.prepare-not-allowed");
        fixture.Http.Requests.Should().BeEmpty();
        Directory.Exists(Path.Combine(fixture.SunriseRoot, "cache")).Should().BeFalse();
        Directory.Exists(fixture.CacheRoot).Should().BeFalse();
    }

    [Fact]
    public async Task PrepareDownloadsMojangFilesAndRunsTheShippedTool()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        var manifest = ServeMinecraft(fixture);
        fixture.ServeInstall(acceptedManifestSha1: manifest);
        await fixture.Ok("sunrise", "install", "--build", SunriseModuleFixture.Tag,
            "--allow-network", "--allow-write");

        var run = await fixture.Ok(
            "--json", "sunrise", "prepare", "--build", SunriseModuleFixture.Tag,
            "--java-home", fixture.FakeJavaHome(), "--allow-network", "--allow-write");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("operation").GetString().Should().Be("prepare");
        payload.GetProperty("tag").GetString().Should().Be(SunriseModuleFixture.Tag);
        payload.GetProperty("minecraft").GetString().Should().Be("26.3");
        payload.GetProperty("resources").GetString().Should()
            .Be(Path.Combine(fixture.VersionsRoot, SunriseModuleFixture.Tag,
                ".local", "sunrise-client", "26.3"));
        payload.GetProperty("next").GetString()
            .Should().Be("rl sunrise play --allow-launch");

        var cache = Path.Combine(fixture.CacheRoot, "minecraft", "26.3");
        File.Exists(Path.Combine(cache, "version-26.3.json")).Should().BeTrue();
        Directory.Exists(cache).Should().BeTrue();
        Directory.Exists(Path.Combine(fixture.SunriseRoot, "cache")).Should().BeFalse(
            "downloaded Mojang files use the granted cache root, not the state root");
        fixture.CacheRoot.Should().NotStartWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(fixture.SunriseRoot))
            + Path.DirectorySeparatorChar);
        fixture.RuntimeRoot.Should().NotStartWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(fixture.SunriseRoot))
            + Path.DirectorySeparatorChar);

        var status = await fixture.Ok("--json", "sunrise", "status");
        var statusPayload = SunriseModuleFixture.Payload(status.StandardOutput);
        statusPayload.GetProperty("build").GetString().Should().Be(SunriseModuleFixture.Tag);
        statusPayload.GetProperty("prepared").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task PrepareRejectsAnUnsafeLibraryPath()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        var manifest = ServeMinecraft(fixture, unsafeLibrary: true);
        fixture.ServeInstall(acceptedManifestSha1: manifest);
        await fixture.Ok("sunrise", "install", "--build", SunriseModuleFixture.Tag,
            "--allow-network", "--allow-write");

        var run = await fixture.Fails(
            "--json", "sunrise", "prepare", "--build", SunriseModuleFixture.Tag,
            "--java-home", fixture.FakeJavaHome(), "--allow-network", "--allow-write");

        SunriseModuleFixture.ErrorCode(run.StandardOutput).Should().Be("sunrise.prepare-failed");
        SunriseModuleFixture.ErrorMessage(run.StandardOutput).Should().Contain("is not safe");
        var cache = Path.Combine(fixture.CacheRoot, "minecraft", "26.3");
        File.Exists(Path.Combine(cache, "escape.jar")).Should().BeFalse();
        Directory.Exists(Path.Combine(cache, "libraries")).Should().BeFalse(
            "no library request may start after an unsafe path is found");
    }

    [Fact]
    public async Task SetupInstallsAndPreparesInOneStep()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        var manifest = ServeMinecraft(fixture);
        fixture.ServeInstall(acceptedManifestSha1: manifest);

        var run = await fixture.Ok(
            "--json", "sunrise", "setup", "--build", SunriseModuleFixture.Tag,
            "--java-home", fixture.FakeJavaHome(), "--allow-network", "--allow-write");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("operation").GetString().Should().Be("setup");
        payload.GetProperty("tag").GetString().Should().Be(SunriseModuleFixture.Tag);
        payload.GetProperty("resources").GetString().Should().NotBeNull();
        File.Exists(Path.Combine(
            fixture.VersionsRoot, SunriseModuleFixture.Tag,
            ".local", "sunrise-client", "26.3", "sunrise-resources.json"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task SetupRunsPrepareHelperThroughInjectedProcessSessions()
    {
        var sessions = new FakeProcessSessions();
        await using var fixture = await SunriseModuleFixture.StartAsync(processes: sessions);
        await fixture.SelectOnlineAccountAsync();
        var manifest = ServeMinecraft(fixture);
        fixture.ServeInstall(
            acceptedManifestSha1: manifest,
            prepareScript: "#!/bin/sh\nexit 42\n");
        sessions.OnStart = spec =>
        {
            var resources = Path.Combine(
                spec.WorkingDirectory, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            File.WriteAllText(Path.Combine(resources, "sunrise-resources.json"), "{}");
        };

        var run = await fixture.Ok(
            "--json", "sunrise", "setup", "--build", SunriseModuleFixture.Tag,
            "--java-home", fixture.FakeJavaHome(), "--allow-network", "--allow-write");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("operation").GetString().Should().Be("setup");
        payload.GetProperty("resources").GetString().Should().Be(
            Path.Combine(
                fixture.VersionsRoot, SunriseModuleFixture.Tag,
                ".local", "sunrise-client", "26.3"));
        var spec = sessions.Specs.Should().ContainSingle().Subject;
        var versionDir = Path.Combine(fixture.VersionsRoot, SunriseModuleFixture.Tag);
        spec.Executable.Should().Be(Path.Combine(
            versionDir,
            OperatingSystem.IsWindows() ? "sunrise-prepare.exe" : "sunrise-prepare"));
        spec.WorkingDirectory.Should().Be(versionDir);
        spec.Environment.Should().BeEmpty();
        spec.Arguments.Should().Contain("--prepare");
        spec.Arguments.Should().Contain("--root");
        sessions.Session.DisposeCalls.Should().Be(1);
    }

    [Fact]
    public async Task VersionsAvailableNeedsNetworkConsentAndThenListsTheFeed()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.ServeReleaseFeed("26.3-0.1.0", "dev-2026-11-24-f8aa80e");

        var refused = await fixture.Fails("--json", "sunrise", "versions", "--available");
        SunriseModuleFixture.ErrorCode(refused.StandardOutput)
            .Should().Be("sunrise.network-not-allowed");
        fixture.Http.Requests.Should().BeEmpty();

        var run = await fixture.Ok(
            "--json", "sunrise", "versions", "--available", "--allow-network");
        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("selected").ValueKind
            .Should().Be(System.Text.Json.JsonValueKind.Null);
        payload.GetProperty("versions").GetArrayLength().Should().Be(2);
        payload.GetProperty("versions")[0].GetProperty("tag").GetString().Should().Be("26.3-0.1.0");
        payload.GetProperty("versions")[0].GetProperty("availableHere").GetBoolean()
            .Should().BeTrue();
        fixture.Http.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task InstancesRoundTripCreateShowSelectRemove()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        // First-run status seeds the default instance, as the README's flow does.
        await fixture.Ok("sunrise", "status");

        var created = await fixture.Ok("--json", "sunrise", "create", "Survival");
        var createdPayload = SunriseModuleFixture.Payload(created.StandardOutput);
        createdPayload.GetProperty("name").GetString().Should().Be("Survival");
        createdPayload.GetProperty("selected").GetBoolean().Should().BeTrue();
        var creative = await fixture.Ok("--json", "sunrise", "create", "Creative");
        SunriseModuleFixture.Payload(creative.StandardOutput)
            .GetProperty("name").GetString().Should().Be("Creative");

        var listed = await fixture.Ok("--json", "sunrise", "instances");
        var instances = SunriseModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("instances");
        instances.GetArrayLength().Should().Be(3);
        instances.EnumerateArray().Single(item =>
                item.GetProperty("id").GetString() == "creative")
            .GetProperty("selected").GetBoolean().Should().BeTrue();

        var shown = await fixture.Ok("--json", "sunrise", "show", "survival");
        var view = SunriseModuleFixture.Payload(shown.StandardOutput);
        view.GetProperty("name").GetString().Should().Be("Survival");
        view.GetProperty("kind").GetString().Should().Be("own");
        view.GetProperty("version").GetString().Should().Be("latest");

        var selected = await fixture.Ok("--json", "sunrise", "select", "Survival");
        var selectedPayload = SunriseModuleFixture.Payload(selected.StandardOutput);
        selectedPayload.GetProperty("name").GetString().Should().Be("Survival");
        selectedPayload.GetProperty("selected").GetBoolean().Should().BeTrue();
        var reselected = await fixture.Ok("--json", "sunrise", "instances");
        SunriseModuleFixture.Payload(reselected.StandardOutput)
            .GetProperty("instances").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "survival")
            .GetProperty("selected").GetBoolean().Should().BeTrue();

        var removed = await fixture.Ok("--json", "sunrise", "remove", "Survival");
        SunriseModuleFixture.Payload(removed.StandardOutput)
            .GetProperty("removed").GetBoolean().Should().BeTrue();
        var remaining = await fixture.Ok("--json", "sunrise", "instances");
        SunriseModuleFixture.Payload(remaining.StandardOutput)
            .GetProperty("instances").GetArrayLength().Should().Be(2);

        await fixture.Ok("sunrise", "remove", "Creative");
        var last = await fixture.Fails("--json", "sunrise", "remove", "Sunrise");
        (last.StandardOutput + last.StandardError)
            .Should().Contain("The last Sunrise instance cannot be removed");
    }

    [Fact]
    public async Task ServerCommandExposesTypedPayloadWithoutStartingTheServer()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var version = fixture.WriteFakeBuild();
        var server = Path.Combine(version, "sunrise-server");
        await File.WriteAllTextAsync(server, "#!/bin/sh\nexit 1\n");

        var run = await fixture.Ok("--json", "sunrise", "server", "command");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("command").GetString().Should().Be(server);
        payload.GetProperty("build").GetString().Should().Be(SunriseModuleFixture.Tag);
        File.ReadAllText(server).Should().Contain("exit 1");
    }

    [Fact]
    public async Task ImportCopiesTheSourceAndRejectsUnsafeSources()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var source = Path.Combine(
            Path.GetDirectoryName(fixture.Paths.Data)!, "import-source");
        Directory.CreateDirectory(Path.Combine(source, "saves"));
        File.WriteAllText(Path.Combine(source, "saves", "level.dat"), "level");

        var imported = await fixture.Ok(
            "--json", "sunrise", "import", "Packed", "--from", source, "--kind", "pack");

        var payload = SunriseModuleFixture.Payload(imported.StandardOutput);
        payload.GetProperty("id").GetString().Should().Be("packed");
        payload.GetProperty("kind").GetString().Should().Be("pack");
        var home = payload.GetProperty("home").GetString()!;
        File.ReadAllText(Path.Combine(home, "saves", "level.dat")).Should().Be("level");
        File.Exists(Path.Combine(source, "saves", "level.dat")).Should().BeTrue();

        var badKind = await fixture.Fails(
            "--json", "sunrise", "import", "Other", "--from", source, "--kind", "loose");
        (badKind.StandardOutput + badKind.StandardError)
            .Should().Contain("--kind must be 'port' or 'pack'");

        var inside = Path.Combine(fixture.SunriseRoot, "game");
        Directory.CreateDirectory(inside);
        var refused = await fixture.Fails(
            "--json", "sunrise", "import", "Inside", "--from", inside);
        (refused.StandardOutput + refused.StandardError)
            .Should().Contain("must live outside the launcher-owned Sunrise root");
    }

    [Fact]
    public async Task PacksAndModsListLocalContentWithTypedPayloads()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        var status = await fixture.Ok("--json", "sunrise", "status");
        var instance = SunriseModuleFixture.Payload(status.StandardOutput)
            .GetProperty("instances")[0];
        var home = instance.GetProperty("home").GetString()!;
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "one.smodpack"), "pack");
        File.WriteAllText(Path.Combine(home, "two.zip"), "zip");
        File.WriteAllText(Path.Combine(home, "ignored.txt"), "text");
        Directory.CreateDirectory(Path.Combine(home, "sunrise-mods"));
        File.WriteAllText(Path.Combine(home, "sunrise-mods", "zoom.smod"), "mod");

        var packs = await fixture.Ok("--json", "sunrise", "packs");
        SunriseModuleFixture.Payload(packs.StandardOutput)
            .GetProperty("packs").GetArrayLength().Should().Be(2);

        var mods = await fixture.Ok("--json", "sunrise", "mods");
        var modPayload = SunriseModuleFixture.Payload(mods.StandardOutput);
        modPayload.GetProperty("instanceId").GetString().Should().Be("sunrise");
        modPayload.GetProperty("mods").GetArrayLength().Should().Be(1);
        modPayload.GetProperty("mods")[0].GetProperty("title").GetString().Should().Be("zoom");
    }

    [Fact]
    public async Task SelectedTagCannotEscapeTheVersionsFolder()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.WriteFakeBuild();
        File.WriteAllText(
            Path.Combine(fixture.VersionsRoot, "selected"), "../../outside");

        var run = await fixture.Ok("--json", "sunrise", "status");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("build").GetString().Should().Be(SunriseModuleFixture.Tag);
        payload.GetProperty("prepared").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task StateResolvesItsStoreOnEveryOperation()
    {
        var layout = new SunriseLayout(
            Path.Combine(Path.GetTempPath(), $"re-sunrise-accessor-{Guid.NewGuid():n}"));
        var unbound = new SunriseState(
            () => throw new InvalidOperationException("not activated"), layout);
        await Assert.ThrowsAsync<InvalidOperationException>(() => unbound.ListAsync(default));

        IStore current = new InMemoryStore();
        var state = new SunriseState(() => current, layout);

        await state.CreateAsync("Alpha", default);
        current = new InMemoryStore();

        var instances = await state.ListAsync(default);

        instances.Should().ContainSingle()
            .Which.Id.Should().Be("sunrise",
                "a store bound after construction must be the one the state reads");
        Directory.Delete(layout.Root, recursive: true);
    }

    [Fact]
    public async Task PlayRefusesWithoutABuildOrPreparedResources()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();

        var noBuild = await fixture.Fails("--json", "sunrise", "play", "--offline");
        var noBuildView = SunriseModuleFixture.Payload(noBuild.StandardOutput);
        noBuildView.GetProperty("refusalCode").GetString()
            .Should().Be("launch.undescribable");
        noBuildView.GetProperty("refusalDetail").GetString()
            .Should().Contain("No Sunrise version is selected");
        noBuildView.GetProperty("next").GetString()
            .Should().Be("rl sunrise setup --allow-network --allow-write");

        fixture.WriteFakeBuild(prepared: false);
        var unprepared = await fixture.Fails("--json", "sunrise", "play", "--offline");
        var unpreparedView = SunriseModuleFixture.Payload(unprepared.StandardOutput);
        unpreparedView.GetProperty("refusalDetail").GetString()
            .Should().Contain("not prepared");
        unpreparedView.GetProperty("next").GetString().Should().Be(
            $"rl sunrise prepare --build {SunriseModuleFixture.Tag} --allow-network --allow-write");
    }

    [Fact]
    public async Task PlayWithoutConsentPreviewsTheSelectedInstance()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        await fixture.Ok("sunrise", "create", "Demo");
        fixture.WriteFakeBuild();
        await fixture.Ok("sunrise", "select", "Demo");
        var home = Path.Combine(fixture.SunriseRoot, "instances", "demo");

        var run = await fixture.Ok("--json", "sunrise", "play", "--offline");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("launch").GetString().Should().Be("preview");
        payload.GetProperty("instance").GetString().Should().Be("Demo (demo)");
        payload.GetProperty("consent").GetString().Should().NotBeNullOrWhiteSpace();
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        File.Exists(Path.Combine(home, "launched")).Should().BeFalse();
    }

    [Fact]
    public async Task PlayWithoutAnOnlineSessionRefusesBeforeAnyProcess()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        fixture.WriteFakeBuild();

        var run = await fixture.Fails(
            "--json", "sunrise", "play", "--allow-launch");

        SunriseModuleFixture.ErrorCode(run.StandardOutput)
            .Should().Be("sunrise.license-required");
        SunriseModuleFixture.ErrorMessage(run.StandardOutput)
            .Should().Contain("Minecraft: Java Edition licence")
            .And.NotContain("rl account login-capability");
        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("refusalCode").GetString().Should().Be("sunrise.license-required");
        payload.GetProperty("next").GetString()
            .Should().Be("rl account login-capability minecraft:java-session");
        File.Exists(Path.Combine(fixture.SunriseRoot, "game", "launched"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task PlayWithConsentStartsTheInstalledBinary()
    {
        if (!OperatingSystem.IsLinux())
            return; // The shipping Sunrise game and its archive are Linux-only.

        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        fixture.WriteFakeBuild(clientScript: """
            #!/bin/sh
            printf started > "$SUNRISE_HOME/launched"
            exit 0
            """);

        var run = await fixture.Ok(
            "--json", "sunrise", "play", "--offline", "--allow-launch");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("launch").GetString().Should().Be("approved");
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        payload.GetProperty("exitCode").GetInt32().Should().Be(0);
        File.ReadAllText(Path.Combine(fixture.SunriseRoot, "game", "launched"))
            .Should().Be("started");
    }

    [Fact]
    public async Task PlayStopsWhenTheComposedLaunchGateBlocks()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance default"));
        await using var fixture = await SunriseModuleFixture.StartAsync(launchGate: gate);
        await fixture.SelectOnlineAccountAsync();
        await fixture.Ok("sunrise", "create", "Demo");

        var run = await fixture.Fails(
            "--json", "sunrise", "play", "--offline", "--allow-launch");

        SunriseModuleFixture.ErrorCode(run.StandardOutput)
            .Should().Be("sunrise.launch-blocked");
        SunriseModuleFixture.ErrorMessage(run.StandardOutput)
            .Should().Contain("could not be recovered")
            .And.NotContain("rl content status");
        var blocked = SunriseModuleFixture.Payload(run.StandardOutput);
        blocked.GetProperty("launch").GetString().Should().Be("refused");
        blocked.GetProperty("next").GetString()
            .Should().Be("rl content status --instance default");
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:sunrise");
        gate.InstanceIds.Should().Equal("demo");
        File.Exists(Path.Combine(fixture.SunriseRoot, "instances", "demo", "launched"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task PlayLaunchesAndSurfacesWarningsWhenTheComposedLaunchGateAllows()
    {
        if (!OperatingSystem.IsLinux())
            return; // The shipping Sunrise game and its archive are Linux-only.

        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        await using var fixture = await SunriseModuleFixture.StartAsync(launchGate: gate);
        await fixture.SelectOnlineAccountAsync();
        await fixture.Ok("sunrise", "create", "Demo");
        fixture.WriteFakeBuild(clientScript: """
            #!/bin/sh
            printf started > "$SUNRISE_HOME/launched"
            exit 0
            """);
        await fixture.Ok("sunrise", "select", "Demo");

        var run = await fixture.Ok(
            "--json", "sunrise", "play", "--offline", "--allow-launch");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("launch").GetString().Should().Be("approved");
        payload.GetProperty("started").GetBoolean().Should().BeTrue();
        payload.GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(warning =>
                warning!.Contains("interrupted deployment was completed"));
        File.ReadAllText(Path.Combine(fixture.SunriseRoot, "instances", "demo", "launched"))
            .Should().Be("started");
        gate.Calls.Should().Be(1);
        gate.GameIds.Should().Equal("eco:sunrise");
        gate.InstanceIds.Should().Equal("demo");
    }

    [Fact]
    public async Task PlayPreviewDoesNotCallTheLaunchGate()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false, "The launch must be blocked.", "rl sunrise status"));
        await using var fixture = await SunriseModuleFixture.StartAsync(launchGate: gate);
        await fixture.SelectOnlineAccountAsync();
        await fixture.Ok("sunrise", "create", "Demo");
        fixture.WriteFakeBuild();
        await fixture.Ok("sunrise", "select", "Demo");

        var run = await fixture.Ok("--json", "sunrise", "play", "--offline");

        SunriseModuleFixture.Payload(run.StandardOutput)
            .GetProperty("launch").GetString().Should().Be("preview");
        gate.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AccountsReportsOfflinePlayWithoutASelection()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "sunrise", "accounts");

        var payload = SunriseModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("onlineReady").GetBoolean().Should().BeFalse();
        payload.GetProperty("accountId").ValueKind
            .Should().Be(System.Text.Json.JsonValueKind.Null);
        payload.GetProperty("message").GetString()
            .Should().Contain("Microsoft account that owns Minecraft: Java Edition");
        payload.GetProperty("message").GetString()
            .Should().Contain("rl account login-capability minecraft:java-session");
    }

    [Fact]
    public async Task OnlinePlayWritesProviderSuppliedUserTypeToTheReadOnceSessionFile()
    {
        if (!OperatingSystem.IsLinux())
            return; // The fake game script is POSIX shell.

        await using var fixture = await SunriseModuleFixture.StartAsync();
        await fixture.SelectOnlineAccountAsync();
        fixture.WriteFakeBuild(clientScript: """
            #!/bin/sh
            while IFS= read -r line || [ -n "$line" ]; do
              printf '%s\n' "$line"
            done < "$SUNRISE_SESSION_FILE" > "$SUNRISE_HOME/session.json"
            exit 0
            """);

        var run = await fixture.Ok("--json", "sunrise", "play", "--allow-launch");

        SunriseModuleFixture.Payload(run.StandardOutput)
            .GetProperty("started").GetBoolean().Should().BeTrue();
        using var session = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
            Path.Combine(fixture.SunriseRoot, "game", "session.json")));
        session.RootElement.GetProperty("name").GetString()
            .Should().Be(SunriseModuleFixture.AccountName);
        session.RootElement.GetProperty("uuid").GetString()
            .Should().Be(SunriseModuleFixture.AccountProfileId);
        session.RootElement.GetProperty("access_token").GetString()
            .Should().Be("sunrise-access-token");
        session.RootElement.GetProperty("user_type").GetString()
            .Should().Be("provider-type",
                "the session file carries the provider-supplied user-type verbatim");
    }

    private sealed class FixedHealthBroker(
        IAccountSessionBroker inner,
        AccountHealth health) : IAccountSessionBroker
    {
        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) =>
            inner.AcquireAsync(account, capabilities, ct);

        public bool Supports(Account account, string capability) =>
            inner.Supports(account, capability);

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) =>
            inner.ReadAccessTokenAsync(session, ct);

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            inner.AcquireMaterialAsync(account, capability, parameters, ct);

        public AccountHealth GetHealth(Account account, string? capability = null) => health;
    }

    /// <summary>Serves one pinned Minecraft version JSON and every file it names. Returns the
    /// SHA-1 the build's research-lock must accept for the cached manifest.</summary>
    private static string ServeMinecraft(
        SunriseModuleFixture fixture,
        bool unsafeLibrary = false,
        string minecraft = "26.3")
    {
        var client = Encoding.UTF8.GetBytes("client-jar");
        var server = Encoding.UTF8.GetBytes("server-jar");
        var library = Encoding.UTF8.GetBytes("library-jar");
        var asset = Encoding.UTF8.GetBytes("asset-object");
        var assetHash = SunriseModuleFixture.Sha1(asset);
        var index = Encoding.UTF8.GetBytes(
            $"{{\"objects\":{{\"asset.txt\":{{\"hash\":\"{assetHash}\","
            + $"\"size\":{asset.Length}}}}}}}");
        var libraryPath = unsafeLibrary ? "../escape.jar" : "com/example/lib.jar";
        var json = $$"""
            {
              "downloads": {
                "client": {
                  "url": "https://piston-meta.test/client.jar",
                  "sha1": "{{SunriseModuleFixture.Sha1(client)}}"
                },
                "server": {
                  "url": "https://piston-meta.test/server.jar",
                  "sha1": "{{SunriseModuleFixture.Sha1(server)}}"
                }
              },
              "libraries": [
                {
                  "downloads": {
                    "artifact": {
                      "path": "{{libraryPath}}",
                      "url": "https://piston-meta.test/lib.jar",
                      "sha1": "{{SunriseModuleFixture.Sha1(library)}}"
                    }
                  }
                }
              ],
              "assetIndex": {
                "id": "26",
                "url": "https://piston-meta.test/index.json",
                "sha1": "{{SunriseModuleFixture.Sha1(index)}}"
              }
            }
            """;
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        var manifestSha = SunriseModuleFixture.Sha1(jsonBytes);

        fixture.Http.Map(
            request => request.RequestUri == new Uri(
                $"https://piston-meta.mojang.com/v1/packages/{manifestSha}/{minecraft}.json"),
            _ => SunriseModuleFixture.Text(json));
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://piston-meta.test/client.jar"),
            _ => SunriseModuleFixture.Bytes(client));
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://piston-meta.test/server.jar"),
            _ => SunriseModuleFixture.Bytes(server));
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://piston-meta.test/lib.jar"),
            _ => SunriseModuleFixture.Bytes(library));
        fixture.Http.Map(
            request => request.RequestUri == new Uri("https://piston-meta.test/index.json"),
            _ => SunriseModuleFixture.Bytes(index));
        fixture.Http.Map(
            request => request.RequestUri == new Uri(
                $"https://resources.download.minecraft.net/{assetHash[..2]}/{assetHash}"),
            _ => SunriseModuleFixture.Bytes(asset));
        return manifestSha;
    }

    private sealed class StatusLauncher(
        IReadOnlyList<SunriseInstance> instances,
        SunriseVersions versions) : ISunriseLauncher
    {
        public string Executable => "/test/sunrise";

        public Task<SunriseStatus> StatusAsync(CancellationToken ct) => Task.FromResult(
            new SunriseStatus(
                Executable, "test", instances, versions,
                new SunriseAccounts([], SignInConfigured: false, Owner: false)));

        public Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct) =>
            Task.FromResult(instances);

        public Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct) =>
            Task.FromResult(versions);

        public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
            Task.FromResult(new SunriseAccounts([], SignInConfigured: false, Owner: false));

        public Task<IReadOnlyList<SunriseMod>> ModsAsync(
            string instanceId, CancellationToken ct) => Task.FromResult<IReadOnlyList<SunriseMod>>([]);
    }

    private sealed class SessionSource(bool canProvide) : ISunriseSessionSource
    {
        public Task<bool> CanProvideAsync(CancellationToken ct) => Task.FromResult(canProvide);

        public Task<SunriseSession?> GetAsync(CancellationToken ct) =>
            Task.FromResult<SunriseSession?>(null);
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
