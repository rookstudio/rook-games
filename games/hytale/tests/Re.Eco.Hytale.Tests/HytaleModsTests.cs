using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleModsTests
{
    [Fact]
    public async Task ListsManifestMetadataAndFolderMods()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var mods = new HytaleMods(game);
            var jar = Path.Combine(instance.UserDataDirectory, "Mods", "Example.jar");
            WriteJar(jar);

            var listed = await mods.ListAsync(instance.Id);
            var mod = listed.Should().ContainSingle().Subject;
            mod.Title.Should().Be("ExampleMod");
            mod.Id.Should().Be("Example:ExampleMod");
            mod.Version.Should().Be("1.2.3");
            mod.Readable.Should().BeTrue();
            mod.Dependencies.Should().Contain("Other");
            mods.Count(instance).Should().Be(1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddsAndRemovesOneArchiveWithConsent()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var mods = new HytaleMods(game);
            var source = Path.Combine(root, "Download.jar");
            WriteJar(source);

            var refused = () => mods.AddAsync(instance.Id, source, allowWrite: false);
            await refused.Should().ThrowAsync<HytaleException>()
                .WithMessage("*--allow-write*");
            var added = await mods.AddAsync(instance.Id, source, allowWrite: true);
            added.File.Should().Be("Download.jar");
            File.Exists(Path.Combine(instance.UserDataDirectory, "Mods", "Download.jar"))
                .Should().BeTrue();

            var refusedRemove = () => mods.RemoveAsync(
                instance.Id, "Download.jar", confirmed: false);
            await refusedRemove.Should().ThrowAsync<HytaleException>()
                .WithMessage("*--yes*");
            var traversal = () => mods.RemoveAsync(
                instance.Id, "../Download.jar", confirmed: true);
            await traversal.Should().ThrowAsync<HytaleException>();
            await mods.RemoveAsync(instance.Id, "Download.jar", confirmed: true);
            File.Exists(Path.Combine(instance.UserDataDirectory, "Mods", "Download.jar"))
                .Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ListsWorldDirectories()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var world = Path.Combine(instance.UserDataDirectory, "Saves", "My World");
            Directory.CreateDirectory(world);
            var worlds = new HytaleWorlds(game);
            var listed = await worlds.ListAsync(instance.Id);
            listed.Should().ContainSingle().Which.Name.Should().Be("My World");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(HytaleGame Game, HytaleInstance Instance)> PrepareAsync(string root)
    {
        var gameDirectory = Path.Combine(root, "game");
        TestTree.Client(gameDirectory);
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var instance = await state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                true,
                null,
                "release",
                null,
                null,
                "test"),
            select: true);
        Directory.CreateDirectory(Path.Combine(instance.UserDataDirectory, "Mods"));
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        return (game, instance);
    }

    private static void WriteJar(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("manifest.json");
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, Encoding.UTF8);
        writer.Write(
            "{\"Group\":\"Example\",\"Name\":\"ExampleMod\",\"Version\":\"1.2.3\","
            + "\"Dependencies\":{\"Other\":\"^1.0.0\"}}");
    }
}
