using System.IO.Compression;
using System.Text.Json;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleInstancePackageTests
{
    [Fact]
    public async Task ExportsABuildAndImportsItAsALauncherOwnedInstance()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "build.zip");

            var exported = await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Build,
                HytalePackageFormat.Zip,
                allowWrite: true);

            exported.Kind.Should().Be("build");
            exported.Format.Should().Be("zip");
            exported.Files.Should().BeGreaterThan(0);
            File.Exists(destination).Should().BeTrue();
            using (var zip = ZipFile.OpenRead(destination))
            {
                var names = zip.Entries.Select(entry => entry.FullName).ToArray();
                names.Should().Contain(
                [
                    "hytale-package.json",
                    "game/game.bin",
                    "game/Data/x.txt",
                    "game/Client/HytaleClient",
                    "userdata/Saves/World/level.dat",
                    "userdata/Mods/Cool.jar",
                ]);
                names.Should().NotContain("game/UserData/skip.txt");
                names.Should().NotContain(name => name.StartsWith("userdata/UserData/"));
                using var manifest = ReadManifest(zip);
                var rootElement = manifest.RootElement;
                rootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
                rootElement.GetProperty("name").GetString().Should().Be("Play");
                rootElement.GetProperty("branch").GetString().Should().Be("release");
                rootElement.GetProperty("build").GetString().Should().Be("72");
                rootElement.GetProperty("versionName").GetString().Should().Be("2026.09.08-test");
                rootElement.GetProperty("source").GetString().Should().Be("test");
                rootElement.GetProperty("mods").EnumerateArray()
                    .Select(mod => mod.GetProperty("file").GetString())
                    .Should()
                    .Contain("Cool.jar");
            }

            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(second);
            var (secondState, secondGame) = RuntimeTestSupport.EmptyGame(second);
            var secondPackages = new HytaleInstancePackage(
                secondGame,
                RuntimeTestSupport.Installer(second));

            var imported = await secondPackages.ImportAsync(
                destination,
                name: null,
                instanceReference: null,
                allowWrite: true,
                allowDownload: false);

            imported.Registered.Should().BeTrue();
            imported.Kind.Should().Be("build");
            imported.InstanceName.Should().Be("Play");
            imported.InstanceId.Should().NotBeNull();
            imported.ClientInstalled.Should().BeTrue();
            imported.Branch.Should().Be("release");
            imported.Build.Should().Be("72");
            imported.VersionName.Should().Be("2026.09.08-test");
            var registered = (await secondState.ReadAsync()).Instances
                .Single(item => item.Id == imported.InstanceId);
            registered.Kind.Should().Be("imported");
            registered.Source.Should().Be("package");
            registered.OwnsUserData.Should().BeTrue();
            registered.GameDirectory.Should().Be(
                Path.Combine(secondState.Root, "instances", registered.Id, "game"));
            File.Exists(HytaleLayout.ClientExecutable(registered.GameDirectory))
                .Should()
                .BeTrue();
            File.Exists(Path.Combine(
                    HytaleLayout.Saves(registered.UserDataDirectory),
                    "World",
                    "level.dat"))
                .Should()
                .BeTrue();
            File.Exists(Path.Combine(
                    HytaleLayout.Mods(registered.UserDataDirectory),
                    "Cool.jar"))
                .Should()
                .BeTrue();

            var again = await secondPackages.ImportAsync(
                destination,
                name: null,
                instanceReference: null,
                allowWrite: true,
                allowDownload: false);
            again.InstanceId.Should().NotBe(imported.InstanceId);
            again.InstanceName.Should().Be("Play (2)");
            (await secondState.ReadAsync()).Instances.Should().HaveCount(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportsAndImportsAGamePackageWithoutUserData()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "game.zip");

            await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Game,
                HytalePackageFormat.Zip,
                allowWrite: true);

            using (var zip = ZipFile.OpenRead(destination))
            {
                var names = zip.Entries.Select(entry => entry.FullName).ToArray();
                names.Should().Contain("game/game.bin");
                names.Should().NotContain(name => name.StartsWith("userdata/"));
            }

            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(second);
            var (secondState, secondGame) = RuntimeTestSupport.EmptyGame(second);
            var imported = await new HytaleInstancePackage(
                    secondGame,
                    RuntimeTestSupport.Installer(second))
                .ImportAsync(destination, null, null, true, false);

            imported.Kind.Should().Be("game");
            imported.Registered.Should().BeTrue();
            imported.ClientInstalled.Should().BeTrue();
            var registered = (await secondState.ReadAsync()).Instances
                .Single(item => item.Id == imported.InstanceId);
            Directory.Exists(registered.UserDataDirectory).Should().BeTrue();
            Directory.EnumerateFileSystemEntries(registered.UserDataDirectory)
                .Should()
                .BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportsAModpackAndImportsItIntoAnExistingInstance()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "mods.zip");

            await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Modpack,
                HytalePackageFormat.Zip,
                allowWrite: true);

            using (var zip = ZipFile.OpenRead(destination))
            {
                var names = zip.Entries.Select(entry => entry.FullName).ToArray();
                names.Should().Contain("mods/Cool.jar");
                names.Should().NotContain(name => name.StartsWith("game/"));
            }

            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(second);
            var (secondState, secondGame, secondInstance) = RuntimeTestSupport.Game(second);
            var before = (await secondState.ReadAsync()).Instances.Count;
            var imported = await new HytaleInstancePackage(
                    secondGame,
                    RuntimeTestSupport.Installer(second))
                .ImportAsync(destination, null, "play", true, false);

            imported.Registered.Should().BeFalse();
            imported.Kind.Should().Be("modpack");
            imported.InstanceId.Should().Be(secondInstance.Id);
            File.Exists(Path.Combine(
                    HytaleLayout.Mods(secondInstance.UserDataDirectory),
                    "Cool.jar"))
                .Should()
                .BeTrue();
            (await secondState.ReadAsync()).Instances.Should().HaveCount(before);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ModpackRoundTripsTheContentLockOnlyForPresentFiles()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            new HytaleContentState(game.State).Write(instance.Id, new HytaleContentLock(
                HytaleContentState.SchemaVersion,
                [
                    new HytaleContentEntry(
                        "modifold", "alpha", "f1", "Cool", "1.0.0", "Cool.jar",
                        Enabled: true,
                        "0163f1eea7894350060624d315234d40c508ab251ba121714e234503045faadd",
                        3, ["modifold:beta"],
                        DateTimeOffset.UtcNow,
                        "maker",
                        "release"),
                    new HytaleContentEntry(
                        "modifold", "missing", "f2", "Missing", "1.0.0", "Missing.jar",
                        Enabled: true, "def", 8, [],
                        DateTimeOffset.UtcNow),
                ]));
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "mods.zip");

            await packages.ExportAsync(
                "play", destination, HytalePackageKind.Modpack,
                HytalePackageFormat.Zip, allowWrite: true);

            using (var zip = ZipFile.OpenRead(destination))
            {
                var lockEntry = zip.GetEntry("hytale/content.json");
                lockEntry.Should().NotBeNull();
                using var stream = lockEntry!.Open();
                using var document = JsonDocument.Parse(stream);
                var entries = document.RootElement.GetProperty("entries");
                entries.GetArrayLength().Should().Be(2);
                entries[0].GetProperty("author").GetString().Should().Be("maker");
                entries[0].GetProperty("releaseType").GetString().Should().Be("release");
            }

            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(second);
            var (secondState, secondGame, secondInstance) = RuntimeTestSupport.Game(second);
            await new HytaleInstancePackage(
                    secondGame,
                    RuntimeTestSupport.Installer(second))
                .ImportAsync(destination, null, "play", true, false);

            var imported = new HytaleContentState(secondState).Read(secondInstance.Id);
            imported.Entries.Should().ContainSingle(entry =>
                entry.Key == "modifold:alpha"
                && entry.FileName == "Cool.jar"
                && entry.Author == "maker"
                && entry.ReleaseType == "release");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WritesATemplateAndImportsItAsAPendingInstance()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "template.json");

            var exported = await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Build,
                HytalePackageFormat.Json,
                allowWrite: true);

            exported.Files.Should().Be(0);
            using (var document = JsonDocument.Parse(File.ReadAllText(destination)))
            {
                var rootElement = document.RootElement;
                rootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
                rootElement.GetProperty("name").GetString().Should().Be("Play");
                rootElement.GetProperty("branch").GetString().Should().Be("release");
                rootElement.GetProperty("build").GetString().Should().Be("72");
                rootElement.GetProperty("mods").GetArrayLength().Should().Be(1);
            }

            var second = Path.Combine(root, "second");
            Directory.CreateDirectory(second);
            var (secondState, secondGame) = RuntimeTestSupport.EmptyGame(second);
            var imported = await new HytaleInstancePackage(
                    secondGame,
                    RuntimeTestSupport.Installer(second))
                .ImportAsync(destination, "Restored", null, true, false);

            imported.Format.Should().Be("json");
            imported.Kind.Should().Be("template");
            imported.Registered.Should().BeTrue();
            imported.InstanceName.Should().Be("Restored");
            imported.ClientInstalled.Should().BeFalse();
            imported.Build.Should().Be("72");
            var registered = (await secondState.ReadAsync()).Instances
                .Single(item => item.Id == imported.InstanceId);
            registered.Kind.Should().Be("imported");
            registered.Source.Should().Be("package");
            Directory.Exists(registered.GameDirectory).Should().BeTrue();
            Directory.EnumerateFileSystemEntries(registered.GameDirectory)
                .Should()
                .BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesATraversalEntry()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = RuntimeTestSupport.Game(root);
            var source = Path.Combine(root, "unsafe.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                WriteEntry(
                    zip,
                    "hytale-package.json",
                    """
                    { "schemaVersion": 1, "name": "Evil", "branch": "release" }
                    """);
                WriteEntry(zip, "game/Client/HytaleClient", "client");
                WriteEntry(zip, "../escaped.txt", "escaped");
            }

            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var import = async () => await packages.ImportAsync(source, null, null, true, false);

            await import.Should().ThrowAsync<HytaleException>()
                .WithMessage("*invalid*");
            File.Exists(Path.Combine(root, "escaped.txt")).Should().BeFalse();
            (await game.State.ReadAsync()).Instances.Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesADestinationInsideTheSourceTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(instance.GameDirectory, "package.zip");

            var export = async () => await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Game,
                HytalePackageFormat.Zip,
                allowWrite: true);

            await export.Should().ThrowAsync<HytaleException>()
                .WithMessage("*inside the source tree*");
            File.Exists(destination).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NeedsWriteConsentForExportAndImport()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));

            var export = async () => await packages.ExportAsync(
                "play",
                Path.Combine(root, "out.zip"),
                HytalePackageKind.Game,
                HytalePackageFormat.Zip,
                allowWrite: false);
            await export.Should().ThrowAsync<HytaleException>()
                .WithMessage("*--allow-write*");

            var import = async () => await packages.ImportAsync(
                Path.Combine(root, "missing.zip"), null, null, allowWrite: false,
                allowDownload: false);
            await import.Should().ThrowAsync<HytaleException>()
                .WithMessage("*--allow-write*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SkipsSymbolicLinksInTheGameTree()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = RuntimeTestSupport.Game(root);
            PrepareInstance(instance);
            var outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            Directory.CreateSymbolicLink(
                Path.Combine(instance.GameDirectory, "Linked"),
                outside);
            var packages = new HytaleInstancePackage(game, RuntimeTestSupport.Installer(root));
            var destination = Path.Combine(root, "out", "linked.zip");

            await packages.ExportAsync(
                "play",
                destination,
                HytalePackageKind.Game,
                HytalePackageFormat.Zip,
                allowWrite: true);

            using var zip = ZipFile.OpenRead(destination);
            zip.Entries
                .Should()
                .NotContain(entry => entry.FullName.StartsWith("game/Linked/"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void PrepareInstance(HytaleInstance instance)
    {
        TestTree.Client(instance.GameDirectory);
        File.WriteAllText(Path.Combine(instance.GameDirectory, "game.bin"), "game");
        var data = Path.Combine(instance.GameDirectory, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "x.txt"), "x");
        var nestedUserData = Path.Combine(instance.GameDirectory, "UserData");
        Directory.CreateDirectory(nestedUserData);
        File.WriteAllText(Path.Combine(nestedUserData, "skip.txt"), "skip");

        var saves = HytaleLayout.Saves(instance.UserDataDirectory);
        Directory.CreateDirectory(Path.Combine(saves, "World"));
        File.WriteAllText(Path.Combine(saves, "World", "level.dat"), "world");
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(mods, "Cool.jar"), "jar");
    }

    private static JsonDocument ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry("hytale-package.json")!;
        using var stream = entry.Open();
        return JsonDocument.Parse(stream);
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }
}
