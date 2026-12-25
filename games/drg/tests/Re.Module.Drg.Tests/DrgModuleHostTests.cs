using System.Net;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Drg;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using Re.Steam;

namespace Re.Module.Drg.Tests;

/// <summary>Drives the real module host, parser and dispatcher. Only Steam files, HTTP and the
/// process table are substituted, so a route's declaration, payload and refusal path are checked
/// as the shipping launcher composes them.</summary>
public sealed class DrgModuleHostTests
{
    /// <summary>The routes the assembly declares for <see cref="IDrgOperations"/>. The scanner, not
    /// a hand list, owns the surface, so this derives from <see cref="CommandAttribute"/>.</summary>
    private static IReadOnlyList<string> DeclaredRoutes() =>
    [
        .. typeof(IDrgOperations).Assembly.GetTypes()
            .Where(type => type.GetCustomAttribute<CommandAttribute>() is not null
                && type.GetConstructors(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Any(constructor => constructor.GetParameters()
                        .Any(parameter => parameter.ParameterType == typeof(IDrgOperations))))
            .Select(type => type.GetCustomAttribute<CommandAttribute>()!.Id)
            .OrderBy(route => route, StringComparer.Ordinal),
    ];

    private static readonly Dictionary<string, string?> ExpectedPayloads =
        new(StringComparer.Ordinal)
        {
            ["re.product/drg.status"] = "DrgStatusView",
            ["re.product/drg.doctor"] = "DrgDoctorView",
            ["re.product/drg.mods.lint"] = "DrgAuditView",
            ["re.product/drg.mods.verify"] = "DrgVerifyView",
            ["re.product/drg.mods.gc"] = "DrgGcView",
            ["re.product/drg.mods.backups"] = "DrgBackupsView",
            ["re.product/drg.mods.rollback"] = "DrgRollbackView",
            ["re.product/drg.install"] = "DrgInstallView",
            ["re.product/drg.play"] = "DrgPlayView",
            ["re.product/drg.mods.add"] = "DrgModsView",
            ["re.product/drg.mods.install"] = "DrgIntegrationView",
            ["re.product/drg.mods.list"] = "DrgModsView",
            ["re.product/drg.mods.enable"] = "DrgModsView",
            ["re.product/drg.mods.disable"] = "DrgModsView",
            ["re.product/drg.mods.remove"] = "DrgModsView",
            ["re.product/drg.mods.order"] = "DrgModsView",
            ["re.product/drg.mods.update"] = "DrgModsView",
            ["re.product/drg.mods.outdated"] = "DrgModsView",
            ["re.product/drg.mods.apply"] = "DrgIntegrationView",
            ["re.product/drg.mods.uninstall"] = "DrgIntegrationView",
            ["re.product/drg.profiles.list"] = "DrgProfilesView",
            ["re.product/drg.profiles.create"] = "DrgProfileView",
            ["re.product/drg.profiles.clone"] = "DrgProfileView",
            ["re.product/drg.profiles.use"] = "DrgProfileView",
            ["re.product/drg.profiles.delete"] = "DrgProfileView",
        };

    [Fact]
    public async Task PassesGameConformanceAndRegistersPresence()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var report = ModuleConformance.Inspect(
            new DrgModule(), fixture.Host.Services, ModuleKind.Game);

        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("drg");
        fixture.Host.Games.Select(game => game.Id).Should().Contain("eco:drg");
        fixture.Host.DoctorProbes.Select(probe => probe.Id).Should().Contain("drg.local");
        fixture.Host.DaemonKinds.Should().BeEmpty();
    }

