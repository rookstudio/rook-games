using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class PackStateMigrationTests
{
    [Fact]
    public void MigratesLegacyActiveAndPendingRecipesIntoRetainedGenerations()
    {
        var active = new PackGenerationRecipe("gen-active", [], [], []);
        var pending = new PackGenerationRecipe("gen-pending", [], [], []);
        var legacy = new JsonObject
        {
            ["Revision"] = 7,
            ["ActiveGeneration"] = "gen-active",
            ["Provenance"] = new JsonObject
            {
                ["Format"] = "mrpack",
                ["ProjectId"] = "cool-pack",
                ["Version"] = "1.0.0",
                ["Digest"] = "sha256:abc",
                ["Name"] = "Cool Pack",
            },
            ["Active"] = JsonSerializer.SerializeToNode(active)!.AsObject(),
            ["Pending"] = JsonSerializer.SerializeToNode(pending)!.AsObject(),
        };

        var migrated = PackDesiredStateMigration.Migrate(legacy);
        migrated.Should().NotBeNull();
        var state = JsonSerializer.Deserialize<MinecraftPackDesiredState>(
            migrated!.ToJsonString())!;

        state.Revision.Should().Be(7);
        state.ActiveGeneration.Should().Be("gen-active");
        state.PendingGeneration.Should().Be("gen-pending");
        state.PreviousGeneration.Should().BeNull();
        state.Generations.Select(entry => entry.Generation)
            .Should().Equal("gen-active", "gen-pending");
        state.ActiveEntry.Should().NotBeNull();
        state.ActiveEntry!.Provenance.ProjectId.Should().Be("cool-pack");
        state.PendingEntry.Should().NotBeNull();
        state.PendingEntry!.Provenance.Version.Should().Be("1.0.0");
        state.Generations.Should().OnlyContain(entry => !entry.Pinned);
    }

    [Fact]
    public void MigratesLegacyPendingOnlyStateWithoutInventingAnActiveGeneration()
    {
        var pending = new PackGenerationRecipe("gen-pending", [], [], []);
        var legacy = new JsonObject
        {
            ["Revision"] = 1,
            ["ActiveGeneration"] = null,
            ["Provenance"] = new JsonObject
            {
                ["Format"] = "mrpack",
                ["ProjectId"] = "pack",
                ["Version"] = "1.0.0",
                ["Digest"] = "sha256:def",
            },
            ["Pending"] = JsonSerializer.SerializeToNode(pending)!.AsObject(),
            ["Active"] = null,
        };

        var state = JsonSerializer.Deserialize<MinecraftPackDesiredState>(
            PackDesiredStateMigration.Migrate(legacy)!.ToJsonString())!;

        state.Revision.Should().Be(1);
        state.ActiveGeneration.Should().BeNull();
        state.PreviousGeneration.Should().BeNull();
        state.PendingGeneration.Should().Be("gen-pending");
        state.ActiveEntry.Should().BeNull();
        state.Generations.Should().ContainSingle()
            .Which.Generation.Should().Be("gen-pending");
    }
}
