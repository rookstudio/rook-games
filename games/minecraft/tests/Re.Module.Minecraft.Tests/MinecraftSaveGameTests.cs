using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The save capability is the same sealed boundary a launch and a plan use: every root is
/// an absolute path below the instance's storage root, and no root is inferred by the platform.</summary>
public sealed class MinecraftSaveGameTests
{
    [Fact]
    public async Task SaveSetExposesTheExactUserOwnedRoots()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var saves = game.Should().BeAssignableTo<ISaveGame>().Subject;

        var set = await saves.GetAsync(instanceId);
        set.Should().NotBeNull();
        set!.Roots.Select(root => root.Id).Should().Equal(
            "saves", "config", "screenshots", "resourcepacks", "shaderpacks");
        set.Roots.Select(root => root.Path).Should().Equal(
            Root(fixture, instanceId, "saves"),
            Root(fixture, instanceId, "config"),
            Root(fixture, instanceId, "screenshots"),
            Root(fixture, instanceId, "resourcepacks"),
            Root(fixture, instanceId, "shaderpacks"));
        set.Roots.Select(root => root.DisplayName).Should().Equal(
            "Saves", "Config", "Screenshots", "Resource packs", "Shader packs");
    }

    [Fact]
    public async Task UnknownInstanceHasNoSaveSet()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var saves = game.Should().BeAssignableTo<ISaveGame>().Subject;

        (await saves.GetAsync("missing")).Should().BeNull();
    }

    private static string Root(MinecraftModuleFixture fixture, string instanceId, string name) =>
        Path.GetFullPath(Path.Combine(fixture.StorageRoot(instanceId), name));
}
