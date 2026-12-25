using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft.Tests;

/// <summary>The module must pass game conformance, declare the exact command surface, and drive the
/// real host for first-run, instance and launch behavior. These tests are the product-layer
/// counterpart to Re.Eco.Minecraft.Tests: they exercise the shipping adapters rather than the
/// ecosystem's pure command/plan interfaces.</summary>
public sealed class MinecraftModuleTests
{
    private static string[] DeclaredRoutes() =>
        typeof(MinecraftModule).Assembly.GetTypes()
            .Select(type => type.GetCustomAttributes(
                typeof(CommandAttribute), inherit: false))
            .Where(attributes => attributes.Length != 0)
            .Select(attributes => ((CommandAttribute)attributes[0]).Id)
            .ToArray();

    [Fact]
    public async Task ConformanceToleratesAStagedReplacementAndDeclaresEveryCommand()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        // The host has already registered this module, exactly as an in-process module install does
        // when it stages a replacement. The second registration must not collide on the shared
        // netplay registry.
        var report = ModuleConformance.Inspect(
            new MinecraftModule(), fixture.Host.Services, ModuleKind.Game);
        report.IsValid.Should().BeTrue(
            string.Join("; ", report.Issues.Select(issue => issue.Message)));
        report.ModuleId.Should().Be("minecraft");

