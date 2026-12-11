using System.Net;
using FluentAssertions;
using Re.Product;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleContentDeploymentTests
{
    [Fact]
    public async Task InstallRecordsEngineOwnershipAndPurgeLeavesLocalMods()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]"));
            var mods = new HytaleModsService(game, new HytaleCatalogClient(http));
            await mods.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);

            var deployment = new HytaleContentDeployment(game);
            var inspected = await deployment.InspectAsync("play");
            inspected.Files.Should().ContainSingle()
                .Which.State.Should().Be(ContentDeploymentStates.Deployed);
            inspected.Files.Should().ContainSingle()
                .Which.EntryId.Should().Be("modifold:alpha");

            var local = Path.Combine(HytaleLayout.Mods(instance.UserDataDirectory), "local.jar");
            await File.WriteAllTextAsync(local, "local");

            var purged = await deployment.PurgeAsync(
                new ContentDeploymentPurgeRequest("play", Confirmed: true));

            purged.Applied.Should().BeTrue();
            File.Exists(Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar")).Should().BeFalse();
            File.Exists(local).Should().BeTrue();
            new HytaleContentState(state).Read("play").Entries.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ManagedRemoveGoesThroughTheEngineAndClearsTheLock()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]"));
            var mods = new HytaleModsService(game, new HytaleCatalogClient(http));
            await mods.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);

            (await new HytaleMods(game).RemoveAsync("play", "alpha.jar", confirmed: true))
                .Should().BeTrue();

            File.Exists(Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar")).Should().BeFalse();
            new HytaleContentState(state).Read("play").Entries.Should().BeEmpty();
            (await new HytaleContentDeployment(game).InspectAsync("play"))
                .Files.Should().NotContain(file => file.EntryId != null);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovingAnInstanceForgetsDeploymentState()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha",
                ("a1", "1.0", "alpha.jar", bytes, CatalogFixtures.Sha256(bytes)),
                dependencies: "[]"));
            await new HytaleModsService(game, new HytaleCatalogClient(http)).InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            var deploymentState = Path.Combine(game.State.Root, "deployment", "play");
            Directory.Exists(deploymentState).Should().BeTrue();

            await game.RemoveInstanceAsync("play", deleteUserData: true);

            File.Exists(Path.Combine(deploymentState, "lockfile.json")).Should().BeFalse();
            File.Exists(Path.Combine(deploymentState, "deployment.journal.jsonl")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
