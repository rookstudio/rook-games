using FluentAssertions;
using Re.Eco.Minecraft.Packs;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class PackOverrideStoreStepsTests
{
    [Fact]
    public void TheStoreStepOwnsOnlyTargetsWithoutAnotherWriter()
    {
        var recipe = new PackGenerationRecipe(
            "g1",
            [],
            [],
            [
                Override("defaultconfigs/example.cfg"),
                Override("mods/example.jar"),
                Override("shaderpacks/example.zip"),
                Override("options.txt"),
            ]);

        var steps = PackOverrideStoreSteps.Build(recipe, "/world/eco.minecraft/instance/main");

        steps.Should().ContainSingle();
        steps[0].Step.Effects.Should().Contain(effect =>
            effect.Target.EndsWith("defaultconfigs/example.cfg", StringComparison.Ordinal));
    }

    private static PlannedPackOverride Override(string target) =>
        new(target, target, "sha256:" + new string('a', 64), 3,
            PackOverrideCustody.PublisherOwned, ReplaceExisting: false);
}
