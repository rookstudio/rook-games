using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>An instance export must be a complete Prism/MultiMC bundle: the pin and launch settings
/// survive a round trip, user data lands under <c>.minecraft/</c>, and nothing the launcher owns
/// (libraries, assets, versions, logs, transient files) enters the archive or the imported copy.</summary>
public sealed class MinecraftInstanceArchiveTests
{
    [Fact]
    public async Task Export_then_import_round_trips_settings_and_user_data()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync(
            "ArcDemo", loader: "fabric", loaderVersion: "0.15.11");
        await fixture.Ok(
            "minecraft", "instance", "configure", "ArcDemo",
            "--min-memory", "1024",
            "--max-memory", "3072",
            "--width", "1280",
            "--height", "720",
            "--fullscreen",
            "--server", "example.org",
            "--port", "25566",
            "--jvm-args", "-XX:+UseZGC");

        var sourceRoot = fixture.StorageRoot(instance);
        Write(sourceRoot, "options.txt", "options");
        Write(sourceRoot, "servers.dat", "servers");
        Write(sourceRoot, "optionsshaders.txt", "shaders");
        Write(sourceRoot, "mods/example.jar", "mod");
        Write(sourceRoot, "config/example.toml", "config");
        Write(sourceRoot, "defaultconfigs/defaults.toml", "defaults");
        Write(sourceRoot, "saves/MyWorld/level.dat", "level");
        Write(sourceRoot, "screenshots/shot.png", "png");
        Write(sourceRoot, "resourcepacks/rp.zip", "rp");
        Write(sourceRoot, "shaderpacks/shader.zip", "shader");
        Write(sourceRoot, "datapacks/dp.zip", "datapack");
        Write(sourceRoot, "customdir/note.txt", "note");

        Write(sourceRoot, "libraries/lib.jar", "library");
        Write(sourceRoot, "assets/objects/x", "asset");
        Write(sourceRoot, "versions/1.20.1/1.20.1.json", "version");
        Write(sourceRoot, "runtime/bin/java", "runtime");
        Write(sourceRoot, "natives/native.bin", "native");
        Write(sourceRoot, "mod-generations/g/mods/generated.jar", "generated");
        Write(sourceRoot, "logs/latest.log", "log");
        Write(sourceRoot, "crash-reports/crash.txt", "crash");
        Write(sourceRoot, ".part-upload", "part");
        Write(sourceRoot, "journal.json", "journal");

