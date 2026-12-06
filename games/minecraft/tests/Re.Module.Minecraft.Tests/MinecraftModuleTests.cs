using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Module.Testing;

namespace Re.Module.Minecraft.Tests;

/// <summary>The module must pass game conformance, declare the exact command surface, and drive the
/// real host for first-run, instance and launch behavior. These tests are the product-layer
/// counterpart to Re.Eco.Minecraft.Tests: they exercise the shipping adapters rather than the
/// ecosystem's pure command/plan interfaces.</summary>
public sealed class MinecraftModuleTests
{
    private static readonly string[] ExpectedRoutes =
    [
        "re.product/minecraft.crash.list",
        "re.product/minecraft.crash.show",
        "re.product/minecraft.instance.configure",
        "re.product/minecraft.instance.copy",
        "re.product/minecraft.instance.create",
        "re.product/minecraft.instance.delete",
        "re.product/minecraft.instance.group.assign",
        "re.product/minecraft.instance.group.clear",
        "re.product/minecraft.instance.group.list",
        "re.product/minecraft.instance.group.rename",
        "re.product/minecraft.instance.install",
        "re.product/minecraft.instance.launch",
        "re.product/minecraft.instance.list",
        "re.product/minecraft.instance.note.clear",
        "re.product/minecraft.instance.note.set",
        "re.product/minecraft.instance.plan",
        "re.product/minecraft.instance.rename",
        "re.product/minecraft.instance.repair",
        "re.product/minecraft.instance.set-version",
        "re.product/minecraft.instance.show",
        "re.product/minecraft.instance.use",
        "re.product/minecraft.java.doctor",
        "re.product/minecraft.java.install",
        "re.product/minecraft.java.list",
        "re.product/minecraft.java.select",
        "re.product/minecraft.logs.list",
        "re.product/minecraft.logs.show",
        "re.product/minecraft.mod.add",
        "re.product/minecraft.mod.disable",
        "re.product/minecraft.mod.enable",
        "re.product/minecraft.mod.list",
        "re.product/minecraft.mod.remove",
        "re.product/minecraft.mod.search",
        "re.product/minecraft.mod.update",
        "re.product/minecraft.pack.export",
        "re.product/minecraft.pack.import",
        "re.product/minecraft.pack.inspect",
        "re.product/minecraft.pack.install",
        "re.product/minecraft.pack.search",
        "re.product/minecraft.play",
        "re.product/minecraft.resourcepack.add",
        "re.product/minecraft.resourcepack.disable",
        "re.product/minecraft.resourcepack.enable",
        "re.product/minecraft.resourcepack.list",
        "re.product/minecraft.resourcepack.remove",
        "re.product/minecraft.shaderpack.add",
        "re.product/minecraft.shaderpack.list",
        "re.product/minecraft.shaderpack.remove",
        "re.product/minecraft.snapshot.create",
        "re.product/minecraft.snapshot.delete",
        "re.product/minecraft.snapshot.list",
        "re.product/minecraft.snapshot.restore",
        "re.product/minecraft.status",
        "re.product/minecraft.store.collect",
        "re.product/minecraft.version.list",
        "re.product/minecraft.version.refresh",
        "re.product/minecraft.version.show",
        "re.product/minecraft.world.backup",
        "re.product/minecraft.world.backups",
        "re.product/minecraft.world.delete",
        "re.product/minecraft.world.export",
        "re.product/minecraft.world.import",
        "re.product/minecraft.world.list",
        "re.product/minecraft.world.show",
    ];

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

        fixture.Host.Commands.Select(command => command.Route)
            .Should().BeEquivalentTo(ExpectedRoutes);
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
        payload.GetProperty("next").GetString().Should().Be("rl minecraft play");
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StatusReadsTheSelectedInstanceAndAccount()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.Offline.EnsureAsync("Steve", null, "minecraft");
        await fixture.CreateInstanceAsync("Demo", group: "testing", notes: "hand built");

        var run = await fixture.Ok("--json", "minecraft", "status");

        var payload = MinecraftModuleFixture.Payload(run.StandardOutput);
        payload.GetProperty("account").GetString().Should().Be("Steve (offline)");
        payload.GetProperty("accountCount").GetInt32().Should().Be(1);
        payload.GetProperty("instanceCount").GetInt32().Should().Be(1);
        payload.GetProperty("instance").GetProperty("name").GetString().Should().Be("Demo");
        payload.GetProperty("instance").GetProperty("minecraftVersion").GetString()
            .Should().Be("1.20.1");
        payload.GetProperty("installed").GetBoolean().Should().BeFalse();
        payload.GetProperty("next").GetString().Should().Be("rl minecraft play");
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
    public async Task PlayCreatesAnOfflineAccountAndInstanceThenRefusesUnconsentedDownloads()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync(
            "minecraft", "play", "Main",
            "--game-version", "1.20.1",
            "--offline-name", "Steve");

        run.Succeeded.Should().BeFalse();
        run.StandardOutput.Should().Contain("Downloads need consent");
        run.StandardOutput.Should().Contain("--allow-sources all");

        var list = await fixture.Ok("--json", "minecraft", "instance", "list");
        var payload = MinecraftModuleFixture.Payload(list.StandardOutput);
        payload.GetProperty("instances").GetArrayLength().Should().Be(1);
        payload.GetProperty("instances")[0].GetProperty("name").GetString().Should().Be("Main");
        payload.GetProperty("instances")[0].GetProperty("accountId").GetString()
            .Should().Be("offline:steve");
        payload.GetProperty("selectedInstanceId").GetString().Should().Be("main");

        var status = await fixture.Ok("--json", "minecraft", "status");
        var statusPayload = MinecraftModuleFixture.Payload(status.StandardOutput);
        statusPayload.GetProperty("account").GetString().Should().Be("Steve (offline)");
        fixture.Http.Requests.Should().BeEmpty(
            "the guided run must not fetch a version or game file before consent");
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
            .Should().Contain("No Minecraft account is selected");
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
