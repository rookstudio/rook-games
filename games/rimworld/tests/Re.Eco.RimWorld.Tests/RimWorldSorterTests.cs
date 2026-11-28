using FluentAssertions;

namespace Re.Eco.RimWorld.Tests;

/// <summary>The sorter is game-specific: it pins official content plus Harmony and Prepatcher, and
/// turns RimWorld's four ordering lists into a deterministic topological order.</summary>
public sealed class RimWorldSorterTests
{
    [Fact]
    public void PinsOfficialContentThenLoaderModsThenDependencies()
    {
        var mods = new[]
        {
            TestTree.Mod("z.local"),
            TestTree.Mod("c.dependent", dependencies: ["b.middle"]),
            TestTree.Mod("b.middle", loadAfter: ["a.base"]),
            TestTree.Mod("a.base"),
            TestTree.Mod("brrainz.harmony"),
            TestTree.Mod("ludeon.rimworld.royalty", RimWorldModSource.Official),
            TestTree.Mod("ludeon.rimworld", RimWorldModSource.Official),
        };

        var result = RimWorldSorter.Sort(mods, "1.6");

        result.Order.Should().Equal(
            "ludeon.rimworld",
            "ludeon.rimworld.royalty",
            "brrainz.harmony",
            "a.base",
            "b.middle",
            "c.dependent",
            "z.local");
        result.CycleMembers.Should().BeEmpty();
        result.MissingDependencies.Should().BeEmpty();
    }

    [Fact]
    public void PrepatcherIsPinnedAfterHarmonyAndBeforeOrdinaryMods()
    {
        var result = RimWorldSorter.Sort(
            [
                TestTree.Mod("a.ordinary"),
                TestTree.Mod("zetrith.prepatcher"),
                TestTree.Mod("brrainz.harmony"),
            ],
            "1.6");

        result.Order.Should().Equal(
            "brrainz.harmony", "zetrith.prepatcher", "a.ordinary");
    }

    [Fact]
    public void ReportsMissingDependenciesWithoutDroppingTheMod()
    {
        var result = RimWorldSorter.Sort(
            [TestTree.Mod("a.mod", dependencies: ["missing.dep"])],
            "1.6");

        result.MissingDependencies.Should().Equal("missing.dep");
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.MissingDependency
            && diagnostic.PackageId == "a.mod");
        result.HasBlockingIssues.Should().BeTrue();
        result.Order.Should().Equal("a.mod");
    }

    [Fact]
    public void ReturnsCycleMembersAndStillProducesAForcedOrder()
    {
        var result = RimWorldSorter.Sort(
            [
                TestTree.Mod("a.one", loadBefore: ["b.two"]),
                TestTree.Mod("b.two", loadBefore: ["a.one"]),
            ],
            "1.6");

        result.CycleMembers.Should().BeEquivalentTo("a.one", "b.two");
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.Cycle);
        result.Order.Should().BeEquivalentTo("a.one", "b.two");
        result.HasBlockingIssues.Should().BeTrue();
    }

    [Fact]
    public void ReportsUnsupportedGameVersionsAndIncompatiblePairs()
    {
        var result = RimWorldSorter.Sort(
            [
                TestTree.Mod("a.old", supported: ["1.5"], incompatible: ["b.enemy"]),
                TestTree.Mod("b.enemy", incompatible: ["a.old"]),
            ],
            "1.6");

        result.UnsupportedVersions.Should().Equal("a.old");
        result.IncompatiblePairs.Should().ContainSingle();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.UnsupportedVersion);
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.Incompatible);
    }

    [Fact]
    public void TieBreaksAlphabeticallySoRepeatedRunsAreStable()
    {
        var mods = new[]
        {
            TestTree.Mod("c.third"),
            TestTree.Mod("a.first"),
            TestTree.Mod("b.second"),
        };

        var first = RimWorldSorter.Sort(mods, "1.6");
        var second = RimWorldSorter.Sort(mods.Reverse().ToArray(), "1.6");

        first.Order.Should().Equal("a.first", "b.second", "c.third");
        second.Order.Should().Equal(first.Order);
    }
}
