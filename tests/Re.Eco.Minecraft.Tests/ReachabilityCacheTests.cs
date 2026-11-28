using FluentAssertions;
using Re.Eco.Minecraft.Instances;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The durable reachability key is an accelerator only: an unchanged input set returns the
/// cached addresses without planning, and any changed descriptor forces a fresh plan.</summary>
public sealed class ReachabilityCacheTests
{
    [Fact]
    public async Task AnUnchangedInputSetUsesTheDurableReachabilityCache()
    {
        var fake = new Fake();
        var source = new FakeSource(fake.Component());
        await using var eco = await Ecosystem.StartAsync(source, fake.Transport());
        await eco.CreateInstanceAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var first = await eco.ReachableAsync();
        var readsAfterFirst = source.Reads;
        first.Should().NotBeEmpty();

        // Planning warms the metadata cache; the first post-plan key converges after that warm-up.
        await eco.ReachableAsync();
        var third = await eco.ReachableAsync();

        third.Should().BeEquivalentTo(first);
        source.Reads.Should().Be(readsAfterFirst,
            "the cache key covers the descriptor and metadata, so no plan is needed");
        eco.ReachabilitySweeps.Should().Be(2,
            "the cold metadata warm-up costs one extra plan; the next sweep is a cache hit");
    }

    [Fact]
    public async Task ANewInstanceInvalidatesTheReachabilityCache()
    {
        var fake = new Fake();
        var source = new FakeSource(fake.Component());
        await using var eco = await Ecosystem.StartAsync(source, fake.Transport());
        await eco.CreateInstanceAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));
        await eco.ReachableAsync();

        await eco.CreateInstanceAsync(new CreateMinecraftInstance("second", "Second", "1.20.1"));
        await eco.ReachableAsync();

        eco.ReachabilitySweeps.Should().Be(2,
            "a changed descriptor set must fall back to a full plan");
    }
}
