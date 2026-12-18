using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Testing;

namespace Re.Module.Minecraft.Tests;

/// <summary>Filesystem-facing product commands driven through the real host: worlds, logs, crash
/// reports and resource/shader packs. They must stay confined to the selected instance, refuse a
/// destructive action without its confirmation, and expose typed payloads.</summary>
public sealed class MinecraftWorldDiagnosticContentTests
{
    [Fact]
    public async Task WorldLifecycleListsExportsBacksUpImportsAndDeletes()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var world = Path.Combine(storage, "saves", "Alpha");
        Directory.CreateDirectory(Path.Combine(world, "region"));
        File.WriteAllText(Path.Combine(world, "level.dat"), "not really nbt");
        File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), "region bytes");

        var list = await fixture.Ok("--json", "minecraft", "world", "list");
        var listPayload = MinecraftModuleFixture.Payload(list.StandardOutput);
        listPayload.GetProperty("worlds").GetArrayLength().Should().Be(1);
        listPayload.GetProperty("worlds")[0].GetProperty("directory").GetString()
            .Should().Be("Alpha");
        listPayload.GetProperty("worlds")[0].GetProperty("readError").ValueKind
            .Should().Be(JsonValueKind.String);

        var show = await fixture.Ok("minecraft", "world", "show", "Alpha");
        show.StandardOutput.Should().Contain("Alpha").And.Contain("unreadable");

        var export = Path.Combine(fixture.Paths.Data, "alpha.zip");
        var exported = await fixture.Ok(
            "--json", "minecraft", "world", "export", "Alpha", export);
        File.Exists(export).Should().BeTrue();
        MinecraftModuleFixture.Payload(exported.StandardOutput).GetProperty("world").GetString()
            .Should().Be("Alpha");

        var overwrite = await fixture.Host.RunAsync(
            "minecraft", "world", "export", "Alpha", export);
        overwrite.Succeeded.Should().BeFalse();
        (overwrite.StandardOutput + overwrite.StandardError).Should().Contain("already exists");

        await fixture.Ok("minecraft", "world", "backup", "Alpha");
        var backupDirectory = Path.Combine(fixture.Paths.Data, "minecraft", "backups", "demo");
        Directory.EnumerateFiles(backupDirectory, "Alpha-*.zip").Should().ContainSingle();
        var backups = await fixture.Ok("--json", "minecraft", "world", "backups");
        var backupPayload = MinecraftModuleFixture.Payload(backups.StandardOutput);
        backupPayload.GetProperty("instance").GetString().Should().Be("demo");
        var backup = backupPayload.GetProperty("backups").EnumerateArray()
            .Should().ContainSingle().Subject;
        backup.GetProperty("name").GetString().Should().StartWith("Alpha-");
        backup.GetProperty("bytes").GetInt64().Should().BeGreaterThan(0);

        await fixture.Ok(
            "minecraft", "world", "import", export, "--name", "Imported");
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeTrue();

        var refused = await fixture.Fails(
            "--json", "minecraft", "world", "delete", "Imported");
        MinecraftModuleFixture.Error(refused.StandardOutput)
            .GetProperty("code").GetString()
            .Should().Be("minecraft.world.delete-consent");
        var refusedPayload = MinecraftModuleFixture.Payload(refused.StandardOutput);
        refusedPayload.GetProperty("instance").GetString().Should().Be("demo");
        refusedPayload.GetProperty("world").GetString().Should().Be("Imported");
        refusedPayload.GetProperty("deleted").GetBoolean().Should().BeFalse();
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeTrue();

        var deleted = await fixture.Ok(
            "--json", "minecraft", "world", "delete", "Imported", "--yes");
        var deletedPayload = MinecraftModuleFixture.Payload(deleted.StandardOutput);
        deletedPayload.GetProperty("world").GetString().Should().Be("Imported");
        deletedPayload.GetProperty("deleted").GetBoolean().Should().BeTrue();
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task WorldExportRefusesADestinationInsideTheWorld()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var world = Path.Combine(storage, "saves", "Alpha");
        Directory.CreateDirectory(Path.Combine(world, "region"));
        File.WriteAllText(Path.Combine(world, "level.dat"), "not really nbt");
        File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), "region bytes");

        var run = await fixture.Host.RunAsync(
            "minecraft", "world", "export", "Alpha", Path.Combine(world, "inside.zip"));

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("inside world");
        File.Exists(Path.Combine(world, "inside.zip")).Should().BeFalse();
        Directory.EnumerateFiles(world, "*", SearchOption.AllDirectories)
            .Should().HaveCount(2);
    }

    [Fact]
    public async Task WorldBackupsArePrunedAndRestoredFromTheInstance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var world = Path.Combine(storage, "saves", "Alpha");
        Directory.CreateDirectory(Path.Combine(world, "region"));
        File.WriteAllText(Path.Combine(world, "level.dat"), "not really nbt");
        File.WriteAllText(Path.Combine(world, "region", "r.0.0.mca"), "region bytes");
        var backupDirectory = Path.Combine(
            fixture.Paths.Data, "minecraft", "backups", "demo");

        for (var index = 0; index < 3; index++)
            await fixture.Ok("minecraft", "world", "backup", "Alpha", "--keep", "2");
        Directory.EnumerateFiles(backupDirectory, "Alpha-*.zip").Should().HaveCount(2);

        var foreign = Path.Combine(backupDirectory, "notes.zip");
        Directory.CreateDirectory(backupDirectory);
        File.WriteAllText(foreign, "not a backup this command wrote");
        await fixture.Ok("minecraft", "world", "backup", "Alpha", "--keep", "2");
        Directory.EnumerateFiles(backupDirectory, "Alpha-*.zip").Should().HaveCount(2);
        File.Exists(foreign).Should().BeTrue("retention only deletes its own timestamped names");

        var backup = Directory.EnumerateFiles(backupDirectory, "Alpha-*.zip")
            .OrderBy(File.GetLastWriteTimeUtc)
            .Last();
        await fixture.Ok(
            "minecraft", "world", "restore", Path.GetFileName(backup), "--name", "Restored");

        Directory.Exists(Path.Combine(storage, "saves", "Restored")).Should().BeTrue();
        File.Exists(Path.Combine(storage, "saves", "Restored", "level.dat")).Should().BeTrue();

        var outside = await fixture.Host.RunAsync(
            "minecraft", "world", "restore", Path.Combine(fixture.Paths.Data, "outside.zip"));
        outside.Succeeded.Should().BeFalse();
        (outside.StandardOutput + outside.StandardError).Should().Contain("outside");
    }

    [Fact]
    public async Task WorldImportRefusesAnArchiveWithoutLevelDat()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var archive = Path.Combine(fixture.Paths.Data, "bad.zip");
        Directory.CreateDirectory(fixture.Paths.Data);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("Alpha/region/r.0.0.mca");
            using var stream = entry.Open();
            stream.Write([1, 2, 3]);
        }

        var run = await fixture.Host.RunAsync(
            "minecraft", "world", "import", archive);

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("level.dat");
    }

    [Fact]
    public async Task LogFiltersSelectFromTheBoundedTail()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var logs = Path.Combine(fixture.StorageRoot("demo"), "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllLines(
            Path.Combine(logs, "latest.log"),
            [
                "[10:00:00] [main/INFO]: starting",
                "[10:00:01] [main/WARN]: a warning",
                "[10:00:02] [Render thread/INFO]: sodium loaded",
                "[10:00:03] [main/ERROR]: boom",
            ]);

        var filtered = await fixture.Ok(
            "--json", "minecraft", "logs", "show", "--grep", "BOOM", "--level", "error");
        var payload = MinecraftModuleFixture.Payload(filtered.StandardOutput);
        payload.GetProperty("lines").GetInt32().Should().Be(1);
        payload.GetProperty("entries")[0].GetProperty("text").GetString().Should().Contain("boom");
        payload.GetProperty("entries")[0].GetProperty("level").GetString().Should().Be("error");

        var invalid = await fixture.Host.RunAsync(
            "minecraft", "logs", "show", "--level", "LOUD");
        invalid.Succeeded.Should().BeFalse();
        (invalid.StandardOutput + invalid.StandardError).Should().Contain("--level");
    }

    [Fact]
    public async Task LogsAndCrashReportsAreReadWithoutWriting()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var logs = Path.Combine(storage, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllLines(
            Path.Combine(logs, "latest.log"),
            ["line 1", "line 2", "line 3", "line 4"]);
        var crashes = Path.Combine(storage, "crash-reports");
        Directory.CreateDirectory(crashes);
        File.WriteAllText(
            Path.Combine(crashes, "crash-demo.txt"),
            "Description: Test crash\n"
            + "\n"
            + "Time: 2024-01-01 00:00:00\n"
            + "Minecraft Version: 1.20.1\n"
            + "-- System Details --\n"
            + "java.lang.RuntimeException: boom\n"
            + "\tat net.minecraft.Test.run(Test.java:1)\n");

        var list = await fixture.Ok("--json", "minecraft", "logs", "list");
        MinecraftModuleFixture.Payload(list.StandardOutput)
            .GetProperty("files").GetArrayLength().Should().Be(1);

        var tail = await fixture.Ok(
            "--json", "minecraft", "logs", "show", "--tail", "2");
        var tailPayload = MinecraftModuleFixture.Payload(tail.StandardOutput);
        tailPayload.GetProperty("lines").GetInt32().Should().Be(2);
        var entries = tailPayload.GetProperty("entries");
        entries.GetArrayLength().Should().Be(2);
        entries[0].GetProperty("text").GetString().Should().Be("line 3");
        entries[1].GetProperty("text").GetString().Should().Be("line 4");
        tailPayload.GetProperty("nextCursor").GetInt64().Should().BeGreaterThan(0);

        var crashesList = await fixture.Ok("--json", "minecraft", "crash", "list");
        var report = MinecraftModuleFixture.Payload(crashesList.StandardOutput)
            .GetProperty("reports")[0];
        report.GetProperty("description").GetString().Should().Be("Test crash");
        report.GetProperty("minecraftVersion").GetString().Should().Be("1.20.1");

        var show = await fixture.Ok(
            "minecraft", "crash", "show", "crash-demo.txt");
        show.StandardOutput.Should().Contain("Test crash")
            .And.Contain("RuntimeException: boom")
            .And.Contain("net.minecraft.Test.run");

        Directory.EnumerateFiles(logs).Should().HaveCount(1);
        Directory.EnumerateFiles(crashes).Should().HaveCount(1);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ResourcePackSelectionEditsOnlyTheKnownOptionsLine()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        Directory.CreateDirectory(storage);
        var pack = Path.Combine(fixture.Paths.Data, "Better.zip");
        Directory.CreateDirectory(fixture.Paths.Data);
        WriteResourcePack(pack);
        File.WriteAllText(
            Path.Combine(storage, "options.txt"),
            "fov:70\nresourcePacks:[]\n");

        await fixture.Ok("minecraft", "resourcepack", "add", pack);
        var listed = await fixture.Ok("--json", "minecraft", "resourcepack", "list");
        var packs = MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("packs");
        packs.GetArrayLength().Should().Be(1);
        packs[0].GetProperty("name").GetString().Should().Be("Better.zip");
        packs[0].GetProperty("enabled").GetBoolean().Should().BeFalse();

        var enabledRun = await fixture.Ok(
            "--json", "minecraft", "resourcepack", "enable", "Better.zip");
        var enabledAction = MinecraftModuleFixture.Payload(enabledRun.StandardOutput);
        enabledAction.GetProperty("instanceId").GetString().Should().Be("demo");
        enabledAction.GetProperty("name").GetString().Should().Be("Better.zip");
        enabledAction.GetProperty("enabled").GetBoolean().Should().BeTrue();
        var options = File.ReadAllText(Path.Combine(storage, "options.txt"));
        options.Should().Contain("fov:70")
            .And.Contain("resourcePacks:[\"file/Better.zip\"]");

        var enabled = await fixture.Ok("--json", "minecraft", "resourcepack", "list");
        MinecraftModuleFixture.Payload(enabled.StandardOutput)
            .GetProperty("packs")[0].GetProperty("enabled").GetBoolean().Should().BeTrue();

        var disabledRun = await fixture.Ok(
            "--json", "minecraft", "resourcepack", "disable", "Better.zip");
        var disabledAction = MinecraftModuleFixture.Payload(disabledRun.StandardOutput);
        disabledAction.GetProperty("name").GetString().Should().Be("Better.zip");
        disabledAction.GetProperty("enabled").GetBoolean().Should().BeFalse();
        File.ReadAllText(Path.Combine(storage, "options.txt"))
            .Should().Contain("resourcePacks:[]");

        var refused = await fixture.Fails(
            "--json", "minecraft", "resourcepack", "remove", "Better.zip");
        MinecraftModuleFixture.Error(refused.StandardOutput)
            .GetProperty("code").GetString().Should().Be("minecraft.contentpack.consent");
        var refusedRemoval = MinecraftModuleFixture.Payload(refused.StandardOutput);
        refusedRemoval.GetProperty("name").GetString().Should().Be("Better.zip");
        refusedRemoval.GetProperty("removed").GetBoolean().Should().BeFalse();
        File.Exists(Path.Combine(storage, "resourcepacks", "Better.zip")).Should().BeTrue();

        var removed = await fixture.Ok(
            "--json", "minecraft", "resourcepack", "remove", "Better.zip", "--yes");
        var removedPayload = MinecraftModuleFixture.Payload(removed.StandardOutput);
        removedPayload.GetProperty("name").GetString().Should().Be("Better.zip");
        removedPayload.GetProperty("removed").GetBoolean().Should().BeTrue();
        File.Exists(Path.Combine(storage, "resourcepacks", "Better.zip")).Should().BeFalse();
    }

    [Fact]
    public async Task ResourcePackOrderRewritesOnlyTheOptionsArray()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        Directory.CreateDirectory(storage);
        Directory.CreateDirectory(fixture.Paths.Data);
        var first = Path.Combine(fixture.Paths.Data, "First.zip");
        var second = Path.Combine(fixture.Paths.Data, "Second.zip");
        WriteResourcePack(first);
        WriteResourcePack(second);
        var options = Path.Combine(storage, "options.txt");
        File.WriteAllText(options, "fov:70\nresourcePacks:[]\n");
        await fixture.Ok("minecraft", "resourcepack", "add", first, "--name", "First.zip");
        await fixture.Ok("minecraft", "resourcepack", "add", second, "--name", "Second.zip");
        await fixture.Ok("minecraft", "resourcepack", "enable", "First.zip");
        await fixture.Ok("minecraft", "resourcepack", "enable", "Second.zip");

        var ordered = await fixture.Ok(
            "--json", "minecraft", "resourcepack", "order", "Second.zip", "--index", "0");
        var orderPayload = MinecraftModuleFixture.Payload(ordered.StandardOutput);
        orderPayload.GetProperty("instanceId").GetString().Should().Be("demo");
        orderPayload.GetProperty("name").GetString().Should().Be("Second.zip");
        orderPayload.GetProperty("index").GetInt32().Should().Be(0);

        File.ReadAllText(options).Should().Be(
            "fov:70\nresourcePacks:[\"file/Second.zip\",\"file/First.zip\"]\n");

        var refused = await fixture.Host.RunAsync(
            "minecraft", "resourcepack", "order", "Second.zip", "--index", "2");
        refused.Succeeded.Should().BeFalse();
        File.ReadAllText(options).Should().Be(
            "fov:70\nresourcePacks:[\"file/Second.zip\",\"file/First.zip\"]\n");
    }

    [Fact]
    public async Task ARefusedOptionsLineIsNeverRewritten()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        Directory.CreateDirectory(storage);
        var pack = Path.Combine(fixture.Paths.Data, "Better.zip");
        Directory.CreateDirectory(fixture.Paths.Data);
        WriteResourcePack(pack);
        await fixture.Ok("minecraft", "resourcepack", "add", pack);
        var options = Path.Combine(storage, "options.txt");
        File.WriteAllText(options, "resourcePacks:not-json\n");

        var enable = await fixture.Host.RunAsync(
            "minecraft", "resourcepack", "enable", "Better.zip");

        enable.Succeeded.Should().BeFalse();
        File.ReadAllText(options).Should().Be("resourcePacks:not-json\n");
    }

    [Fact]
    public async Task ShaderPackSelectionUsesIrisAndRefusesWithoutAnOptionsFile()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var pack = Path.Combine(fixture.Paths.Data, "Complementary.zip");
        Directory.CreateDirectory(fixture.Paths.Data);
        using (var zip = ZipFile.Open(pack, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("shaders/shader.fsh");
            using var stream = entry.Open();
            stream.Write([1, 2, 3]);
        }

        await fixture.Ok("minecraft", "shaderpack", "add", pack);
        var listed = await fixture.Ok("--json", "minecraft", "shaderpack", "list");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("packs").GetArrayLength().Should().Be(1);
        File.Exists(Path.Combine(storage, "shaderpacks", "Complementary.zip")).Should().BeTrue();
        File.Exists(Path.Combine(storage, "optionsshaders.txt")).Should().BeFalse();

        var refused = await fixture.Host.RunAsync(
            "--json", "minecraft", "shaderpack", "select", "Complementary.zip");
        refused.Succeeded.Should().BeFalse();
        MinecraftModuleFixture.Error(refused.StandardOutput)
            .GetProperty("code").GetString()
            .Should().Be("minecraft.shader.selection");
        File.Exists(Path.Combine(storage, "config", "iris.properties")).Should().BeFalse();
        File.Exists(Path.Combine(storage, "optionsshaders.txt")).Should().BeFalse();

        Directory.CreateDirectory(Path.Combine(storage, "config"));
        var iris = Path.Combine(storage, "config", "iris.properties");
        File.WriteAllText(iris, "shaderPack=\nenableShaders=false\n");

        var selectedRun = await fixture.Ok(
            "--json", "minecraft", "shaderpack", "select", "Complementary.zip");
        var selectedAction = MinecraftModuleFixture.Payload(selectedRun.StandardOutput);
        selectedAction.GetProperty("instanceId").GetString().Should().Be("demo");
        selectedAction.GetProperty("name").GetString().Should().Be("Complementary.zip");
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=Complementary.zip")
            .And.Contain("enableShaders=true");
        var selected = await fixture.Ok("--json", "minecraft", "shaderpack", "list");
        MinecraftModuleFixture.Payload(selected.StandardOutput)
            .GetProperty("packs")[0].GetProperty("enabled").GetBoolean().Should().BeTrue();

        var disabledRun = await fixture.Ok(
            "--json", "minecraft", "shaderpack", "disable");
        var disabledAction = MinecraftModuleFixture.Payload(disabledRun.StandardOutput);
        disabledAction.GetProperty("instanceId").GetString().Should().Be("demo");
        disabledAction.GetProperty("disabled").GetBoolean().Should().BeTrue();
        File.ReadAllText(iris).Should()
            .Contain("shaderPack=Complementary.zip")
            .And.Contain("enableShaders=false");
        var disabled = await fixture.Ok("--json", "minecraft", "shaderpack", "list");
        MinecraftModuleFixture.Payload(disabled.StandardOutput)
            .GetProperty("packs")[0].GetProperty("enabled").GetBoolean().Should().BeFalse();

        await fixture.Ok("minecraft", "shaderpack", "remove", "Complementary.zip", "--yes");
        File.Exists(Path.Combine(storage, "shaderpacks", "Complementary.zip")).Should().BeFalse();
    }

    private static void WriteResourcePack(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("pack.mcmeta");
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream);
        writer.Write("""{"pack":{"pack_format":15,"description":"Test pack"}}""");
    }
}