        var archive = Path.Combine(
            Path.GetTempPath(), $"re-instance-{Guid.NewGuid():N}.zip");
        try
        {
            var adapter = new InstanceArchiveAdapter(
                fixture.Host.ModuleStore,
                fixture.Workspace,
                fixture.SelectedFiles,
                fixture.ScratchDirectory);
            var exported = await adapter.ExecuteAsync(
                "instance.export",
                new InstanceExportInput("ArcDemo", archive),
                fixture.Context(),
                CancellationToken.None);
            exported.Succeeded.Should().BeTrue(exported.Error?.Message);
            exported.Payload.Should().BeOfType<MinecraftInstanceArchiveExportView>()
                .Which.Files.Should().BeGreaterThan(0);

            AssertArchiveContents(archive);

            var refusedExport = await adapter.ExecuteAsync(
                "instance.export",
                new InstanceExportInput("ArcDemo", archive),
                fixture.Context(),
                CancellationToken.None);
            refusedExport.Succeeded.Should().BeFalse();
            refusedExport.Error!.Code.Should().Be(MinecraftInstanceArchive.ExportErrorCode);
            refusedExport.Error.Message.Should().Contain("--replace");

            var replaced = await adapter.ExecuteAsync(
                "instance.export",
                new InstanceExportInput("ArcDemo", archive, Replace: true),
                fixture.Context(),
                CancellationToken.None);
            replaced.Succeeded.Should().BeTrue(replaced.Error?.Message);

            var imported = await adapter.ExecuteAsync(
                "instance.import",
                new InstanceImportInput(archive, "ArcCopy"),
                fixture.Context(),
                CancellationToken.None);
            imported.Succeeded.Should().BeTrue(imported.Error?.Message);
            var importView = imported.Payload.Should()
                .BeOfType<MinecraftInstanceArchiveImportView>().Subject;
            importView.Merged.Should().BeFalse();
            var copyId = importView.Instance;

            var descriptor = await fixture.Host.ModuleStore.GetAsync<MinecraftInstance>(
                new EntityRef(MinecraftInstance.ComponentId, copyId));
            descriptor.Should().NotBeNull();
            descriptor!.DisplayName.Should().Be("ArcCopy");
            descriptor.GameVersion.Should().Be("1.20.1");
            descriptor.Loader.Should().Be(MinecraftLoader.Fabric("0.15.11"));
            descriptor.Launch.MinimumMemoryMiB.Should().Be(1024);
            descriptor.Launch.MaximumMemoryMiB.Should().Be(3072);
            descriptor.Launch.Width.Should().Be(1280);
            descriptor.Launch.Height.Should().Be(720);
            descriptor.Launch.Fullscreen.Should().BeTrue();
            descriptor.Launch.ServerAddress.Should().Be("example.org");
            descriptor.Launch.ServerPort.Should().Be(25566);
            descriptor.Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC");

            var copyRoot = fixture.StorageRoot(copyId);
            Read(copyRoot, "options.txt").Should().Be("options");
            Read(copyRoot, "saves/MyWorld/level.dat").Should().Be("level");
            Read(copyRoot, "mods/example.jar").Should().Be("mod");
            Read(copyRoot, "customdir/note.txt").Should().Be("note");
            Directory.Exists(Path.Combine(copyRoot, "libraries")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "assets")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "versions")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "runtime")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "natives")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "mod-generations")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "logs")).Should().BeFalse();
            Directory.Exists(Path.Combine(copyRoot, "crash-reports")).Should().BeFalse();
            File.Exists(Path.Combine(copyRoot, ".part-upload")).Should().BeFalse();
            File.Exists(Path.Combine(copyRoot, "journal.json")).Should().BeFalse();

            var refusedImport = await adapter.ExecuteAsync(
                "instance.import",
                new InstanceImportInput(archive, "ArcCopy"),
                fixture.Context(),
                CancellationToken.None);
            refusedImport.Succeeded.Should().BeFalse();
            refusedImport.Error!.Code.Should().Be(MinecraftInstanceArchive.ImportErrorCode);
            refusedImport.Error.Message.Should().Contain("--replace");

            // A merge replaces files the archive carries and keeps local-only user data.
            File.WriteAllText(Path.Combine(copyRoot, "options.txt"), "locally changed");
            Write(copyRoot, "customdir/local.txt", "local");
            var merged = await adapter.ExecuteAsync(
                "instance.import",
                new InstanceImportInput(archive, "ArcCopy", Replace: true),
                fixture.Context(),
                CancellationToken.None);
            merged.Succeeded.Should().BeTrue(merged.Error?.Message);
            merged.Payload.Should().BeOfType<MinecraftInstanceArchiveImportView>()
                .Which.Merged.Should().BeTrue();
            Read(copyRoot, "options.txt").Should().Be("options");
            Read(copyRoot, "customdir/local.txt").Should().Be("local");
        }
        finally
        {
            if (File.Exists(archive))
                File.Delete(archive);
        }
    }

    private static void AssertArchiveContents(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        var names = zip.Entries.Select(entry => entry.FullName).ToArray();
        names.Should().Contain("instance.cfg");
        names.Should().Contain("mmc-pack.json");
        names.Should().Contain(".minecraft/options.txt");
        names.Should().Contain(".minecraft/servers.dat");
        names.Should().Contain(".minecraft/optionsshaders.txt");
        names.Should().Contain(".minecraft/mods/example.jar");
        names.Should().Contain(".minecraft/config/example.toml");
        names.Should().Contain(".minecraft/defaultconfigs/defaults.toml");
        names.Should().Contain(".minecraft/saves/MyWorld/level.dat");
        names.Should().Contain(".minecraft/screenshots/shot.png");
        names.Should().Contain(".minecraft/resourcepacks/rp.zip");
        names.Should().Contain(".minecraft/shaderpacks/shader.zip");
        names.Should().Contain(".minecraft/datapacks/dp.zip");
        names.Should().Contain(".minecraft/customdir/note.txt");

        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/libraries/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/assets/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/versions/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/runtime/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/natives/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/mod-generations/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/logs/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.StartsWith(
            ".minecraft/crash-reports/", StringComparison.Ordinal));
        names.Should().NotContain(name => name.Contains(".part-", StringComparison.Ordinal));
        names.Should().NotContain(name => name.EndsWith(
            "/journal.json", StringComparison.Ordinal));

        // Deterministic exports use the oldest timestamp the zip format can represent.
        zip.Entries.Should().OnlyContain(entry => entry.LastWriteTime.Year == 1980);

        ReadEntry(zip, "mmc-pack.json").Should()
            .Contain("\"formatVersion\": 1")
            .And.Contain("\"uid\": \"net.minecraft\"")
            .And.Contain("\"uid\": \"net.fabricmc.fabric-loader\"")
            .And.Contain("\"version\": \"0.15.11\"");
        var config = ReadEntry(zip, "instance.cfg");
        config.Should()
            .Contain("name=ArcDemo")
            .And.Contain("MinMemAlloc=1024")
            .And.Contain("MaxMemAlloc=3072")
            .And.Contain("MinecraftWinWidth=1280")
            .And.Contain("MinecraftWinHeight=720")
            .And.Contain("MinecraftWinStartFullscreen=true")
            .And.Contain("JvmArgs=-XX:+UseZGC")
            .And.Contain("JoinServerOnLaunch=true")
            .And.Contain("JoinServerOnLaunchAddress=example.org:25566");
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        entry.Should().NotBeNull($"the archive must contain '{name}'");
        using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string root, string relative) =>
        File.ReadAllText(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
}
