using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Tests.Instances;

/// <summary>The presentable verb reports the same launch knobs the configure command writes, with
/// their current values, and refuses a subject that is not a live instance.</summary>
public sealed class MinecraftSettingsTests
{
    [Fact]
    public async Task DescribesTheLaunchKnobsAndMarksMetadataReadOnly()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        await eco.CreateInstanceAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var fields = await eco.Settings.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "main"), CancellationToken.None);

        fields.Select(field => field.Name).Should().Equal(
        [
            "group", "notes", "gameVersion", "loader", "minMemoryMiB", "maxMemoryMiB", "width", "height",
            "fullscreen", "server", "port", "quickPlayWorld", "jvmArgs", "environment", "preLaunch", "postExit",
            "javaMode", "javaTarget", "modRevision",
        ]);
        fields.Single(field => field.Name == "gameVersion").Default.Should().Be("1.20.1");
        fields.Single(field => field.Name == "gameVersion").ReadOnly.Should().BeTrue();
        fields.Single(field => field.Name == "maxMemoryMiB").Default.Should().Be("4096");
        fields.Single(field => field.Name == "maxMemoryMiB").ReadOnly.Should().BeFalse();
        fields.Single(field => field.Name == "javaMode").Choices.Should()
            .Equal("automatic", "managed", "explicit");
        fields.Single(field => field.Name == "server").Default.Should().BeNull();
        fields.Single(field => field.Name == "quickPlayWorld").Default.Should().BeNull();
    }

    [Fact]
    public async Task AnUnknownInstanceIsRefusedRatherThanDescribedEmpty()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var describe = () => eco.Settings.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "missing"), CancellationToken.None);

        await describe.Should().ThrowAsync<MinecraftInstanceNotFoundException>();
    }
}
