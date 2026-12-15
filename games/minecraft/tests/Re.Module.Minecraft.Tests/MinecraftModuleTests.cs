using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Product;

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
        fixture.Host.DaemonKinds.Should().BeEquivalentTo(
            ["install", "repair", "mod", "pack", "java", "launch"]);
        fixture.Host.ShareGames.Find("eco:minecraft").Should().NotBeNull();
        fixture.Host.Services.Find<NetplayGameRegistry>()!.Find("minecraft").Should().NotBeNull();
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
        payload.GetProperty("next").GetString().Should().Be("rl account login-capability minecraft:java-session");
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
        before.Next.Should().Be("rl account login-capability minecraft:java-session");
        before.NextCommand.Should().NotBeNull();
        before.NextCommand!.Route.Should().Be("account login-capability");
        before.NextCommand.Arguments.Should().Equal("minecraft:java-session");

        await fixture.Offline.EnsureAsync("Steve", null, "minecraft");
        await fixture.CreateInstanceAsync("Demo");
        var account = await fixture.Accounts.Repository.GetSelectedAsync("minecraft");

        var after = await game.InspectAsync();
        after.SelectedIdentity.Should().NotBeNull();
        after.SelectedIdentity!.Kind.Should().Be(LauncherIdentityKinds.Account);
        after.SelectedIdentity.Id.Should().Be(account!.Id);
        after.Targets.Should().ContainSingle()
            .Which.Kind.Should().Be(GameTargetKind.Instance);
        after.Targets.Single().Rules.AllowsAutoApply.Should().BeTrue();
        after.Targets.Single().Rules.CanCreate.Should().BeTrue();
        after.Targets.Single().Rules.CanDelete.Should().BeTrue();
        after.Targets.Single().HasCapability(GameTargetCapabilities.Backup).Should().BeTrue();
        after.Targets.Single().HasCapability(GameTargetCapabilities.Share).Should().BeTrue();
        after.SelectedIdentity.DisplayName.Should().Be("Steve");
        after.Next.Should().Be("rl account login-capability minecraft:java-session",
            "an offline account is not proof of a Minecraft licence");
        after.NextCommand!.Route.Should().Be("account login-capability");
        after.NextCommand.Arguments.Should().Equal("minecraft:java-session");

        var official = await fixture.SelectOfficialAccountAsync("Alex");
        var licensed = await game.InspectAsync();
        licensed.SelectedIdentity!.Id.Should().Be(official.Id);
        licensed.Next.Should().Be("rl minecraft play");
        licensed.NextCommand!.Route.Should().Be("minecraft play");
        licensed.NextCommand.Arguments.Should().BeEmpty();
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

        var deleted = await fixture.Ok("minecraft", "instance", "delete", "Demo", "--yes");
        deleted.StandardOutput.Should().Contain("demo");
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

        var groups = await fixture.Ok("minecraft", "instance", "group", "list");
        groups.StandardOutput.Should().Contain("modded");

        await fixture.Ok("minecraft", "instance", "group", "rename", "modded", "vanilla+");
        (await fixture.Ok("minecraft", "instance", "show", "Demo")).StandardOutput
            .Should().Contain("vanilla+");

        await fixture.Ok("minecraft", "instance", "group", "clear", "Demo");
        (await fixture.Ok("minecraft", "instance", "show", "Demo")).StandardOutput
            .Should().Contain("ungrouped");

        await fixture.Ok("minecraft", "instance", "note", "clear", "Demo");
        var cleared = await fixture.Ok("minecraft", "instance", "show", "Demo");
        cleared.StandardOutput.Should().Contain("none");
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
        run.StandardOutput.Should().Contain("Microsoft account");
        run.StandardOutput.Should().Contain("rl account login-capability minecraft:java-session");
        run.StandardOutput.Should().Contain("rl minecraft play --demo");

        var list = await fixture.Ok("--json", "minecraft", "instance", "list");
        var payload = MinecraftModuleFixture.Payload(list.StandardOutput);
        payload.GetProperty("instances").GetArrayLength().Should().Be(0);
        (await fixture.Accounts.Repository.ListAsync()).Should().BeEmpty();

        var status = await fixture.Ok("--json", "minecraft", "status");
        var statusPayload = MinecraftModuleFixture.Payload(status.StandardOutput);
        statusPayload.GetProperty("account").ValueKind.Should().Be(JsonValueKind.Null);
        statusPayload.GetProperty("next").GetString()
            .Should().Be("rl account login-capability minecraft:java-session");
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
    public async Task InstallRefusesWithoutAMicrosoftAccountThatOwnsTheGame()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var run = await fixture.Host.RunAsync(
            "minecraft", "instance", "install", "Demo", "--allow-sources", "all");

        run.Succeeded.Should().BeFalse();
        run.StandardOutput.Should().Contain("minecraft.license-required");
        run.StandardOutput.Should().Contain("Minecraft: Java Edition");
        run.StandardOutput.Should().Contain("--demo");
        fixture.Http.Requests.Should().BeEmpty(
            "no version or game file may be requested before ownership is proven");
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
        status.Steps.Single(step => step.Label == "Microsoft account").Done.Should().BeFalse();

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
            .Should().Contain("No Microsoft account that owns Minecraft: Java Edition");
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
