using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Tests.Snapshots;

/// <summary>The snapshot verb reports exactly the subtrees the product snapshot path captures,
/// and names what it leaves out rather than implying a whole instance is restorable.</summary>
public sealed class MinecraftSnapshotPlanTests
{
    [Fact]
    public async Task DescribesTheSealedUserDataSubtreesAndTheirExclusions()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        await eco.CreateInstanceAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var plan = await eco.Snapshots.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "main"), CancellationToken.None);

        plan.Targets.Should().BeEquivalentTo(new[]
        {
            "eco.minecraft/instance/main/saves",
            "eco.minecraft/instance/main/config",
            "eco.minecraft/instance/main/screenshots",
            "eco.minecraft/instance/main/resourcepacks",
        });
        plan.Promises.ByteRollback.Should().BeTrue(
            "every captured byte is admitted into the content store and restored exactly");
        plan.Promises.Caveat.Should().BeNull();
        plan.Excluded.Select(exclusion => exclusion.Target).Should().BeEquivalentTo(new[]
        {
            "eco.minecraft/instance/main/mods",
            "eco.minecraft/instance/main/shaderpacks",
            "eco.minecraft/instance/main/logs",
            "eco.minecraft/instance/main/crash-reports",
        });
        plan.Excluded.Should().OnlyContain(exclusion => !string.IsNullOrWhiteSpace(exclusion.Reason));
    }

    [Fact]
    public async Task AnUnknownInstanceIsRefusedRatherThanDescribedEmpty()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var describe = () => eco.Snapshots.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "missing"), CancellationToken.None);

        await describe.Should().ThrowAsync<MinecraftInstanceNotFoundException>();
    }
}
