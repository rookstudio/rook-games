using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>The module's neutral content-sort provider must return the same deterministic order
/// the game's own sorter computes, including tiers, forced edges, soft references, alternatives,
/// incompatibilities and cycles.</summary>
public sealed class RimWorldSortProviderTests
{
    [Fact]
    public async Task ProviderMatchesTheSorterAcrossPinsTiersDependenciesAndReferences()
    {
        using var fixture = new RimWorldFixture();
        CreateOfficial(fixture, "Royalty", "ludeon.rimworld.royalty");
        fixture.CreateMod("Harmony", "brrainz.harmony", name: "Harmony");
        fixture.CreateMod("Prepatcher", "zetrith.prepatcher", name: "Prepatcher");
        fixture.CreateMod("Base", "a.base", name: "Base");
        fixture.CreateMod(
            "Middle",
            "b.middle",
            name: "Middle",
            loadAfter: ["a.base"]);
        fixture.CreateMod(
            "Dependent",
            "c.dependent",
            name: "Dependent",
            dependencies: ["b.middle"]);
        fixture.CreateRawMod(
            "AltUser",
            About(
                "alt.user",
                "Alternative User",
                extra: """
                    <modDependencies>
                      <li>
                        <packageId>dep.primary</packageId>
                        <displayName>Primary</displayName>
                        <alternativePackageIds>
                          <li>dep.alternative</li>
                        </alternativePackageIds>
                      </li>
                    </modDependencies>
                    """));
        fixture.CreateMod("Alternative", "dep.alternative", name: "Alternative");
        fixture.CreateMod(
            "Forced",
            "d.forced",
            name: "Forced",
            forceLoadAfter: ["a.base"]);
        fixture.CreateMod(
            "Soft",
            "e.soft",
            name: "Soft",
            loadAfter: ["ghost.mod"]);
        fixture.CreateMod("EnemyA", "f.enemy", name: "Enemy A", incompatible: ["g.enemy"]);
        fixture.CreateMod("EnemyB", "g.enemy", name: "Enemy B", incompatible: ["f.enemy"]);
        fixture.CreateMod(
            "Missing",
            "h.missing",
            name: "Missing",
            dependencies: ["missing.dep"]);
        fixture.CreateMod(
            "DanglingForced",
            "i.dangling",
            name: "Dangling",
            forceLoadBefore: ["ghost.forced"]);
        var rules = Path.Combine(fixture.Paths.Data, "rimworld", "rules");
        Directory.CreateDirectory(rules);
        File.WriteAllText(
            Path.Combine(rules, "communityRules.json"),
            """
            {
              "rules": {
                "z.bottom": { "loadBottom": { "value": true } },
                "y.top": { "loadTop": { "value": true } },
                "d.forced": { "loadAfter": { "a.base": {} } },
                "f.enemy": { "incompatibleWith": { "g.enemy": {} } },
                "k.framework": { "isFramework": true }
              }
            }
            """);
        fixture.CreateMod("Bottom", "z.bottom", name: "Bottom");
        fixture.CreateMod("Top", "y.top", name: "Top");
        fixture.CreateMod("Framework", "k.framework", name: "Framework");
        fixture.WriteConfig(
        [
            "ludeon.rimworld",
            "ludeon.rimworld.royalty",
            "brrainz.harmony",
            "zetrith.prepatcher",
            "a.base",
            "b.middle",
            "c.dependent",
            "alt.user",
            "dep.alternative",
            "d.forced",
            "e.soft",
            "f.enemy",
            "g.enemy",
            "h.missing",
            "i.dangling",
            "z.bottom",
            "y.top",
            "k.framework",
        ]);
        var workspace = Workspace(fixture);
        var provider = new RimWorldSortProvider(workspace);

        var plan = await provider.PlanAsync(
            new ContentSortProviderRequest(ContentInstanceIds.Single, []));
        var sort = workspace.SortPreview().Sort;

        plan.InstanceId.Should().Be(ContentInstanceIds.Single);
        plan.Order.Should().Equal(sort.Order);
        var order = plan.Order.ToList();
        order.IndexOf("ludeon.rimworld").Should().BeLessThan(order.IndexOf("ludeon.rimworld.royalty"));
        order.IndexOf("ludeon.rimworld.royalty").Should().BeLessThan(order.IndexOf("brrainz.harmony"));
        order.IndexOf("brrainz.harmony").Should().BeLessThan(order.IndexOf("zetrith.prepatcher"));
        order.IndexOf("y.top").Should().BeLessThan(order.IndexOf("a.base"));
        order.IndexOf("a.base").Should().BeLessThan(order.IndexOf("b.middle"));
        order.IndexOf("b.middle").Should().BeLessThan(order.IndexOf("c.dependent"));
        order.IndexOf("dep.alternative").Should().BeLessThan(order.IndexOf("alt.user"));
        order.IndexOf("d.forced").Should().BeGreaterThan(order.IndexOf("a.base"));
        order.IndexOf("z.bottom").Should().Be(plan.Order.Count - 1);

        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingMaster
            && conflict.EntryIds.Contains("h.missing"));
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingReference
            && conflict.EntryIds.Contains("i.dangling"));
        plan.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.Incompatible
            && conflict.EntryIds.Contains("f.enemy")
            && conflict.EntryIds.Contains("g.enemy"));
        plan.Warnings.Should().Contain(warning => warning.Contains("ghost.mod"));
        plan.Warnings.Should().NotContain(warning => warning.Contains("ghost.forced"));
    }

    [Fact]
    public async Task ProviderMatchesTheSorterOnCyclesAndTies()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("One", "a.one", name: "One", loadBefore: ["b.two"]);
        fixture.CreateMod("Two", "b.two", name: "Two", loadBefore: ["a.one"]);
        fixture.CreateMod("Third", "c.third", name: "Third");
        fixture.CreateMod("First", "d.first", name: "First");
        fixture.CreateMod("Second", "e.second", name: "Second");
        fixture.WriteConfig(["b.two", "a.one", "d.first", "c.third", "e.second"]);
        var workspace = Workspace(fixture);
        var provider = new RimWorldSortProvider(workspace);

        var plan = await provider.PlanAsync(
            new ContentSortProviderRequest(ContentInstanceIds.Single, []));
        var sort = workspace.SortPreview().Sort;

        plan.Order.Should().Equal(sort.Order);
        plan.Conflicts.Should().ContainSingle(conflict =>
            conflict.Kind == ContentSortConflictKinds.Cycle);
        sort.CycleMembers.Should().BeEquivalentTo("a.one", "b.two");
        sort.Order.Should().Equal("c.third", "d.first", "e.second", "a.one", "b.two");
    }

    [Fact]
    public async Task ProviderRefusesUnknownOrMissingInstanceIds()
    {
        using var fixture = new RimWorldFixture();
        var provider = new RimWorldSortProvider(Workspace(fixture));

        var unknown = () => provider.PlanAsync(
            new ContentSortProviderRequest("other", []));
        (await unknown.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.NoInstance);

        var missing = () => provider.PlanAsync(
            new ContentSortProviderRequest(string.Empty, []));
        (await missing.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.NoInstance);
    }

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture) => new(
        fixture.Paths.Data,
        environmentGameDir: fixture.Game,
        environmentConfigDir: fixture.GameConfig,
        isGameRunning: () => false,
        platform: RimWorldPlatform.Linux,
        home: Path.Combine(fixture.Root, "home"));

    private static void CreateOfficial(RimWorldFixture fixture, string folder, string packageId)
    {
        var root = Path.Combine(fixture.Game, "Data", folder, "About");
        Directory.CreateDirectory(root);
        File.WriteAllText(
            Path.Combine(root, "About.xml"),
            About(packageId, folder));
    }

    private static string About(
        string packageId,
        string name,
        string? extra = null) =>
        "<ModMetaData>"
        + $"<name>{name}</name><author>Test Author</author>"
        + $"<packageId>{packageId}</packageId><modVersion>1.0</modVersion>"
        + (extra ?? string.Empty)
        + "</ModMetaData>";
}