    [Fact]
    public async Task DeclaresEveryCommandWithItsPayloadType()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var declared = DeclaredRoutes();
        fixture.Host.Commands.Should().OnlyHaveUniqueItems(command => command.Route);
        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(declared);
        fixture.Host.Commands.Should().HaveCount(declared.Count);
        foreach (var (route, payloadType) in ExpectedPayloads)
        {
            fixture.Host.Commands.Single(command => command.Route == route)
                .Declaration.PayloadType.Should().Be(payloadType, route);
        }
    }

    [Fact]
    public async Task StatusPublishesTypedProfileIdentityAndExactNext()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        await fixture.Ok("--json", "drg", "profiles", "create", "default");

        var status = await fixture.Host.Games
            .Single(game => game.Id == "eco:drg")
            .InspectAsync();

        status.SelectedIdentity.Should().NotBeNull();
        status.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Profile);
        status.SelectedIdentity.Id.Should().Be("default");
        status.SelectedIdentity.DisplayName.Should().Be("default");
        status.Next.Should().StartWith("rl drg mods add");
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("drg mods add");
        status.NextCommand.Arguments.Should().Equal("--file", "<path>");
        var target = status.Targets.Single(item => item.Kind == GameTargetKind.Profile);
        target.Id.Should().Be("default");
        target.Kind.Should().Be(GameTargetKind.Profile);
        target.Active.Should().BeTrue();
        target.HasCapability(GameTargetCapabilities.Content).Should().BeTrue();
        target.HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
    }

    [Fact]
    public async Task TargetLifecycleCreatesAndDeletesAProfile()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single(contribution => contribution.Id == "eco:drg");
        var lifecycle = game.Should().BeAssignableTo<IGameTargetLifecycle>().Subject;

        var created = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("second"));
        var after = await game.InspectAsync();
        after.Targets.Should().Contain(target => target.Id == created.Id);
        var renamed = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("Friends")
            { Source = new(created.Id, GameTargetCapabilities.Rename) });
        renamed.Id.Should().Be(created.Id);
        renamed.Name.Should().Be("Friends");
        var copy = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("Solo")
            { Source = new(renamed.Id, GameTargetCapabilities.Duplicate) });
        copy.Id.Should().NotBe(renamed.Id);
        (await game.InspectAsync()).Targets.Single(t => t.Id == copy.Id).Name.Should().Be("Solo");

        await lifecycle.DeleteTargetAsync(created.Id);
        (await game.InspectAsync()).Targets
            .Should().NotContain(target => target.Id == created.Id);
    }

    [Fact]
    public async Task GamesContributionCarriesTheContentCapabilities()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();

        var game = fixture.Host.Games.Single(contribution => contribution.Id == "eco:drg");
        game.Should().BeAssignableTo<IContentGame>();
        game.Should().BeAssignableTo<IContentApply>();
        game.Should().BeAssignableTo<IContentDeployment>();
        var conflicts = game.Should().BeAssignableTo<IContentConflictKindSource>().Subject;
        conflicts.ConflictKindMap.Aliases.Keys.Should().Contain(
            [DrgContentGame.ConflictDuplicate, DrgContentGame.ConflictMissing]);
        conflicts.ConflictKindMap.Map(DrgContentGame.ConflictDuplicate)
            .Should().Be(ContentSortConflictKinds.Duplicate);
        conflicts.ConflictKindMap.Map(DrgContentGame.ConflictMissing)
            .Should().Be(ContentSortConflictKinds.Missing);
    }

    [Fact]
    public async Task StatusPublishesStoreIdentityAndLaunchCapabilities()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();

        var game = fixture.Host.Games.Should().ContainSingle().Subject;
        var status = await game.InspectAsync();

        status.OwningStore.Should().Be("steam");
        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be(ModuleKinds.Game);
        status.ExternalIdentity.Should().Be(new GameExternalIdentity(
            SteamIdentity.AppKind, "548430"));
        status.Capabilities.HasMods.Should().BeTrue();
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeFalse(
            "Steam owns the process and its exit");
        status.Capabilities.ManagesInstall.Should().BeFalse();
        status.Capabilities.ExternalStores.Should().Equal("steam");
        game.Should().BeAssignableTo<IExternalStoreGame>()
            .Which.ExternalStores.Should().Equal("steam");
    }

    [Fact]
    public async Task DeploymentInspectsTheInstallWithoutWriting()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var game = fixture.Host.Games
            .Single(contribution => contribution.Id == "eco:drg")
            .Should().BeAssignableTo<IContentDeployment>().Subject;

        var state = await game.InspectAsync("default");

        state.Files.Should().BeEmpty();
        state.Conflicts.Should().BeEmpty();
        File.Exists(Path.Combine(fixture.LayoutRoot, "deployment", "install", "lockfile.json"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task DeploymentPlanWithoutTheMainPakRefusesBeforeBuilding()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(mainPak: false);
        var game = fixture.Host.Games
            .Single(contribution => contribution.Id == "eco:drg")
            .Should().BeAssignableTo<IContentDeployment>().Subject;

        var act = () => game.PlanAsync("default");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*FSD-WindowsNoEditor.pak is missing*");
    }

    [Fact]
    public async Task StatusWithoutSteamIsLocalAndTyped()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var run = await fixture.Ok("--json", "drg", "status");
        var payload = DrgModuleFixture.Payload(run);
        var status = payload.GetProperty("status");
        status.GetProperty("steamFound").GetBoolean().Should().BeFalse();
        status.GetProperty("app").GetProperty("installed").GetBoolean().Should().BeFalse();
        status.GetProperty("next").GetString().Should().StartWith("Install Deep Rock Galactic");
        payload.GetProperty("warnings").GetArrayLength().Should().Be(0);
        fixture.Http.Requests.Should().BeEmpty("status is a purely local read");
    }

    [Fact]
    public async Task StatusWithoutSteamKeepsTheDiscoveryReportSearchedRoot()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var run = await fixture.Ok("--json", "drg", "status");
        var discovery = DrgModuleFixture.Payload(run)
            .GetProperty("status")
            .GetProperty("discovery");

        discovery.GetProperty("root").ValueKind.Should().Be(JsonValueKind.Null);
        discovery.GetProperty("searched").EnumerateArray()
            .Select(root => root.GetString())
            .Should().Contain(fixture.SteamRoot);
        discovery.GetProperty("detail").GetString().Should().Contain("Steam was not found");
    }

    [Fact]
    public async Task StatusWithFakeSteamReportsTheInstall()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "drg", "status");
        var status = DrgModuleFixture.Payload(run).GetProperty("status");
        status.GetProperty("steamFound").GetBoolean().Should().BeTrue();
        status.GetProperty("steamRoot").GetString().Should().Be(fixture.SteamRoot);
        status.GetProperty("app").GetProperty("installed").GetBoolean().Should().BeTrue();
        status.GetProperty("app").GetProperty("mainPakPresent").GetBoolean().Should().BeTrue();
        status.GetProperty("integration").GetProperty("installed").GetBoolean().Should().BeFalse();
        status.GetProperty("next").GetString().Should().StartWith("rl drg mods add");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallPreviewsSteamWithoutLaunchConsent()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(appInstalled: false);

        var run = await fixture.Ok("--json", "drg", "install");

        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("action").GetString().Should().Be("preview");
        payload.GetProperty("command").GetString().Should().Contain("steam://install/548430");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallRefusesWhenSteamIsMissing()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var run = await fixture.Host.RunAsync("--json", "drg", "install");

        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.steam-missing");
        (run.StandardOutput + run.StandardError).Should().Contain("supported only through Steam");
    }

    [Fact]
    public async Task ProfilesCreateUseListAndDeleteThroughTheParser()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var empty = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "profiles", "list"));
        empty.GetProperty("profiles").GetArrayLength().Should().Be(0);
        empty.GetProperty("active").ValueKind.Should().Be(JsonValueKind.Null);

        var created = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "create", "alpha"));
        created.GetProperty("profile").GetProperty("name").GetString().Should().Be("alpha");
        created.GetProperty("profile").GetProperty("readable").GetBoolean().Should().BeTrue();
        created.GetProperty("previous").ValueKind.Should().Be(JsonValueKind.Null);

        await fixture.Ok("--json", "drg", "profiles", "create", "beta");
        var both = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "profiles", "list"));
        both.GetProperty("profiles").GetArrayLength().Should().Be(2);
        both.GetProperty("active").ValueKind.Should().Be(JsonValueKind.Null);

        var used = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "use", "alpha", "--yes"));
        used.GetProperty("profile").GetProperty("name").GetString().Should().Be("alpha");
        used.GetProperty("previous").ValueKind.Should().Be(JsonValueKind.Null);

        var switched = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "use", "beta", "--yes"));
        switched.GetProperty("previous").GetString().Should().Be("alpha");

        var activeDelete = await fixture.Host.RunAsync(
            "--json", "drg", "profiles", "delete", "beta", "--yes");
        activeDelete.Succeeded.Should().BeFalse();
        (activeDelete.StandardOutput + activeDelete.StandardError)
            .Should().Contain("is active");

        var deleted = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "delete", "alpha", "--yes"));
        deleted.GetProperty("profile").GetProperty("name").GetString().Should().Be("alpha");

        var remaining = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "list"));
        remaining.GetProperty("profiles").GetArrayLength().Should().Be(1);
        remaining.GetProperty("active").GetString().Should().Be("beta");
        Directory.Exists(Path.Combine(fixture.ProfilesRoot, "alpha")).Should().BeFalse();
    }

    [Fact]
    public async Task ProfileCloneCopiesModsAndRejectsEscapingNames()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = fixture.CreatePak();

        await fixture.Ok("--json", "drg", "profiles", "create", "alpha");
        await fixture.Ok("--json", "drg", "profiles", "use", "alpha", "--yes");
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");

        var clone = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "profiles", "clone", "alpha", "beta"));
        clone.GetProperty("profile").GetProperty("name").GetString().Should().Be("beta");
        clone.GetProperty("profile").GetProperty("mods").GetInt32().Should().Be(1);
        clone.GetProperty("profile").GetProperty("enabled").GetInt32().Should().Be(1);

        await fixture.Ok("--json", "drg", "profiles", "use", "beta", "--yes");
        var listing = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "mods", "list"));
        listing.GetProperty("profile").GetString().Should().Be("beta");
        listing.GetProperty("mods").GetArrayLength().Should().Be(1);

        var escapingProfile = await fixture.Host.RunAsync(
            "drg", "profiles", "create", "../escape");
        escapingProfile.Succeeded.Should().BeFalse();
        (escapingProfile.StandardOutput + escapingProfile.StandardError)
            .Should().Contain("Invalid DRG profile name");
        Directory.Exists(Path.Combine(fixture.Paths.Data, "escape")).Should().BeFalse();

        var nestedProfile = await fixture.Host.RunAsync("drg", "profiles", "create", "bad/name");
        nestedProfile.Succeeded.Should().BeFalse();
        (nestedProfile.StandardOutput + nestedProfile.StandardError)
            .Should().Contain("Invalid DRG profile name");
    }

    [Fact]
    public async Task ModsAddRequiresWriteConsentAndStoresOneBlob()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = fixture.CreatePak();

        var refused = await fixture.Host.RunAsync("--json", "drg", "mods", "add", pak);
        refused.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(refused).Should().Be("drg.write-not-allowed");
        File.Exists(Path.Combine(fixture.LayoutRoot, "active-profile")).Should().BeFalse();
        Directory.Exists(fixture.LibraryRoot).Should().BeFalse();

        var added = await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");
        var payload = DrgModuleFixture.Payload(added);
        payload.GetProperty("profile").GetString().Should().Be(DrgProfiles.DefaultName);
        payload.GetProperty("add").GetProperty("added")[0].GetProperty("name").GetString()
            .Should().Be("Test");
        payload.GetProperty("mods")[0].GetProperty("enabled").GetBoolean().Should().BeTrue();
        payload.GetProperty("mods")[0].GetProperty("order").GetInt32().Should().Be(0);

        var sha256 = payload.GetProperty("mods")[0].GetProperty("sha256").GetString()!;
        File.Exists(Path.Combine(fixture.LibraryRoot, sha256 + ".pak")).Should().BeTrue();
        Directory.EnumerateFiles(fixture.LibraryRoot).Should().ContainSingle();
        fixture.Http.Requests.Should().BeEmpty("a local pak never needs the network");
    }

    [Fact]
    public async Task ModsCommandsExposeOptionalFileParameterAndStageSelectedFile()
    {
        var selectedFiles = new TestSelectedFileAccess();
        await using var fixture = await DrgModuleFixture.StartAsync(
            steam: false, selectedFiles: selectedFiles);
        foreach (var route in new[] { "re.product/drg.mods.add", "re.product/drg.mods.install" })
        {
            var declaration = fixture.Host.Commands
                .Single(command => command.Route == route).Declaration;
            var sources = declaration.Params.Single(param => param.Name == "sources");
            sources.Kind.Should().Be(ParamKind.Argument);
            sources.Required.Should().BeFalse();
            sources.Control.Should().Be(ParamControl.Text);
            var file = declaration.Params.Single(param => param.Name == "file");
            file.Kind.Should().Be(ParamKind.Option);
            file.Required.Should().BeFalse();
            file.Control.Should().Be(ParamControl.File);
        }

        var pak = fixture.CreatePak("Selected.pak");
        var added = await fixture.Ok(
            "--json", "drg", "mods", "add", "--file", pak, "--allow-write");
        var payload = DrgModuleFixture.Payload(added);
        payload.GetProperty("mods")[0].GetProperty("name").GetString().Should().Be("Selected");
        payload.GetProperty("mods")[0].GetProperty("source").GetString()
            .Should().Be(Path.GetFullPath(pak));
        var request = selectedFiles.Stages.Should().ContainSingle().Subject;
        Path.GetFullPath(request.SourcePath).Should().Be(Path.GetFullPath(pak));
        Path.GetFullPath(request.DestinationRoot).Should().StartWith(
            Path.GetFullPath(Path.Combine(fixture.LayoutRoot, "cache", "staging")));
        Directory.Exists(request.DestinationRoot).Should().BeFalse();
        selectedFiles.StagedPaths.Should().OnlyContain(path => !File.Exists(path));

        fixture.Processes.Set("FSD-Win64-Shipping", 4242);
        var installPak = fixture.CreatePak("Installed.pak");
        await fixture.Ok(
            "--json", "drg", "mods", "install", "--file", installPak, "--allow-write");
        var installRequest = selectedFiles.Stages.Should().HaveCount(2).And.Subject.Last();
        Path.GetFullPath(installRequest.SourcePath).Should().Be(Path.GetFullPath(installPak));
        Directory.Exists(installRequest.DestinationRoot).Should().BeFalse();
        selectedFiles.StagedPaths.Should().OnlyContain(path => !File.Exists(path));
    }

    [Fact]
    public async Task ModsAddRequiresSourceOrFileAndRefusesRawLocalPathsWithSelectedFileSeam()
    {
        var selectedFiles = new TestSelectedFileAccess();
        await using var fixture = await DrgModuleFixture.StartAsync(
            steam: false, selectedFiles: selectedFiles);

        var empty = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", "--allow-write");
        empty.Succeeded.Should().BeFalse();
        (empty.StandardOutput + empty.StandardError)
            .Should().Contain("At least one mod source or --file is required");

        var pak = fixture.CreatePak("Raw.pak");
        var raw = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", pak, "--allow-write");
        raw.Succeeded.Should().BeFalse();
        (raw.StandardOutput + raw.StandardError)
            .Should().Contain("must be passed with --file");
        selectedFiles.Stages.Should().BeEmpty();
    }

    [Fact]
    public async Task ModsAddStillAcceptsDirectUrlAndModIoLinkSources()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var directBytes = await File.ReadAllBytesAsync(fixture.CreatePak("Direct.pak"));
        const string directUrl = "https://cdn.test/Direct.pak";
        fixture.Http.Map(
            request => request.RequestUri == new Uri(directUrl),
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(directBytes),
            });

        var modIoBytes = await File.ReadAllBytesAsync(fixture.CreatePak("ModHub.pak"));
        const string downloadUrl = "https://cdn.test/ModHub.pak";
        fixture.Http.Map(
            "https://mod.io/v1/games/@drg/mods/@mod-hub",
            $$"""
            {
              "id": 1792770,
              "name": "Mod Hub",
              "name_id": "mod-hub",
              "dependencies": false,
              "modfile": {
                "id": 4904179,
                "filename": "ModHub.pak",
                "filesize": {{modIoBytes.Length}},
                "version": "1.2.5",
                "download": { "binary_url": "{{downloadUrl}}" }
              }
            }
            """);
        fixture.Http.Map(
            request => request.RequestUri == new Uri(downloadUrl),
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(modIoBytes),
            });

        var direct = await fixture.Ok(
            "--json", "drg", "mods", "add", directUrl, "--allow-network", "--allow-write");
        DrgModuleFixture.Payload(direct).GetProperty("add").GetProperty("added")[0]
            .GetProperty("name").GetString().Should().Be("Direct");

        var modIo = await fixture.Ok(
            "--json", "drg", "mods", "add", "https://mod.io/g/drg/m/mod-hub",
            "--allow-network", "--allow-write");
        DrgModuleFixture.Payload(modIo).GetProperty("add").GetProperty("added")[0]
            .GetProperty("name").GetString().Should().Be("Mod Hub");

        var listing = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "list"));
        listing.GetProperty("mods").EnumerateArray()
            .Select(mod => mod.GetProperty("name").GetString())
            .Should().BeEquivalentTo(["Direct", "Mod Hub"]);
    }

    [Fact]
    public async Task ModsEnableDisableAndRemoveRoundTrip()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = fixture.CreatePak();

        var added = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write"));
        var sha256 = added.GetProperty("mods")[0].GetProperty("sha256").GetString()!;
        var library = Path.Combine(fixture.LibraryRoot, sha256 + ".pak");

        var disabled = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "disable", "Test"));
        disabled.GetProperty("mods")[0].GetProperty("enabled").GetBoolean().Should().BeFalse();

        var enabled = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "enable", "all"));
        enabled.GetProperty("mods")[0].GetProperty("enabled").GetBoolean().Should().BeTrue();

        var refused = await fixture.Host.RunAsync("--json", "drg", "mods", "remove", "Test");
        refused.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(refused).Should().Be("drg.confirmation-required");

        var removed = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "remove", "Test", "--yes"));
        removed.GetProperty("mods").GetArrayLength().Should().Be(0);
        File.Exists(library).Should().BeTrue("removing an entry keeps the shared library blob");

        var listing = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "mods", "list"));
        listing.GetProperty("mods").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ModsAddRejectsAMalformedPakWithoutWriting()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var valid = fixture.CreatePak();
        var broken = fixture.CreateInvalidPak();

        var single = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", broken, "--allow-write");
        single.Succeeded.Should().BeFalse();
        (single.StandardOutput + single.StandardError)
            .Should().Contain("not a readable Unreal pak");
        var afterSingle = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "list"));
        afterSingle.GetProperty("mods").GetArrayLength().Should().Be(0);

        var paired = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", $"{valid},{broken}", "--allow-write");
        paired.Succeeded.Should().BeFalse();
        (paired.StandardOutput + paired.StandardError)
            .Should().Contain("not a readable Unreal pak");
        var afterPaired = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "list"));
        afterPaired.GetProperty("mods").GetArrayLength().Should().Be(0);
        if (Directory.Exists(fixture.LibraryRoot))
            Directory.EnumerateFiles(fixture.LibraryRoot).Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ModsAddRefusesDuplicateAndEscapingNames()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var valid = fixture.CreatePak();
        var other = fixture.CreatePak("Other.pak");

        var duplicate = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", $"{valid},{valid}", "--allow-write");
        duplicate.Succeeded.Should().BeFalse();
        (duplicate.StandardOutput + duplicate.StandardError)
            .Should().Contain("already in profile");

        var escaping = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", valid, "--name", "../evil", "--allow-write");
        escaping.Succeeded.Should().BeFalse();
        (escaping.StandardOutput + escaping.StandardError)
            .Should().Contain("Invalid mod name");

        var namedPair = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", $"{valid},{other}", "--name", "Chosen",
            "--allow-write");
        namedPair.Succeeded.Should().BeFalse();
        (namedPair.StandardOutput + namedPair.StandardError)
            .Should().Contain("--name can only be used");

        var listing = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "mods", "list"));
        listing.GetProperty("mods").GetArrayLength().Should().Be(0);
        if (Directory.Exists(fixture.LibraryRoot))
            Directory.EnumerateFiles(fixture.LibraryRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task ModsVerifyDetectsATamperedLibraryBlob()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = fixture.CreatePak();
        var added = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write"));
        var sha256 = added.GetProperty("mods")[0].GetProperty("sha256").GetString()!;
        var library = Path.Combine(fixture.LibraryRoot, sha256 + ".pak");
        File.WriteAllBytes(library, [9, 9, 9]);

        var verify = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "mods", "verify"));
        var report = verify.GetProperty("report");
        report.GetProperty("checked").GetInt32().Should().Be(1);
        report.GetProperty("failed").GetInt32().Should().Be(1);
        report.GetProperty("entries")[0].GetProperty("ok").GetBoolean().Should().BeFalse();
        report.GetProperty("entries")[0].GetProperty("detail").GetString()
            .Should().Contain("SHA-256");
    }

    [Fact]
    public async Task BackupsIgnoreASidecarWhoseIdEscapesTheStore()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var backups = Path.Combine(fixture.LayoutRoot, "backups");
        Directory.CreateDirectory(backups);
        File.WriteAllText(
            Path.Combine(backups, "evil.json"),
            """
            {
              "id": "../../outside",
              "profile": "default",
              "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
              "size": 4,
              "createdAt": "2026-01-01T00:00:00Z"
            }
            """);
        File.WriteAllBytes(Path.Combine(fixture.Paths.Data, "outside.pak"), [1, 2, 3, 4]);

        var payload = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "backups"));

        payload.GetProperty("backups").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ModsGcRequiresConsentAndDryRunKeepsTheBlob()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = fixture.CreatePak();
        var added = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write"));
        var sha256 = added.GetProperty("mods")[0].GetProperty("sha256").GetString()!;
        var library = Path.Combine(fixture.LibraryRoot, sha256 + ".pak");
        await fixture.Ok("--json", "drg", "mods", "remove", "Test", "--yes");

        var refused = await fixture.Host.RunAsync("--json", "drg", "mods", "gc");
        refused.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(refused).Should().Be("drg.gc-not-allowed");

        var dry = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "mods", "gc", "--dry-run"));
        var dryReport = dry.GetProperty("report");
        dryReport.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        dryReport.GetProperty("orphaned").GetInt32().Should().Be(1);
        dryReport.GetProperty("removed").GetArrayLength().Should().Be(1);
        File.Exists(library).Should().BeTrue("--dry-run must not delete anything");

        var deleted = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "gc", "--allow-write", "--yes"));
        deleted.GetProperty("report").GetProperty("dryRun").GetBoolean().Should().BeFalse();
        deleted.GetProperty("report").GetProperty("removed").GetArrayLength().Should().Be(1);
        File.Exists(library).Should().BeFalse();
    }

    [Fact]
    public async Task ModsApplyRefusesMissingConsentAndMissingGame()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var refused = await fixture.Host.RunAsync("--json", "drg", "mods", "apply");
        refused.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(refused).Should().Be("drg.write-not-allowed");

        var empty = await fixture.Host.RunAsync("--json", "drg", "mods", "apply", "--allow-write");
        empty.Succeeded.Should().BeFalse();
        (empty.StandardOutput + empty.StandardError).Should().Contain("no enabled mods");

        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");
        var noGame = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "apply", "--allow-write");
        noGame.Succeeded.Should().BeFalse();
        (noGame.StandardOutput + noGame.StandardError)
            .Should().Contain("Deep Rock Galactic is not installed");
    }

    [Fact]
    public async Task ModsApplyWithoutProviderBuildsAPlainPak()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(withProvider: false);
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");

        var run = await fixture.Ok("--json", "drg", "mods", "apply", "--allow-write");

        var apply = DrgModuleFixture.Payload(run).GetProperty("apply");
        apply.GetProperty("installed").GetBoolean().Should().BeTrue();
        File.Exists(fixture.ModsPak).Should().BeTrue();
        File.Exists(fixture.RuntimeFile).Should().BeFalse(
            "the official build must not install a runtime file without a provider");
    }

    [Fact]
    public async Task ModsApplyWithAProviderInstallsItsRuntimeFile()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");

        await fixture.Ok("--json", "drg", "mods", "apply", "--allow-write");

        File.Exists(fixture.ModsPak).Should().BeTrue();
        File.Exists(fixture.RuntimeFile).Should().BeTrue(
            "the provider module exports the runtime file through the plugin broker");
    }

    [Fact]
    public async Task TwoProvidersRefuseApplyInsteadOfBuildingAPlainPak()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(secondProvider: true);
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");

        var run = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "apply", "--allow-write");

        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.provider-conflict");
        File.Exists(fixture.ModsPak).Should().BeFalse("a conflict must not write a plain pak");
        File.Exists(fixture.RuntimeFile).Should().BeFalse();
    }

    [Fact]
    public async Task ModsUninstallNeedsConfirmationAndReportsNoIntegration()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var refused = await fixture.Host.RunAsync("--json", "drg", "mods", "uninstall");
        refused.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(refused).Should().Be("drg.confirmation-required");

        var uninstall = DrgModuleFixture.Payload(
            await fixture.Ok("--json", "drg", "mods", "uninstall", "--yes"));
        uninstall.GetProperty("uninstall").GetProperty("removed").GetBoolean().Should().BeFalse();
        uninstall.GetProperty("uninstall").GetProperty("detail").GetString()
            .Should().Contain("No integration pak is installed");
        uninstall.GetProperty("state").GetProperty("installed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task PlayPreviewsWithoutLaunchConsent()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();

        var run = await fixture.Ok(
            "--json", "drg", "play", "--args", "-novid -windowed");
        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("preview").GetBoolean().Should().BeTrue();
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("action").GetString().Should().Be("preview");
        payload.GetProperty("arguments").EnumerateArray()
            .Select(argument => argument.GetString())
            .Should().Equal("-novid", "-windowed");
        payload.GetProperty("command").GetString().Should()
            .Contain("-applaunch 548430")
            .And.Contain("-novid");
        payload.GetProperty("integration").GetProperty("installed").GetBoolean().Should().BeFalse();
        fixture.Plays.Started.Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PlayRefusesAStalePakWithoutWriteConsent()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(mainPak: false);
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");
        fixture.WriteStaleIntegrationPak();

        var status = DrgModuleFixture.Payload(await fixture.Ok("--json", "drg", "status"))
            .GetProperty("status");
        status.GetProperty("integration").GetProperty("kind").GetString()
            .Should().Be("Stale");

        var run = await fixture.Host.RunAsync("--json", "drg", "play");
        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.pak-stale");
        DrgModuleFixture.ErrorMessage(run).Should()
            .Contain("mods_P.pak was built")
            .And.NotContain("rl drg play");
        DrgModuleFixture.Payload(run).GetProperty("next").GetString()
            .Should().Be("rl drg play --allow-launch --allow-write");
        File.Exists(fixture.ModsPak).Should().BeTrue("a refusal must not touch the pak");
    }

    [Fact]
    public async Task PlayReportsAStaleRebuildFailureWithACodeAndNext()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(mainPak: false);
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");
        fixture.WriteStaleIntegrationPak();

        var run = await fixture.Host.RunAsync("--json", "drg", "play", "--allow-write");

        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.pak-rebuild-failed");
        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("next").GetString()
            .Should().Be("rl drg mods apply --allow-write");
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("error").GetString().Should()
            .Contain("FSD-WindowsNoEditor.pak is missing");
    }

    [Fact]
    public async Task PlayRefusesWhileTheGameIsRunning()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        fixture.Processes.Set("FSD-Win64-Shipping", 4242);

        var run = await fixture.Host.RunAsync("--json", "drg", "play");

        run.Succeeded.Should().BeFalse();
        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("accepted").GetBoolean().Should().BeFalse();
        payload.GetProperty("action").GetString().Should().Be("refused");
        payload.GetProperty("error").GetString().Should().Contain("already running");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DoctorWithoutSteamReportsTheBlockingChecks()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var run = await fixture.Ok("--json", "drg", "doctor");
        var report = DrgModuleFixture.Payload(run).GetProperty("report");

        report.GetProperty("healthy").GetBoolean().Should().BeFalse();
        CheckStatus(report, "drg.steam").Should().Be("fail");
        CheckStatus(report, "drg.game").Should().Be("fail");
        CheckStatus(report, "drg.main-pak").Should().Be("fail");
        CheckStatus(report, "drg.profile").Should().Be("fail");
        fixture.Http.Requests.Should().BeEmpty("doctor is a local read");
    }

    [Fact]
    public async Task DoctorIsHealthyWithAnInstallAndReadableProfile()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var pak = fixture.CreatePak();
        await fixture.Ok("--json", "drg", "mods", "add", pak, "--allow-write");

        var run = await fixture.Ok("--json", "drg", "doctor");
        var report = DrgModuleFixture.Payload(run).GetProperty("report");

        report.GetProperty("healthy").GetBoolean().Should().BeTrue();
        foreach (var check in report.GetProperty("checks").EnumerateArray())
        {
            check.GetProperty("status").GetString()!.ToLowerInvariant()
                .Should().NotBe("fail", check.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MalformedProfileIsReportedNotTreatedAsEmpty()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        fixture.WriteMalformedActiveProfile();
        var pak = fixture.CreatePak();

        var statusRun = await fixture.Ok("--json", "drg", "status");
        var status = DrgModuleFixture.Payload(statusRun).GetProperty("status");
        status.GetProperty("activeProfile").GetProperty("readable").GetBoolean().Should().BeFalse();
        DrgModuleFixture.Payload(statusRun).GetProperty("warnings").EnumerateArray()
            .Select(warning => warning.GetString())
            .Should().Contain(message => message!.Contains("cannot be read"));

        var doctorRun = await fixture.Ok("--json", "drg", "doctor");
        var report = DrgModuleFixture.Payload(doctorRun).GetProperty("report");
        report.GetProperty("healthy").GetBoolean().Should().BeFalse();
        CheckStatus(report, "drg.profile").Should().Be("fail");
        CheckDetail(report, "drg.profile").Should().Contain("cannot be read");

        var add = await fixture.Host.RunAsync(
            "--json", "drg", "mods", "add", pak, "--allow-write");
        add.Succeeded.Should().BeFalse();
        (add.StandardOutput + add.StandardError).Should().Contain("not readable JSON");
        Directory.Exists(fixture.LibraryRoot).Should().BeFalse();
    }

    private static string CheckStatus(JsonElement report, string code) =>
        report.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("code").GetString() == code)
            .GetProperty("status")
            .GetString()!
            .ToLowerInvariant();

    private static string CheckDetail(JsonElement report, string code) =>
        report.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("code").GetString() == code)
            .GetProperty("detail")
            .GetString()!;

    [Fact]
    public async Task UpdateCapabilityAnswersForAnEmptyProfileWithoutALie()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);

        var update = fixture.Host.Games.Should().ContainSingle().Subject
            .Should().BeAssignableTo<IContentUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.GameId.Should().Be("eco:drg");
        check.Available.Should().BeFalse();
        check.Changes.Should().BeEmpty();
        check.Summary.Should().Contain("mod.io");

        var applied = await update.ApplyAsync(
            new ContentUpdateApplyRequest("eco:drg", Confirmed: true));

        applied.Updated.Should().BeFalse();
        applied.Applied.Should().Be(0);

        var wrongGame = () => update.ApplyAsync(
            new ContentUpdateApplyRequest("eco:terraria", Confirmed: true));
        await wrongGame.Should().ThrowAsync<ContentUpdateException>()
            .Where(exception => exception.Code == ContentUpdateErrorCodes.ApplyFailed);
    }

    [Fact]
    public async Task PlayStopsWhenTheComposedLaunchGateBlocks()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance default"));
        await using var fixture = await DrgModuleFixture.StartAsync(launchGate: gate);

        var run = await fixture.Host.RunAsync("--json", "drg", "play", "--allow-launch");

        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.launch-blocked");
        DrgModuleFixture.ErrorMessage(run).Should()
            .Contain("could not be recovered")
            .And.NotContain("rl content status");
        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("next").GetString()
            .Should().Be("rl content status --instance default");
        payload.GetProperty("action").GetString().Should().Be("refused");
        gate.Calls.Should().Be(1);
        gate.InstanceIds.Should().Equal("default");
    }

    [Fact]
    public async Task PlayBlockedCarriesGateWarningsInTypedPayload()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(
            false,
            "The interrupted content deployment could not be recovered.",
            "rl content status --instance default")
        {
            Warnings = ["The interrupted deployment was recovered."],
        });
        await using var fixture = await DrgModuleFixture.StartAsync(launchGate: gate);

        var run = await fixture.Host.RunAsync("--json", "drg", "play", "--allow-launch");

        run.Succeeded.Should().BeFalse();
        DrgModuleFixture.ErrorCode(run).Should().Be("drg.launch-blocked");
        var payload = DrgModuleFixture.Payload(run);
        payload.GetProperty("warning").GetString().Should()
            .Contain("interrupted deployment was recovered");
        payload.GetProperty("next").GetString()
            .Should().Be("rl content status --instance default");
    }

    [Fact]
    public async Task PlayLaunchesWhenTheComposedLaunchGateAllows()
    {
        var gate = new ScriptedLaunchGate(new LaunchGateDecision(true)
        {
            Warnings = ["The interrupted deployment was completed."],
        });
        await using var fixture = await DrgModuleFixture.StartAsync(launchGate: gate);

        var run = await fixture.Ok("--json", "drg", "play", "--allow-launch");
        var payload = DrgModuleFixture.Payload(run);

        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        payload.GetProperty("action").GetString().Should().Be("external-handoff");
        payload.GetProperty("warning").GetString().Should()
            .Contain("interrupted deployment was completed");
        gate.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PlayAcceptedHandoffStartsAnExternalPlayWatch()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "drg", "play", "--allow-launch");
        var payload = DrgModuleFixture.Payload(run);

        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        payload.GetProperty("action").GetString().Should().Be("external-handoff");
        var watch = fixture.Plays.Started.Should().ContainSingle().Subject;
        watch.Start.GameId.Should().Be(DrgGameStatus.EcosystemId);
        watch.Start.GameName.Should().Be(DrgSteam.DisplayName);
        watch.Start.InstanceId.Should().Be(DrgProfiles.DefaultName);
        watch.Start.InstanceName.Should().Be(DrgProfiles.DefaultName);
        watch.Start.AccountId.Should().BeNull();
        watch.Start.Version.Should().Be("1234567");
        watch.Start.Loader.Should().BeNull();
        watch.Start.Source.Should().Be(PlaySessionSources.External);
        watch.Start.Tracking.Should().Be(PlayTrackingModes.External);
        watch.Evidence.Names.Should().Contain("FSD-Win64-Shipping");
    }

    [Fact]
    public async Task PlayRefusalDoesNotStartAnExternalPlayWatch()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        fixture.Processes.Set("FSD-Win64-Shipping", 4242);

        var run = await fixture.Host.RunAsync("--json", "drg", "play", "--allow-launch");

        run.Succeeded.Should().BeFalse();
        fixture.Plays.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task PlayRecordingFailureWarnsWithoutFailingTheAcceptedHandoff()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        fixture.Plays.ThrowOnBegin = true;

        var run = await fixture.Ok("--json", "drg", "play", "--allow-launch");
        var payload = DrgModuleFixture.Payload(run);

        payload.GetProperty("accepted").GetBoolean().Should().BeTrue();
        payload.GetProperty("action").GetString().Should().Be("external-handoff");
        payload.GetProperty("warning").GetString().Should()
            .Contain("external play session was not recorded");
    }

    private sealed class ScriptedLaunchGate(LaunchGateDecision decision) : IGameLaunchGate
    {
        public int Calls { get; private set; }

        public List<string?> InstanceIds { get; } = [];

        public Task<LaunchGateDecision> PrepareLaunchAsync(
            string gameId,
            string? instanceId,
            CancellationToken ct = default)
        {
            Calls++;
            InstanceIds.Add(instanceId);
            return Task.FromResult(decision);
        }
    }
}
