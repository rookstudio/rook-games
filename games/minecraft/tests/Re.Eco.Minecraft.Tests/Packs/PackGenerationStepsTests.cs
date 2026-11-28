using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

/// <summary>What a resolved pack generation's downloads become as kernel steps: one governed fetch
/// per declared file, addressed under the instance root, a declared net read bounded by the exact
/// publisher size and paired with a write, promised by the digest the planner already validated. A
/// mirror outside every declared source is an ecosystem defect at plan time.</summary>
public sealed class PackGenerationStepsTests
{
    // Every durable target is realm-relative; the plan is what roots it at the instance, so the
    // address the realm resolves is the subject joined to the path the archive declared.
    private const string Subject = "eco:minecraft/instance/packed";

    [Fact]
    public void EachDownloadBecomesOneGovernedFetchKeyedByItsTarget()
    {
        var recipe = Recipe(
            Download("mods/a.jar", "https://cdn.modrinth.com/data/a.jar", 12),
            Download("mods/b.jar", "https://cdn.modrinth.com/data/b.jar", 34));

        var steps = PackGenerationSteps.Build(recipe, Subject);

        steps.Select(step => step.Step.Id.Value)
            .Should().Equal(
                $"{Subject}/mods/a.jar", $"{Subject}/mods/b.jar");
        steps.Should().OnlyContain(step =>
            step.Step.Body.SchemaId == "eco.minecraft/pack-fetch@1");
    }

    [Fact]
    public void AFetchDeclaresItsSourceBoundsItsBodyAndCarriesThePublisherPromise()
    {
        var recipe = Recipe(Download("mods/a.jar", "https://cdn.modrinth.com/data/a.jar", 4096));

        var step = PackGenerationSteps.Build(recipe, Subject).Single();

        var net = step.Step.Effects.Single(effect => effect.Kind == "net");
        net.Target.Should().Be("https://cdn.modrinth.com/data/a.jar");
        net.Write.Should().BeFalse();
        net.ExactBytes.Should().Be(4096);
        step.Step.Effects.Should().Contain(effect =>
            effect.Kind == "fs" && effect.Target == $"{Subject}/mods/a.jar" && effect.Write);
        step.Expected[$"{Subject}/mods/a.jar"].Should().Be("sha512:" + new string('a', 128));
    }

    [Fact]
    public void AMirrorFromAnUndeclaredHostReadsAsAnEcosystemDefectAtPlanTime()
    {
        var recipe = Recipe(Download("mods/evil.jar", "https://malware.invalid/evil.jar", 12));

        var build = () => PackGenerationSteps.Build(recipe, Subject);

        build.Should().Throw<InvalidOperationException>().WithMessage("*declared*");
    }

    [Fact]
    public void AnEmptyGenerationBuildsNoSteps() =>
        PackGenerationSteps.Build(
            new PackGenerationRecipe("gen", [], [], []), Subject).Should().BeEmpty();

    private static PackGenerationRecipe Recipe(params PlannedPackDownload[] downloads) =>
        new("gen", [new("net.minecraft", "1.20.1")], downloads, []);

    private static PlannedPackDownload Download(string target, string url, long size) => new(
        target,
        [new Uri(url)],
        "sha512:" + new string('a', 128),
        size);
}
