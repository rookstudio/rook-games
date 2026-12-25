using System.IO.Compression;
using System.Text;
using FluentAssertions;
using System.Security.Cryptography;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Tests.Instances;

/// <summary>A Prism import is an untrusted archive: its central directory must be proved safe before
/// the descriptor exists, and nothing may be published outside the instance tree.</summary>
public sealed class MinecraftInstanceArchiveTests
{
    [Theory]
    [InlineData(".minecraft/../escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/drive.txt")]
    [InlineData("~icons.png")]
    [InlineData("minecraft/~icons/../../escape.txt")]
    [InlineData("/~icons.png")]
    [InlineData("C:/~icons.png")]
    public async Task Hostile_entry_path_is_refused_before_anything_is_written(string hostile)
    {
        var world = NewDirectory();
        try
        {
            var archivePath = CreateArchive(
                world,
                ("instance.cfg", "name=Bad\n", 0),
                (".minecraft/options.txt", "options", 0),
                (hostile, "hostile", 0));

            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var exception = await Assert.ThrowsAsync<MinecraftInstanceArchiveException>(
                () => archive.ImportAsync(archivePath, "Bad"));
            exception.Code.Should().Be(MinecraftInstanceArchive.ImportErrorCode);

            (await registry.GetAsync("bad")).Should().BeNull();
            File.Exists(Path.Combine(world, "escape.txt")).Should().BeFalse();
            File.Exists(Path.Combine(world, "absolute.txt")).Should().BeFalse();
            File.Exists(Path.Combine(world, "drive.txt")).Should().BeFalse();
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Duplicate_or_case_colliding_entries_are_refused()
    {
        var world = NewDirectory();
        try
        {
            var archivePath = CreateArchive(
                world,
                ("instance.cfg", "name=Dupe\n", 0),
                (".minecraft/options.txt", "one", 0),
                (".minecraft/Options.txt", "two", 0));

            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var exception = await Assert.ThrowsAsync<MinecraftInstanceArchiveException>(
                () => archive.ImportAsync(archivePath, "Dupe"));
            exception.Code.Should().Be(MinecraftInstanceArchive.ImportErrorCode);
            exception.Message.Should().Contain("Duplicate");
            (await registry.GetAsync("dupe")).Should().BeNull();
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Symbolic_link_entry_is_refused()
    {
        var world = NewDirectory();
        try
        {
            var archivePath = CreateArchive(
                world,
                ("instance.cfg", "name=Link\n", 0),
                (".minecraft/options.txt", "options", 0),
                (".minecraft/link.jar", "target", 0xA000));

            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var exception = await Assert.ThrowsAsync<MinecraftInstanceArchiveException>(
                () => archive.ImportAsync(archivePath, "Link"));
            exception.Code.Should().Be(MinecraftInstanceArchive.ImportErrorCode);
            exception.Message.Should().Contain("symbolic link");
            (await registry.GetAsync("link")).Should().BeNull();
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task A_custom_component_uid_is_imported_as_a_pin()
    {
        var world = NewDirectory();
        try
        {
            var archivePath = Path.Combine(world, $"input-{Guid.NewGuid():N}.zip");
            using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "mmc-pack.json", """
                    {
                      "formatVersion": 1,
                      "components": [
                        { "uid": "net.minecraft", "version": "1.20.1" },
                        { "uid": "com.example.custom-jar", "version": "1.0" }
                      ]
                    }
                    """);
                WriteEntry(zip, "instance.cfg", "name=Custom\n");
                WriteEntry(zip, ".minecraft/options.txt", "options");
            }

            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var result = await archive.ImportAsync(archivePath, "Custom");

            result.Warnings.Should().BeEmpty();
            (await registry.GetAsync("custom"))!.Components.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new MinecraftComponent
                {
                    Uid = "com.example.custom-jar",
                    Version = "1.0",
                });
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Derived_prism_components_are_warned_about_not_refused()
    {
        var world = Path.Combine(Path.GetTempPath(), "rook-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(world);
        try
        {
            var archivePath = Path.Combine(world, $"input-{Guid.NewGuid():N}.zip");
            using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "mmc-pack.json", """
                    {
                      "formatVersion": 1,
                      "components": [
                        { "uid": "net.minecraft", "version": "1.20.1" },
                        { "uid": "net.fabricmc.fabric-loader", "version": "0.15.11" },
                        { "uid": "org.lwjgl3", "version": "3.3.1" },
                        { "uid": "net.fabricmc.intermediary", "version": "1.20.1" }
                      ]
                    }
                    """);
                WriteEntry(zip, "instance.cfg", "name=Derived\n");
                WriteEntry(zip, ".minecraft/options.txt", "options");
            }

            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var result = await archive.ImportAsync(archivePath, "Derived");

            result.Loader.Should().Be("net.fabricmc.fabric-loader");
            result.Warnings.Should().ContainSingle(warning =>
                warning.Contains("net.fabricmc.intermediary"));
            var imported = await registry.GetAsync("derived");
            imported.Should().NotBeNull();
            imported!.Components.Should().ContainSingle()
                .Which.Uid.Should().Be("org.lwjgl3");
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Export_and_import_preserve_metadata_component_pins()
    {
        var world = NewDirectory();
        try
        {
            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var instance = await registry.CreateAsync(new CreateMinecraftInstance(
                "pinned", "Pinned", "1.20.1"));
            instance = await registry.SetComponentsAsync(instance.Id,
            [
                new MinecraftComponent
                {
                    Uid = "org.lwjgl3",
                    Version = "3.3.5",
                    Order = 30,
                },
            ]);
            var archivePath = Path.Combine(world, "pinned.zip");
            var archive = new MinecraftInstanceArchive(registry, world);

            await archive.ExportAsync(instance, archivePath);
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                using var reader = new StreamReader(zip.GetEntry("mmc-pack.json")!.Open());
                (await reader.ReadToEndAsync()).Should().Contain("org.lwjgl3")
                    .And.Contain("3.3.5");
            }

            var imported = await archive.ImportAsync(archivePath, "PinnedCopy");
            var copy = await registry.GetAsync("pinnedcopy");
            imported.GameVersion.Should().Be("1.20.1");
            copy!.Components.Should().ContainSingle()
                .Which.Uid.Should().Be("org.lwjgl3");
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Export_and_import_preserve_local_component_jars()
    {
        var world = NewDirectory();
        try
        {
            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var instance = await registry.CreateAsync(new CreateMinecraftInstance(
                "localjar", "Local Jar", "1.20.1"));
            var root = Path.Combine(world, instance.StorageRoot);
            Directory.CreateDirectory(Path.Combine(root, "patches"));
            File.WriteAllBytes(Path.Combine(root, "patches", "patch.jar"), [1, 2, 3]);
            instance = await registry.SetComponentsAsync(instance.Id,
            [
                new MinecraftComponent
                {
                    Uid = "local.patch",
                    Version = "sha256-test",
                    Jar = "patches/patch.jar",
                    MainClass = "example.Main",
                    Tweakers = ["example.Tweaker"],
                    JvmArguments = ["-Dexample=1"],
                },
            ]);
            var archivePath = Path.Combine(world, "localjar.zip");
            var archive = new MinecraftInstanceArchive(registry, world);

            await archive.ExportAsync(instance, archivePath);
            var imported = await archive.ImportAsync(archivePath, "Local Jar Copy");

            imported.GameVersion.Should().Be("1.20.1");
            var copy = await registry.GetAsync("local-jar-copy");
            var component = copy!.Components.Should().ContainSingle().Subject;
            component.Jar.Should().Be("patches/patch.jar");
            component.MainClass.Should().Be("example.Main");
            component.Tweakers.Should().Equal("example.Tweaker");
            component.JvmArguments.Should().Equal("-Dexample=1");
            File.Exists(Path.Combine(world, copy.StorageRoot, "patches", "patch.jar"))
                .Should().BeTrue();
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Export_before_first_install_writes_a_valid_bundle()
    {
        var world = NewDirectory();
        try
        {
            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var instance = await registry.CreateAsync(new CreateMinecraftInstance(
                "empty", "Empty", "1.20.1"));
            var archivePath = Path.Combine(world, "empty.zip");
            var archive = new MinecraftInstanceArchive(registry, world);

            var result = await archive.ExportAsync(instance, archivePath);

            result.Files.Should().Be(2);
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                zip.GetEntry("mmc-pack.json").Should().NotBeNull();
                zip.GetEntry("instance.cfg").Should().NotBeNull();
            }

            var imported = await archive.ImportAsync(archivePath, "EmptyCopy");
            imported.GameVersion.Should().Be("1.20.1");
            (await registry.GetAsync("emptycopy")).Should().NotBeNull();
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Export_projects_the_active_mod_generation_into_mods()
    {
        var world = NewDirectory();
        try
        {
            var store = new MemoryStore();
            var registry = new MinecraftInstanceRegistry(store);
            var instance = await registry.CreateAsync(new CreateMinecraftInstance(
                "main", "Main", "1.20.1", MinecraftLoader.Fabric("0.15.11")));
            var root = Path.Combine(world, instance.StorageRoot);
            var bytes = "generated-jar"u8.ToArray();
            var target = $"{ModGeneration.Directory("g1")}/a.jar";
            var source = Path.Combine(root, target);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllBytesAsync(source, bytes);
            await store.SetAsync(
                new EntityRef(MinecraftModDesiredState.ComponentId, "main"),
                new MinecraftModDesiredState
                {
                    Revision = 1,
                    Requested = [],
                    Active = new ResolvedModLock(
                        1,
                        [],
                        new ModGenerationRecipe(
                            "g1",
                            [
                                new ModGenerationItem(
                                    target,
                                    new Uri("https://example.invalid/a.jar"),
                                    new Uri("https://example.invalid/project"),
                                    "sha256:" + Convert.ToHexStringLower(
                                        SHA256.HashData(bytes)),
                                    bytes.Length,
                                    "modrinth",
                                    "project",
                                    "file"),
                            ])),
                });

            var archivePath = Path.Combine(world, "bundle.zip");
            var archive = new MinecraftInstanceArchive(registry, world, store);
            await archive.ExportAsync(instance, archivePath);

            using var zip = ZipFile.OpenRead(archivePath);
            var entry = zip.GetEntry(".minecraft/mods/a.jar");
            entry.Should().NotBeNull();
            using var stream = entry!.Open();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            copy.ToArray().Should().Equal(bytes);
        }
        finally
        {
            Delete(world);
        }
    }

    [Theory]
    [InlineData("minecraft")]
    [InlineData(".minecraft")]
    public async Task Legitimate_tilde_named_entries_import_and_export_round_trip(string gameRoot)
    {
        var world = NewDirectory();
        try
        {
            var archivePath = CreateArchive(
                world,
                ("instance.cfg", "name=Tilde\n", 0),
                ($"{gameRoot}/resourcepacks/HoxLand Unique Dark/assets/appleskin/textures/~icons.png",
                    "tilde-icon", 0),
                ($"{gameRoot}/journeymap/server/5.10/journeymap.server.minecraft~the_nether.config",
                    "journeymap", 0));
            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var archive = new MinecraftInstanceArchive(registry, world);

            var imported = await archive.ImportAsync(archivePath, "Tilde");
            var root = Path.Combine(world, imported.Instance.StorageRoot);
            File.ReadAllText(Path.Combine(
                    root, "resourcepacks", "HoxLand Unique Dark", "assets", "appleskin",
                    "textures", "~icons.png"))
                .Should().Be("tilde-icon");
            File.ReadAllText(Path.Combine(
                    root, "journeymap", "server", "5.10",
                    "journeymap.server.minecraft~the_nether.config"))
                .Should().Be("journeymap");

            var exportedPath = Path.Combine(world, "exported.zip");
            await archive.ExportAsync(imported.Instance, exportedPath);
            using (var zip = ZipFile.OpenRead(exportedPath))
            {
                zip.GetEntry(
                        ".minecraft/resourcepacks/HoxLand Unique Dark/assets/appleskin/"
                        + "textures/~icons.png")
                    .Should().NotBeNull();
            }
        }
        finally
        {
            Delete(world);
        }
    }

    [Fact]
    public async Task Merge_import_copies_legitimate_tilde_entries_into_existing_instance()
    {
        var world = NewDirectory();
        try
        {
            var registry = new MinecraftInstanceRegistry(new MemoryStore());
            var existing = await registry.CreateAsync(
                new CreateMinecraftInstance("existing", "Existing", "1.20.1"));
            var root = Path.Combine(world, existing.StorageRoot);
            Directory.CreateDirectory(Path.Combine(root, "saves"));
            File.WriteAllText(Path.Combine(root, "saves", "keep.txt"), "keep");
            var archivePath = CreateArchive(
                world,
                ("instance.cfg", "name=Existing\n", 0),
                ("minecraft/resourcepacks/HoxLand Unique Dark/textures/~icons.png", "merged", 0));
            var archive = new MinecraftInstanceArchive(registry, world);

            var merged = await archive.ImportAsync(archivePath, "Existing", replace: true);

            merged.Merged.Should().BeTrue();
            File.ReadAllText(Path.Combine(
                    root, "saves", "keep.txt"))
                .Should().Be("keep");
            File.ReadAllText(Path.Combine(
                    root, "resourcepacks", "HoxLand Unique Dark", "textures", "~icons.png"))
                .Should().Be("merged");
        }
        finally
        {
            Delete(world);
        }
    }

    private static string CreateArchive(
        string world,
        params (string Name, string Content, int UnixMode)[] entries)
    {
        var path = Path.Combine(world, $"input-{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(zip, "mmc-pack.json", """
            {
              "formatVersion": 1,
              "components": [
                { "uid": "net.minecraft", "version": "1.20.1" }
              ]
            }
            """);
        foreach (var (name, content, mode) in entries)
            WriteEntry(zip, name, content, mode);
        return path;
    }

    private static void WriteEntry(
        ZipArchive zip,
        string name,
        string content,
        int UnixMode = 0)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        if (UnixMode != 0)
            entry.ExternalAttributes = UnixMode << 16;
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes);
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "re-minecraft-eco-archive", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
