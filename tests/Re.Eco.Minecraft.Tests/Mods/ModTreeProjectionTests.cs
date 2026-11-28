using FluentAssertions;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Tests.Mods;

/// <summary>The mod generation projected into a ModLauncher instance's <c>mods/</c> directory: one
/// immutable artifact-tree the apply replaces atomically, so Forge and NeoForge scan exactly the
/// active set with no stale jars.</summary>
public sealed class ModTreeProjectionTests
{
    private const string Subject = "eco.minecraft/instance/forge";

    private static ModGenerationItem Item(string file, char digest) => new(
        $"mod-generations/abc/mods/{file}",
        new Uri("https://cdn.example/" + file),
        new Uri("https://mod.example/" + file),
        "sha256:" + new string(digest, 64),
        1234,
        "modrinth",
        "project",
        "file");

    [Fact]
    public void Projects_the_generation_into_the_instance_mods_directory()
    {
        var recipe = new ModGenerationRecipe(
            "abc", [Item("sodium.jar", 'a'), Item("jei.jar", 'b')]);

        var step = ModTreeProjection.Build(Subject, recipe);

        step.Should().NotBeNull();
        step!.Step.Body.SchemaId.Should().Be("re.artifact-tree/project@1");
        step.Step.Id.Value.Should().Be($"{Subject}/mods");

        // Exactly one fs write, to mods/, and one fs read per generation file it assembles from.
        step.Step.Effects.Should().ContainSingle(e => e.Write)
            .Which.Target.Should().Be($"{Subject}/mods");
        step.Step.Effects.Where(e => !e.Write).Select(e => e.Target).Should().BeEquivalentTo(
            $"{Subject}/mod-generations/abc/mods/sodium.jar",
            $"{Subject}/mod-generations/abc/mods/jei.jar");
        step.Expected.Should().ContainSingle().Which.Value
            .Should().StartWith("artifact-tree-projection-v1:");
    }

    [Fact]
    public void An_empty_generation_projects_nothing()
    {
        // An empty set is not a tree source, and there is nothing to materialise.
        ModTreeProjection.Build(Subject, new ModGenerationRecipe("empty", [])).Should().BeNull();
    }
}
