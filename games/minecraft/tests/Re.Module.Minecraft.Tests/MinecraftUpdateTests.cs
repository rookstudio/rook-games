using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The same game contribution exposes its managed mod set as IGameUpdate. A check with no
/// requested mods is an explicit no-op rather than a network read, and an unknown instance refuses
/// with the stable update code.</summary>
public sealed class MinecraftUpdateTests
{
    [Fact]
    public async Task ContributionExposesUpdateAndReportsNoManagedMods()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var updates = game.Should().BeAssignableTo<IGameUpdate>().Subject;

        var check = await updates.CheckAsync(instanceId);

        check.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        check.InstanceId.Should().Be(instanceId);
        check.Available.Should().BeFalse();
        check.Summary.Should().Contain("No managed mods");
        check.Changes.Should().BeEmpty();

        var result = await updates.ApplyAsync(
            new GameUpdateApplyRequest(MinecraftPlugin.EcosystemId, instanceId, Confirmed: true));
        result.Updated.Should().BeFalse();
        result.Applied.Should().Be(0);
        result.Summary.Should().Contain("No managed mods");
    }

    [Fact]
    public async Task UnknownInstanceIsAStableUpdateRefusal()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var updates = game.Should().BeAssignableTo<IGameUpdate>().Subject;

        var failure = await FluentActions.Awaiting(() => updates.CheckAsync("missing"))
            .Should().ThrowAsync<UpdateException>();
        failure.Which.Code.Should().Be(UpdateErrorCodes.NoInstance);
    }
}
