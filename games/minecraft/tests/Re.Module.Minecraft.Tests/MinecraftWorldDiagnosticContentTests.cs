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
        (await fixture.Ok("minecraft", "world", "backups"))
            .StandardOutput.Should().Contain("Alpha-");

        await fixture.Ok(
            "minecraft", "world", "import", export, "--name", "Imported");
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeTrue();

        var refused = await fixture.Host.RunAsync(
            "minecraft", "world", "delete", "Imported");
        refused.Succeeded.Should().BeFalse();
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeTrue();

        await fixture.Ok("minecraft", "world", "delete", "Imported", "--yes");
        Directory.Exists(Path.Combine(storage, "saves", "Imported")).Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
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
        tailPayload.GetProperty("content").GetString()
            .Should().Contain("line 3").And.Contain("line 4")
            .And.NotContain("line 1");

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

        await fixture.Ok("minecraft", "resourcepack", "enable", "Better.zip");
        var options = File.ReadAllText(Path.Combine(storage, "options.txt"));
        options.Should().Contain("fov:70")
            .And.Contain("resourcePacks:[\"file/Better.zip\"]");

        var enabled = await fixture.Ok("--json", "minecraft", "resourcepack", "list");
        MinecraftModuleFixture.Payload(enabled.StandardOutput)
            .GetProperty("packs")[0].GetProperty("enabled").GetBoolean().Should().BeTrue();

        await fixture.Ok("minecraft", "resourcepack", "disable", "Better.zip");
        File.ReadAllText(Path.Combine(storage, "options.txt"))
            .Should().Contain("resourcePacks:[]");

        var refused = await fixture.Host.RunAsync(
            "minecraft", "resourcepack", "remove", "Better.zip");
        refused.Succeeded.Should().BeFalse();
        File.Exists(Path.Combine(storage, "resourcepacks", "Better.zip")).Should().BeTrue();

        await fixture.Ok("minecraft", "resourcepack", "remove", "Better.zip", "--yes");
        File.Exists(Path.Combine(storage, "resourcepacks", "Better.zip")).Should().BeFalse();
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
    public async Task ShaderPacksListAddAndRemoveWithoutSelecting()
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
