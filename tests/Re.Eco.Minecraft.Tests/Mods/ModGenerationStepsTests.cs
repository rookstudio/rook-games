using FluentAssertions;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Tests.Mods;

/// <summary>What a resolved mod generation becomes as kernel steps: one governed fetch per item,
/// each a declared net read paired with a write to the content-addressed generation target, bounded
/// by the exact size and promised by the publisher digest the resolver already validated. A step an
/// interrupted install could not resume with a byte-identical id would defeat the whole point, so
/// the id, the promise, and the declared source are pinned here.</summary>
public sealed class ModGenerationStepsTests
{
    private const string Subject = "eco:minecraft/instance/main";

    [Fact]
    public void EachRecipeItemBecomesOneGovernedFetchKeyedByItsTarget()
    {
        var recipe = new ModGenerationRecipe("gen", [Item("sodium"), Item("lithium")]);

        var steps = ModGenerationSteps.Build(recipe, Subject);

        steps.Select(step => step.Step.Id.Value).Should().Equal(
            $"{Subject}/mod-generations/gen/mods/sodium.jar",
            $"{Subject}/mod-generations/gen/mods/lithium.jar");
        steps.Should().OnlyContain(step => step.Step.Body.SchemaId == "eco.minecraft/mod-fetch@1");
    }

    [Fact]
    public void AFetchDeclaresItsSourceBoundsItsBodyAndCarriesThePublisherPromise()
    {
        var recipe = new ModGenerationRecipe("gen", [Item("sodium", size: 4096)]);

        var step = ModGenerationSteps.Build(recipe, Subject).Single();

        var net = step.Step.Effects.Single(effect => effect.Kind == "net");
        net.Target.Should().Be("https://cdn.modrinth.com/sodium.jar");
        net.Write.Should().BeFalse();
        net.ExactBytes.Should().Be(4096);
        step.Step.Effects.Should().Contain(effect =>
            effect.Kind == "fs"
                && effect.Target == $"{Subject}/mod-generations/gen/mods/sodium.jar"
                && effect.Write);
        step.Expected[$"{Subject}/mod-generations/gen/mods/sodium.jar"]
            .Should().Be("sha512:" + new string('a', 128));
    }

    [Fact]
    public void AResolvedArtifactFromAnUndeclaredHostReadsAsAnEcosystemDefectAtPlanTime()
    {
        var recipe = new ModGenerationRecipe("gen",
            [Item("evil", downloadUrl: new Uri("https://malware.invalid/evil.jar"))]);

        var build = () => ModGenerationSteps.Build(recipe, Subject);

        build.Should().Throw<InvalidOperationException>().WithMessage("*declared*");
    }

    [Fact]
    public void AnEmptyGenerationBuildsNoSteps() =>
        ModGenerationSteps.Build(new ModGenerationRecipe("gen", []), Subject).Should().BeEmpty();

    private static ModGenerationItem Item(
        string project,
        long size = 12,
        Uri? downloadUrl = null) => new(
            $"mod-generations/gen/mods/{project}.jar",
            downloadUrl ?? new Uri($"https://cdn.modrinth.com/{project}.jar"),
            new Uri($"https://api.modrinth.com/v2/version/{project}"),
            "sha512:" + new string('a', 128),
            size,
            "modrinth",
            project,
            $"{project}-file");
}
