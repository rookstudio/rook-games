using FluentAssertions;
using Re.Eco.Hytale;
using Re.Module.Hytale;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleWorldCommandTests
{
    [Fact]
    public async Task ShowReturnsTheWorldSizeAndPreview()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var world = Path.Combine(instance.UserDataDirectory, "Saves", "WorldA");
            Directory.CreateDirectory(world);
            File.WriteAllBytes(Path.Combine(world, "preview.png"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllText(Path.Combine(world, "level.dat"), "world data");

            var result = await new HytaleWorldOperations(game).ExecuteAsync(
                "hytale.worlds.show",
                new HytaleWorldShowInput("WorldA"),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var view = result.Payload.Should().BeOfType<HytaleWorldView>().Subject;
            view.InstanceId.Should().Be(instance.Id);
            view.Name.Should().Be("WorldA");
            view.SizeBytes.Should().BeGreaterThan(0);
            view.PreviewPath.Should().NotBeNull();
            view.PreviewPath!.Should().EndWith("preview.png");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteRefusesWithoutConfirmationAndKeepsTheWorld()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var world = Path.Combine(instance.UserDataDirectory, "Saves", "WorldA");
            Directory.CreateDirectory(world);

            var result = await new HytaleWorldOperations(game).ExecuteAsync(
                "hytale.worlds.delete",
                new HytaleWorldDeleteInput("WorldA"),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Message.Should().Contain("--yes");
            Directory.Exists(world).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteRemovesOnlyTheNamedWorld()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            var saves = Path.Combine(instance.UserDataDirectory, "Saves");
            var world = Path.Combine(saves, "WorldA");
            var keep = Path.Combine(saves, "KeepMe");
            Directory.CreateDirectory(world);
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(world, "level.dat"), "world data");

            var result = await new HytaleWorldOperations(game).ExecuteAsync(
                "hytale.worlds.delete",
                new HytaleWorldDeleteInput("WorldA", Yes: true),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            result.Payload.Should().BeOfType<HytaleWorldDeleteView>()
                .Which.Deleted.Should().BeTrue();
            Directory.Exists(world).Should().BeFalse();
            Directory.Exists(keep).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteRefusesAParentTraversalWorldName()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);

            var result = await new HytaleWorldOperations(game).ExecuteAsync(
                "hytale.worlds.delete",
                new HytaleWorldDeleteInput("..", Yes: true),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Message.Should().Contain("not a Hytale world folder name");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteRefusesWhileTheClientIsRunning()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, _, instance) = TestTree.Instance(root);
            var world = Path.Combine(instance.UserDataDirectory, "Saves", "WorldA");
            Directory.CreateDirectory(world);
            var game = new HytaleGame(
                state,
                new HytaleDiscovery(new HytaleDiscoveryOptions(
                    GameDirectory: Path.Combine(root, "game"),
                    Home: root,
                    XdgDataHome: Path.Combine(root, "xdg"))),
                TestTree.Probe(),
                isRunning: () => true);

            var result = await new HytaleWorldOperations(game).ExecuteAsync(
                "hytale.worlds.delete",
                new HytaleWorldDeleteInput("WorldA", Yes: true),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Message.Should().Contain("running");
            Directory.Exists(world).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
