using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Mods;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The same game contribution exposes save roots and a content profile through the
/// capability interfaces; the platform does not need a second registration or a second identity.</summary>
public sealed class MinecraftCapabilityTests
{
    [Fact]
    public async Task GameContributionExposesSaveRootsAndContentProfile()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);

        var saves = game.Should().BeAssignableTo<ISaveGame>().Subject;
        var set = await saves.GetAsync(instanceId);
        set.Should().NotBeNull();
        set!.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        set.InstanceId.Should().Be(instanceId);
        set.GameVersion.Should().Be("1.20.1");
        set.Roots.Should().HaveCount(4);
        set.Roots.Should().OnlyContain(root => Path.IsPathFullyQualified(root.Path));
        set.Roots.Select(root => root.Id).Should().OnlyHaveUniqueItems();
        (await saves.GetAsync("missing")).Should().BeNull();

        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = new ResolvedModLock(
                    1,
                    [new ModPin(Artifact())],
                    new ModGenerationRecipe("generation", [])),
            });

        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var profiles = await content.ListProfilesAsync();
        var profile = profiles.Should().ContainSingle().Subject;
        profile.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        profile.InstanceId.Should().Be(instanceId);
        profile.Policy.Pack.Should().Be(ContentVersionPolicies.Exact);
        profile.Entries.Should().ContainSingle(entry =>
            entry.Id == "modrinth:sodium"
            && entry.Version == "0.5.0"
            && entry.Kind == ContentKinds.Mod
            && entry.Enabled);
        profile.Sources.Should().NotBeEmpty();

        var current = await content.ResolveAsync(new ContentPlanRequest(instanceId, []));
        current.CanApply.Should().BeTrue();
        current.Packages.Should().ContainSingle(package =>
            package.Id == "modrinth:sodium" && package.Version == "0.5.0");

        var exactWithoutVersion = await content.ResolveAsync(
            new ContentPlanRequest(
                instanceId,
                [new ContentSelection("modrinth:sodium")],
                ContentVersionPolicies.Exact));
        exactWithoutVersion.CanApply.Should().BeFalse();
        exactWithoutVersion.Conflicts.Should().ContainSingle(conflict =>
            conflict.Kind == "missing-version");

        var missing = await content.ResolveAsync(new ContentPlanRequest("missing", []));
        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Should().ContainSingle(conflict => conflict.Kind == "instance");

        var noInstanceContext = await content.SearchAsync(new ContentQuery(null, "sodium"));
        noInstanceContext.Should().BeEmpty();
    }

    private static ModArtifact Artifact() => new(
        "modrinth",
        "sodium",
        "file-1",
        "0.5.0",
        new Uri("https://example.invalid/sodium.jar"),
        new Uri("https://example.invalid/project/sodium"),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = new string('a', 64),
        },
        ExactSize: 123,
        FileName: "sodium.jar",
        Compatibility: new ModCompatibility(["1.20.1"], ["fabric"]),
        Dependencies: [],
        Rank: 0,
        DependencyClosureKnown: true);
}