        var routes = fixture.Host.Commands.Select(command => command.Route).ToArray();
        routes.Should().OnlyHaveUniqueItems(
            "a command route may be registered exactly once");
        routes.Should().BeEquivalentTo(
            DeclaredRoutes(),
            "assembly scanning must register exactly the attributed commands");
        fixture.Host.DaemonKinds.Should().BeEmpty(
            "the module registers no daemon submit handlers");
        fixture.Host.ShareGames.Find("eco:minecraft").Should().NotBeNull();
        fixture.Host.Services.Find<NetplayGameRegistry>()!.Find("minecraft").Should().NotBeNull();
    }

    [Theory]
    [InlineData("North Mods", "north-mods")]
    [InlineData("my_build.1", "my_build.1")]
    [InlineData("С друзьями", null)]
    public async Task WorkspaceBuildKeepsDisplayNameSeparateFromStorage(string name, string? expectedId)
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var lifecycle = (IGameTargetLifecycle)game;
        var created = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest(
            name, GameTargetKind.Instance, new Dictionary<string, string> { ["version"] = "1.21.4" }));
        var status = await game.InspectAsync();
        status.SelectedInstanceId.Should().Be(created.Id);
        var target = status.Targets.Single();
        target.Name.Should().Be(name);
        created.Facts["launch.kind"].Should().Be(MinecraftPlugin.Kind);
        created.Facts.Should().NotContainKey("launch.subject");
        target.Facts["launch.kind"].Should().Be(MinecraftPlugin.Kind);
        target.Facts["loader"].Should().Be("vanilla");
        target.Facts["loaderName"].Should().Be("Vanilla");
        target.Facts.Should().NotContainKey("group");
        Subtitle(target, status.Capabilities.Workspace!).Should().Equal("Vanilla", "1.21.4");
        MinecraftInstanceRules.IsSlug(created.Id).Should().BeTrue();
        if (expectedId is not null) created.Id.Should().Be(expectedId);
    }

    [Fact]
    public async Task WorkspaceCanRenameAndDuplicateBeforeFirstInstall()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var lifecycle = (IGameTargetLifecycle)game;
        var original = await lifecycle.CreateTargetAsync(new("Main", GameTargetKind.Instance,
            new Dictionary<string, string> { ["version"] = "1.21.4", ["group"] = "Friends" }));
        var renamed = await lifecycle.CreateTargetAsync(new("North", GameTargetKind.Instance)
            { Source = new(original.Id, GameTargetCapabilities.Rename) });
        renamed.Id.Should().Be(original.Id);
        var copy = await lifecycle.CreateTargetAsync(new("South", GameTargetKind.Instance)
            { Source = new(original.Id, GameTargetCapabilities.Duplicate) });
        copy.Id.Should().NotBe(renamed.Id);
        copy.Facts["group"].Should().Be("Friends");
        await lifecycle.DeleteTargetAsync(copy.Id);
        (await game.InspectAsync()).Targets.Single().Name.Should().Be("North");
    }

    [Fact]
    public async Task WorkspaceCreatesGroupedModdedInstanceWithoutReplacingDefault()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var original = await fixture.CreateInstanceAsync("Home");
        await ((IGameTargetSwitch)game).SelectTargetAsync(original);
        var capabilities = (await game.InspectAsync()).Capabilities;
        var workspace = capabilities.Workspace!;
        var uid = workspace.CreateFields
            .Single(field => field.Key == "loaderUid")
            .Choices!.Single(pair => pair.Value == "Fabric").Key;
        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(new GameTargetCreateRequest(
            "North", GameTargetKind.Instance, new Dictionary<string, string>
            {
                ["version"] = "1.21.4", ["loaderUid"] = uid, ["loaderVersion"] = "0.16.9",
                ["group"] = "  Friends  ",
            }));
        var ungrouped = await ((IGameTargetLifecycle)game).CreateTargetAsync(new GameTargetCreateRequest(
            "Plain", GameTargetKind.Instance, new Dictionary<string, string>
            {
                ["version"] = "1.21.1", ["group"] = "   ",
            }));
        var status = await game.InspectAsync();
        status.SelectedInstanceId.Should().Be(original);
        var instance = status.Targets.Single(t => t.Id == created.Id);
        instance.Facts["group"].Should().Be("Friends");
        instance.Facts["loader"].Should().Be("fabric");
        instance.Facts["loaderUid"].Should().Be(WellKnownUids.Fabric);
        instance.Facts["loaderVersion"].Should().Be("0.16.9");
        instance.Facts["loaderName"].Should().Be("Fabric");
        instance.Facts["loaderSummary"].Should().Be("Fabric 0.16.9");
        Subtitle(instance, workspace).Should().Equal("Fabric", "1.21.4");
        var plain = status.Targets.Single(t => t.Id == ungrouped.Id);
        plain.Facts.Should().NotContainKey("group");
        plain.Facts.Should().NotContainKey("loaderUid");
        plain.Facts.Should().NotContainKey("loaderVersion");
        plain.Facts["loader"].Should().Be("vanilla");
        plain.Facts["loaderName"].Should().Be("Vanilla");
        Subtitle(plain, workspace).Should().Equal("Vanilla", "1.21.1");
    }

    [Fact]
    public async Task WorkspaceCreateValidatesOptionsAtProvider()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var lifecycle = (IGameTargetLifecycle)game;
        var requests = new (string Description, GameTargetCreateRequest Request)[]
        {
            ("blank name", new GameTargetCreateRequest("   ", GameTargetKind.Instance,
                new Dictionary<string, string> { ["version"] = "1.21.4" })),
            ("wrong kind", new GameTargetCreateRequest("Profile Target", GameTargetKind.Profile,
                new Dictionary<string, string> { ["version"] = "1.21.4" })),
            ("missing version", new GameTargetCreateRequest("No Version", GameTargetKind.Instance,
                new Dictionary<string, string>())),
            ("blank version", new GameTargetCreateRequest("Blank Version", GameTargetKind.Instance,
                new Dictionary<string, string> { ["version"] = "   " })),
            ("invalid version", new GameTargetCreateRequest("Bad Version", GameTargetKind.Instance,
                new Dictionary<string, string> { ["version"] = "1.21 bad" })),
            ("unknown option", new GameTargetCreateRequest("Unknown Option", GameTargetKind.Instance,
                new Dictionary<string, string>
                {
                    ["version"] = "1.21.4", ["loader"] = WellKnownUids.Fabric,
                })),
            ("loader uid without version",
                new GameTargetCreateRequest("No Loader Version", GameTargetKind.Instance,
                    new Dictionary<string, string>
                    {
                        ["version"] = "1.21.4", ["loaderUid"] = WellKnownUids.Fabric,
                    })),
            ("loader version without uid",
                new GameTargetCreateRequest("No Loader Uid", GameTargetKind.Instance,
                    new Dictionary<string, string>
                    {
                        ["version"] = "1.21.4", ["loaderVersion"] = "0.16.9",
                    })),
            ("unsupported loader", new GameTargetCreateRequest("Unsupported Loader", GameTargetKind.Instance,
                new Dictionary<string, string>
                {
                    ["version"] = "1.21.4", ["loaderUid"] = "rift", ["loaderVersion"] = "1.0",
                })),
            ("invalid loader version",
                new GameTargetCreateRequest("Bad Loader Version", GameTargetKind.Instance,
                    new Dictionary<string, string>
                    {
                        ["version"] = "1.21.4", ["loaderUid"] = WellKnownUids.Fabric,
                        ["loaderVersion"] = "0.16 bad",
                    })),
            ("long group", new GameTargetCreateRequest("Long Group", GameTargetKind.Instance,
                new Dictionary<string, string>
                {
                    ["version"] = "1.21.4", ["group"] = new string('x', 65),
                })),
        };
        foreach (var (description, request) in requests)
        {
            var refusal = await FluentActions
                .Awaiting(() => lifecycle.CreateTargetAsync(request))
                .Should().ThrowAsync<GameTargetException>(
                    $"the provider must refuse {description}");
            refusal.Which.Code.Should().Be(GameTargetErrorCodes.NoCreate, description);
        }
        (await game.InspectAsync()).Targets.Should().BeEmpty(
            "refused creations must not leave an instance behind");
    }

    [Fact]
    public async Task BackgroundLogFollowIsRefusedWithATypedCode()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "--json", "minecraft", "logs", "follow", "--background");

        run.Succeeded.Should().BeFalse();
        var error = MinecraftModuleFixture.Error(run.StandardOutput);
        error.GetProperty("code").GetString().Should().Be("minecraft.background-unavailable");
        error.GetProperty("message").GetString().Should().Contain("Background operations");
    }

    [Fact]
    public void StatusViewKeepsItsFetchPageEmblemAndNext()
    {
        var view = new StatusView(
            "1.0", "/data", null, null, 0, 0, false, "rl minecraft play");

        var fetch = view.Fetch();

        fetch.Heading.Should().Be("Rook");
        fetch.Emblem.Should().Be(new FetchEmblem("Minecraft", "minecraft"));
        fetch.Next.Should().Be("rl minecraft play");
        fetch.Sections.Should().Contain(section => section.Title == "Rook");
    }

    [Fact]
    public async Task StatusIsLocalAndTypedBeforeAnySetup()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "minecraft", "status");

        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("account").ValueKind.Should().Be(JsonValueKind.Null);
        payload.GetProperty("instance").ValueKind.Should().Be(JsonValueKind.Null);
        payload.GetProperty("instanceCount").GetInt32().Should().Be(0);
        payload.GetProperty("accountCount").GetInt32().Should().Be(0);
        payload.GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Be("rl account login-capability minecraft:client-download");
        payload.GetProperty("notice").GetString().Should().Contain("NOT AN OFFICIAL MINECRAFT PRODUCT");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StatusReadsTheSelectedInstanceAndAccount()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.SelectOfficialAccountAsync("Steve");
        await fixture.CreateInstanceAsync("Demo", group: "testing", notes: "hand built");

        var run = await fixture.Ok("--json", "minecraft", "status");

        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("account").GetString().Should().Be("Steve (official)");
        payload.GetProperty("accountCount").GetInt32().Should().Be(1);
        payload.GetProperty("instanceCount").GetInt32().Should().Be(1);
        payload.GetProperty("instance").GetProperty("name").GetString().Should().Be("Demo");
        payload.GetProperty("instance").GetProperty("minecraftVersion").GetString()
            .Should().Be("1.20.1");
        payload.GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Be("rl minecraft play");
    }

    [Fact]
    public async Task GameStatusPublishesTypedIdentityAndNext()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);

        var before = await game.InspectAsync();
        before.SelectedIdentity.Should().BeNull();
        before.Next.Should().Be("rl account login-capability minecraft:client-download");
        before.NextCommand.Should().NotBeNull();
        before.NextCommand!.Route.Should().Be("account login-capability");
        before.NextCommand.Arguments.Should().Equal("minecraft:client-download");

        await fixture.Offline.EnsureAsync("Steve", null, "minecraft");
        await fixture.CreateInstanceAsync("Demo");
        var account = await fixture.Accounts.Repository.GetSelectedAsync("minecraft");

        var after = await game.InspectAsync();
        after.Branding!.Lettering.Should().Be(GameLettering.Block);
        after.SelectedIdentity.Should().NotBeNull();
        after.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Account);
        after.SelectedIdentity.Id.Should().Be(account!.Id);
        after.Targets.Should().ContainSingle()
            .Which.Kind.Should().Be(GameTargetKind.Instance);
        after.Targets.Single().Rules.AllowsAutoApply.Should().BeTrue();
        after.Targets.Single().Rules.CanCreate.Should().BeTrue();
        after.Targets.Single().Rules.CanDelete.Should().BeTrue();
        after.Targets.Single().HasCapability(GameTargetCapabilities.Backup).Should().BeFalse();
        after.Targets.Single().HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
        after.Targets.Single().Facts["launch.kind"].Should().Be(MinecraftPlugin.Kind);
        after.Targets.Single().Facts.Should().NotContainKey("launch.subject");
        after.SelectedIdentity.DisplayName.Should().Be("Steve");
        after.Next.Should().Be("rl account login-capability minecraft:client-download",
            "an offline identity cannot download the game");
        after.NextCommand!.Route.Should().Be("account login-capability");
        after.NextCommand.Arguments.Should().Equal("minecraft:client-download");

        var official = await fixture.SelectOfficialAccountAsync("Alex");
        var licensed = await game.InspectAsync();
        licensed.SelectedIdentity!.Id.Should().Be(official.Id);
        licensed.Next.Should().Be("rl minecraft play");
        licensed.NextCommand!.Route.Should().Be("minecraft play");
        licensed.NextCommand.Arguments.Should().BeEmpty();
    }

    [Fact]
    public async Task FirstModInstallNeedsNoCheckpointUntilThatInstanceHasFiles()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync()).Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var existing = await fixture.CreateInstanceAsync("Existing");
        var fresh = await fixture.CreateInstanceAsync("Fresh");
        var config = Directory.CreateDirectory(Path.Combine(fixture.StorageRoot(existing), "config", "client"));
        await File.WriteAllTextAsync(Path.Combine(config.FullName, "settings.json"), "{}");
        var mods = Directory.CreateDirectory(Path.Combine(fixture.StorageRoot(fresh), "mods"));
        Directory.CreateDirectory(Path.Combine(fixture.StorageRoot(fresh), "saves"));

        var before = (await game.InspectAsync()).Targets;
        before.Single(t => t.Id == existing).HasCapability(GameTargetCapabilities.Backup).Should().BeTrue();
        before.Single(t => t.Id == fresh).HasCapability(GameTargetCapabilities.Backup).Should().BeFalse();

        await File.WriteAllBytesAsync(Path.Combine(mods.FullName, "client.jar.disabled"), [1, 2]);
        var after = (await game.InspectAsync()).Targets.Single(t => t.Id == fresh);
        after.HasCapability(GameTargetCapabilities.Backup).Should().BeTrue();
        after.CheckpointSets.Should().Equal(fresh);
    }

    [Fact]
    public async Task InstanceLifecycleRunsThroughTheRealParser()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        await fixture.CreateInstanceAsync("Demo", loader: "fabric", loaderVersion: "0.15.11");
        await fixture.CreateInstanceAsync("Second", version: "1.21.1");

        var listed = await fixture.Ok("--json", "minecraft", "instance", "list");
        var payload = MinecraftModuleFixture.Payload(listed.StandardOutput);
        payload.GetProperty("instances").GetArrayLength().Should().Be(2);
        payload.GetProperty("selectedInstanceId").GetString().Should().Be("demo");

        var show = await fixture.Ok("minecraft", "instance", "show", "Demo");
        show.StandardOutput.Should().Contain("Demo")
            .And.Contain("1.20.1")
            .And.Contain("Fabric 0.15.11")
            .And.Contain("ungrouped");

        await fixture.Ok("minecraft", "instance", "use", "Second");
        (await fixture.Ok("--json", "minecraft", "instance", "list")).StandardOutput
            .Should().Contain("\"selectedInstanceId\":\"second\"");

        await fixture.Ok("minecraft", "instance", "rename", "Second", "Renamed");
        var renamed = await fixture.Ok("--json", "minecraft", "instance", "list");
        renamed.StandardOutput.Should().Contain("\"name\":\"Renamed\"");

        var demoRoot = fixture.StorageRoot("demo");
        Directory.CreateDirectory(demoRoot);
        await File.WriteAllTextAsync(Path.Combine(demoRoot, "marker.txt"), "present");
        var refused = await fixture.Host.RunAsync("minecraft", "instance", "delete", "Demo");
        refused.Succeeded.Should().BeFalse();
        Directory.Exists(demoRoot).Should().BeTrue();

        var deleted = await fixture.Ok(
            "--json", "minecraft", "instance", "delete", "Demo", "--yes");
        var deletedPayload = MinecraftModuleFixture.Payload(deleted.StandardOutput);
        deletedPayload.GetProperty("instance").GetString().Should().Be("demo");
        deletedPayload.GetProperty("removed").GetBoolean().Should().BeTrue();
        Directory.Exists(demoRoot).Should().BeFalse();
    }

    [Fact]
    public async Task QuickPlayWorldAndServerAreOneChoice()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var world = await fixture.Ok(
            "minecraft", "instance", "configure", "Demo", "--quick-play-world", "My World");
        world.StandardOutput.Should().Contain("My World");

        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo", "--server", "mc.example.test");
        var show = await fixture.Ok("minecraft", "instance", "show", "Demo");
        show.StandardOutput.Should().Contain("mc.example.test")
            .And.Contain("Quick Play world")
            .And.NotContain("My World");
    }

    [Fact]
    public async Task CreateFlagsInheritDefaultsAndExplicitValuesWin()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.Ok(
            "minecraft", "defaults", "set", "--min-memory", "1024", "--max-memory", "6144");

        await fixture.Ok(
            "minecraft", "instance", "create", "Created", "--game-version", "1.20.1",
            "--max-memory", "8192", "--width", "1280");

        var show = await fixture.Ok("minecraft", "instance", "show", "Created");
        show.StandardOutput.Should().Contain("1024-8192 MiB")
            .And.Contain("1280x480")
            .And.Contain("automatic");

        await fixture.Ok("minecraft", "defaults", "set", "--fullscreen");
        await fixture.Ok(
            "minecraft", "instance", "create", "Windowed", "--game-version", "1.20.1",
            "--windowed");
        var windowed = await fixture.Ok("minecraft", "instance", "show", "Windowed");
        windowed.StandardOutput.Should().Contain("854x480")
            .And.NotContain("(fullscreen)");
    }

    [Fact]
    public async Task UpdateLoaderPinsAnExactVersionAndRefusesVanilla()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo", loader: "fabric", loaderVersion: "0.15.11");
        await fixture.CreateInstanceAsync("Plain");

        var updated = await fixture.Ok(
            "minecraft", "instance", "update-loader", "Demo",
            "--loader-version", "0.16.0");
        updated.StandardOutput.Should().Contain("0.16.0").And.Contain("seal reset");

        var same = await fixture.Ok(
            "minecraft", "instance", "update-loader", "Demo",
            "--loader-version", "0.16.0");
        same.StandardOutput.Should().Contain("already up to date");

        var vanilla = await fixture.Host.RunAsync(
            "minecraft", "instance", "update-loader", "Plain",
            "--loader-version", "0.16.0");
        vanilla.Succeeded.Should().BeFalse();
        (vanilla.StandardOutput + vanilla.StandardError).Should().Contain("vanilla");
    }

    [Fact]
    public async Task GroupsNotesAndLaunchSettingsRoundTrip()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo",
            "--max-memory", "6144",
            "--width", "1280",
            "--height", "720",
            "--server", "mc.example.test",
            "--port", "25565",
            "--jvm-args", "-XX:+UseZGC",
            "--env", "A=B,C=D",
            "--pre-launch", "echo pre",
            "--post-exit", "echo post",
            "--group", "modded",
            "--notes", "server build");

        var show = await fixture.Ok("minecraft", "instance", "show", "Demo");
        show.StandardOutput.Should().Contain("6144")
            .And.Contain("1280x720")
            .And.Contain("mc.example.test:25565")
            .And.Contain("A=B, C=D")
            .And.Contain("-XX:+UseZGC")
            .And.Contain("modded")
            .And.Contain("server build");

        var groups = await fixture.Ok("--json", "minecraft", "instance", "group", "list");
        var groupsPayload = MinecraftModuleFixture.Payload(groups.StandardOutput);
        groupsPayload.GetProperty("groups").GetArrayLength().Should().Be(1);
        groupsPayload.GetProperty("groups")[0].GetProperty("name").GetString()
            .Should().Be("modded");
        groupsPayload.GetProperty("ungrouped").GetInt32().Should().Be(0);

        var renamed = await fixture.Ok(
            "--json", "minecraft", "instance", "group", "rename", "modded", "vanilla+");
        var renamePayload = MinecraftModuleFixture.Payload(renamed.StandardOutput);
        renamePayload.GetProperty("from").GetString().Should().Be("modded");
        renamePayload.GetProperty("to").GetString().Should().Be("vanilla+");
        renamePayload.GetProperty("instances").GetInt32().Should().Be(1);
        var shownRenamed = await fixture.Ok("--json", "minecraft", "instance", "show", "Demo");
        MinecraftModuleFixture.Payload(shownRenamed.StandardOutput)
            .GetProperty("facts").GetProperty("group").GetString()
            .Should().Be("vanilla+");

        var clearedGroup = await fixture.Ok(
            "--json", "minecraft", "instance", "group", "clear", "Demo");
        var groupPayload = MinecraftModuleFixture.Payload(clearedGroup.StandardOutput);
        groupPayload.GetProperty("id").GetString().Should().Be("demo");
        groupPayload.GetProperty("facts").GetProperty("group").GetString()
            .Should().Be("ungrouped");

        var noteSet = await fixture.Ok(
            "--json", "minecraft", "instance", "note", "set", "Demo", "roundtrip note");
        MinecraftModuleFixture.Payload(noteSet.StandardOutput)
            .GetProperty("facts").GetProperty("notes").GetString()
            .Should().Be("roundtrip note");

        var noteCleared = await fixture.Ok(
            "--json", "minecraft", "instance", "note", "clear", "Demo");
        MinecraftModuleFixture.Payload(noteCleared.StandardOutput)
            .GetProperty("facts").GetProperty("notes").GetString()
            .Should().Be("none");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateRejectsALoaderWithoutAVersionAndDuplicateNames()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var missingVersion = await fixture.Host.RunAsync(
            "minecraft", "instance", "create", "Fabric", "--game-version", "1.20.1",
            "--loader", "fabric");
        missingVersion.Succeeded.Should().BeFalse();
        (missingVersion.StandardOutput + missingVersion.StandardError)
            .Should().Contain("loader-version");

        await fixture.CreateInstanceAsync("Demo");
        var duplicate = await fixture.Host.RunAsync(
            "minecraft", "instance", "create", "Demo", "--game-version", "1.20.1");
        duplicate.Succeeded.Should().BeFalse();
        (duplicate.StandardOutput + duplicate.StandardError).Should().Contain("already exists");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task PlayWithoutAnAccountRefusesAndNeverCreatesAnOfflineIdentity()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "play", "Main",
            "--game-version", "1.20.1",
            "--offline-name", "Steve");

        run.Succeeded.Should().BeFalse();
        run.StandardOutput.Should().Contain("No online Minecraft account");
        run.StandardOutput.Should().Contain("rl account login-capability minecraft:client-download");
        run.StandardOutput.Should().Contain("rl minecraft play --demo");

        var list = await fixture.Ok("--json", "minecraft", "instance", "list");
        var payload = MinecraftModuleFixture.Payload(list.StandardOutput);
        payload.GetProperty("instances").GetArrayLength().Should().Be(0);
        (await fixture.Accounts.Repository.ListAsync()).Should().BeEmpty();

        var status = await fixture.Ok("--json", "minecraft", "status");
        var statusPayload = MinecraftModuleFixture.Payload(status.StandardOutput);
        statusPayload.GetProperty("account").ValueKind.Should().Be(JsonValueKind.Null);
        statusPayload.GetProperty("next").GetString()
            .Should().Be("rl account login-capability minecraft:client-download");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task DemoPlayCreatesAnAccountFreeInstanceThenRefusesUnconsentedDownloads()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "play", "Main",
            "--game-version", "1.20.1",
            "--demo");

        run.Succeeded.Should().BeFalse();
        run.StandardOutput.Should().Contain("Downloads need consent");
        run.StandardOutput.Should().Contain("--demo --allow-sources all");

        var list = await fixture.Ok("--json", "minecraft", "instance", "list");
        var payload = MinecraftModuleFixture.Payload(list.StandardOutput);
        payload.GetProperty("instances").GetArrayLength().Should().Be(1);
        payload.GetProperty("instances")[0].GetProperty("name").GetString().Should().Be("Main");
        payload.GetProperty("instances")[0].GetProperty("accountId").ValueKind
            .Should().Be(JsonValueKind.Null);
        (await fixture.Accounts.Repository.ListAsync()).Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty(
            "the demo still needs download consent before any fetch");
    }

    [Fact]
    public async Task InstallRefusesWithoutADownloadCapableAccount()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var run = await fixture.Host.RunAsync(
            "minecraft", "instance", "install", "Demo", "--allow-sources", "all");

        run.Succeeded.Should().BeFalse();
        run.StandardOutput.Should().Contain("minecraft.license-required");
        run.StandardOutput.Should().Contain("Minecraft game files");
        run.StandardOutput.Should().Contain("--demo");
        fixture.Http.Requests.Should().BeEmpty(
            "no version or game file may be requested without download permission");
    }

    [Fact]
    public async Task OfflineLaunchRefusesOfflineAccounts()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Shared");
        await fixture.Offline.EnsureAsync("Steve", null, "minecraft");

        var offlineAccount = await fixture.Host.RunAsync(
            "minecraft", "instance", "launch", "Shared", "--allow-launch");
        offlineAccount.Succeeded.Should().BeFalse();
        offlineAccount.StandardOutput.Should().Contain("An offline account cannot start Minecraft");

        var offlineMode = await fixture.Host.RunAsync(
            "minecraft", "instance", "launch", "Shared", "--offline", "--allow-launch");
        offlineMode.Succeeded.Should().BeFalse();
        offlineMode.StandardOutput.Should().Contain(
            "Offline play is available only after a Microsoft account");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AccountFreeInstanceOffersOfficialDemoWithClientPreparation()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var target = (await fixture.Host.Games.Single().InspectAsync()).Targets.Single();
        target.Facts["launch.label"].Should().Be("Play demo");
        target.Facts["launch.offline"].Should().Be("true");
        target.Facts["launch.identity"].Should().Be(MinecraftLaunch.DemoIdentity("Player"));
        target.Facts["launch.prepare"].Should().Be(MinecraftSurfaceProvider.SurfaceId);
        target.Facts.Should().NotContainKey("launch.session");
    }

    [Fact]
    public async Task AnInstalledInstanceIsPlayableWithAlternativeSessionProviderButNotDownloadable()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Shared");
        var entity = new EntityRef(MinecraftInstance.ComponentId, instanceId);
        var stored = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(entity);
        await fixture.Host.ModuleStore.SetAsync(
            entity,
            stored! with { Install = new MinecraftInstallState("sealed") });
        await fixture.SelectAlternativeSessionAccountAsync("Alex");

        var game = fixture.Host.Games.Single();
        var status = await game.InspectAsync();

        status.Ready.Should().BeTrue(
            "an alternative session provider can launch an already installed instance online");
        status.NextCommand!.Route.Should().Be("minecraft instance launch");
        status.NextCommand.Arguments.Should().Equal(instanceId, "--allow-launch");
        status.Steps.Single(step => step.Label == "Game account").Done.Should().BeTrue();
        status.Facts["ownership"].Should().Be("not-verified");

        var install = await fixture.Host.RunAsync(
            "minecraft", "instance", "install", "Shared", "--allow-sources", "all");
        install.Succeeded.Should().BeFalse();
        install.StandardOutput.Should().Contain("minecraft.license-required");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASelectedLicensedAccountIsTheReadinessNextStep()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.SelectOfficialAccountAsync("Alex");

        var status = await fixture.Ok("--json", "minecraft", "status");

        var payload = MinecraftModuleFixture.Payload(status.StandardOutput);
        payload.GetProperty("account").GetString().Should().Be("Alex (official)");
        payload.GetProperty("next").GetString().Should().Be("rl minecraft play");
    }

    [Fact]
    public async Task LaunchWithoutAnAccountRefusesBeforeAnyNetworkRead()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var run = await fixture.Host.RunAsync(
            "minecraft", "instance", "launch", "Demo", "--allow-launch");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError)
            .Should().Contain("No online Minecraft account");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InstanceCopyDuplicatesTheStorageAndReportsItsShape()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var source = fixture.StorageRoot("demo");
        Directory.CreateDirectory(Path.Combine(source, "saves", "world"));
        File.WriteAllText(Path.Combine(source, "saves", "world", "level.dat"), "level");
        File.WriteAllText(Path.Combine(source, "options.txt"), "guiScale:2\n");

        var copy = await fixture.Ok("--json", "minecraft", "instance", "copy", "Demo", "Copy");

        var payload = MinecraftModuleFixture.Payload(copy.StandardOutput);
        payload.GetProperty("instance").GetString().Should().Be("copy");
        payload.GetProperty("source").GetString().Should().Be("demo");
        payload.GetProperty("files").GetInt64().Should().BeGreaterThan(0);
        var target = fixture.StorageRoot("copy");
        File.Exists(Path.Combine(target, "saves", "world", "level.dat")).Should().BeTrue();
        File.ReadAllText(Path.Combine(target, "options.txt")).Should().Contain("guiScale:2");
    }

    [Fact]
    public async Task JavaListIsEmptyWithoutInstances()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Ok("--json", "minecraft", "java", "list");

        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("runtimes").GetArrayLength().Should().Be(0);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task JavaSelectAndDoctorExposeTypedPayloads()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        MapJavaMetadata(fixture);

        var javaHome = Path.Combine(fixture.Paths.Data, "fake-jdk");
        Directory.CreateDirectory(Path.Combine(javaHome, "bin"));
        var javaExe = Path.Combine(
            javaHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        await File.WriteAllTextAsync(javaExe, string.Empty);
        await File.WriteAllTextAsync(
            Path.Combine(javaHome, "release"), "JAVA_VERSION=\"17.0.1\"\n");

        var select = await fixture.Ok(
            "--json", "minecraft", "java", "select", "Demo", javaExe);
        var selected = MinecraftModuleFixture.Payload(select.StandardOutput);
        selected.GetProperty("instanceId").GetString().Should().Be("demo");
        selected.GetProperty("mode").GetString().Should().Be("Explicit");
        selected.GetProperty("executable").GetString().Should().Be(javaExe);

        var doctor = await fixture.Ok(
            "--json", "minecraft", "java", "doctor", "--instance", "Demo");
        var inspected = MinecraftModuleFixture.Payload(doctor.StandardOutput);
        inspected.GetProperty("instanceId").GetString().Should().Be("demo");
        inspected.GetProperty("mode").GetString().Should().Be("Explicit");
    }

    private static void MapJavaMetadata(MinecraftModuleFixture fixture)
    {
        var versionJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "1.20.1",
            type = "release",
            mainClass = "net.minecraft.client.main.Main",
            arguments = new
            {
                game = new object[]
                {
                    "--username", "${auth_player_name}",
                    "--uuid", "${auth_uuid}",
                    "--accessToken", "${auth_access_token}",
                    "--userType", "${user_type}",
                },
                jvm = Array.Empty<object>(),
            },
            libraries = Array.Empty<object>(),
            javaVersion = new { component = "jdk", majorVersion = 17 },
            releaseTime = "2023-06-12T00:00:00Z",
            time = "2023-06-12T00:00:00Z",
        });
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            latest = new { release = "1.20.1", snapshot = "1.20.1" },
            versions = new[]
            {
                new
                {
                    id = "1.20.1",
                    type = "release",
                    url = "https://piston-meta.mojang.com/v1/versions/1.20.1.json",
                    sha1 = Convert.ToHexStringLower(
                        System.Security.Cryptography.SHA1.HashData(versionJson)),
                    time = "2023-06-12T00:00:00Z",
                    releaseTime = "2023-06-12T00:00:00Z",
                },
            },
        });
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/index.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => JavaBytes("{\"packages\":[]}"));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath
                == "/mc/game/version_manifest_v2.json",
            _ => JavaBytes(manifest));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/versions/1.20.1.json",
            _ => JavaBytes(versionJson));
    }

    private static string[] Subtitle(GameTarget target, GameWorkspaceLayout workspace) =>
        workspace.SubtitleKeys
            .Select(key => key switch
            {
                "$version" => target.Version ?? string.Empty,
                "$detail" => target.Detail ?? string.Empty,
                _ => target.Facts.GetValueOrDefault(key) ?? string.Empty,
            })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

    private static HttpResponseMessage JavaBytes(byte[] body) =>
        new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static HttpResponseMessage JavaBytes(string body) =>
        new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task VersionShowAndRefreshExposeTypedPayloads()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/mc/game/version_manifest_v2.json",
            _ => MinecraftBytes("""
                {
                  "latest": {"release": "1.20.1", "snapshot": "1.20.1"},
                  "versions": [{
                    "id": "1.20.1",
                    "type": "release",
                    "url": "https://piston-meta.mojang.com/v1/versions/1.20.1.json",
                    "sha1": "0000000000000000000000000000000000000000",
                    "time": "2023-06-12T00:00:00Z",
                    "releaseTime": "2023-06-12T00:00:00Z"
                  }]
                }
                """));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/index.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => MinecraftBytes("""{"packages":[]}"""));

        var shown = await fixture.Ok("--json", "minecraft", "version", "show", "1.20.1");
        var showPayload = MinecraftModuleFixture.Payload(shown.StandardOutput);
        showPayload.GetProperty("kind").GetString().Should().Be("vanilla");
        showPayload.GetProperty("vanilla").GetProperty("version").GetString()
            .Should().Be("1.20.1");
        showPayload.GetProperty("vanilla").GetProperty("supported").GetBoolean().Should().BeTrue();
        showPayload.GetProperty("loader").ValueKind.Should().Be(JsonValueKind.Null);

        var refreshed = await fixture.Ok(
            "--json", "minecraft", "version", "refresh", "--allow-sources", "all");
        var refreshPayload = MinecraftModuleFixture.Payload(refreshed.StandardOutput);
        refreshPayload.GetProperty("versions").GetInt32().Should().Be(1);
        refreshPayload.GetProperty("catalogStored").GetBoolean().Should().BeTrue();
        refreshPayload.GetProperty("refreshedUtc").GetString().Should().NotBeNullOrWhiteSpace();
        refreshPayload.GetProperty("indexCacheCleared").GetBoolean().Should().BeFalse();
    }

    private static HttpResponseMessage MinecraftBytes(string content)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(content),
        };
        response.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return response;
    }

    [Fact]
    public async Task ModsAndVersionsFailCleanlyWhenMetadataIsUnreachable()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var mods = await fixture.Host.RunAsync("minecraft", "mod", "search", "sodium");
        mods.Succeeded.Should().BeFalse();
        (mods.StandardOutput + mods.StandardError).Should().Contain("unsupported");
        fixture.Http.Requests.Should().BeEmpty(
            "a vanilla instance is refused before a provider is asked");

        var update = await fixture.Host.RunAsync("minecraft", "mod", "update", "Demo");
        update.Succeeded.Should().BeFalse();
        (update.StandardOutput + update.StandardError).Should().Contain("No mods are requested");

        var versions = await fixture.Host.RunAsync("minecraft", "version", "list");
        versions.Succeeded.Should().BeFalse();
        (versions.StandardOutput + versions.StandardError).Should().NotBeEmpty();
    }
}
