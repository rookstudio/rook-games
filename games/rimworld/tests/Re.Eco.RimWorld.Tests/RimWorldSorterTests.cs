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
    public void ASoftDanglingLoadReferenceIsAWarningAndDoesNotBlock()
    {
        var result = RimWorldSorter.Sort(
            [TestTree.Mod("a.mod", loadAfter: ["inactive.mod"])],
            "1.6");

        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.MissingReference
            && diagnostic.Severity == "warning"
            && diagnostic.PackageId == "a.mod"
            && diagnostic.Message.Contains("inactive.mod"));
        result.MissingReferences.Should().BeEmpty();
        result.HasBlockingIssues.Should().BeFalse();
        result.Order.Should().Equal("a.mod");
    }

    [Fact]
    public void AForcedDanglingLoadReferenceBlocksWithTheNeutralMissingReferenceCode()
    {
        var result = RimWorldSorter.Sort(
            [TestTree.Mod("a.mod", forceLoadBefore: ["inactive.mod"])],
            "1.6");

        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.MissingReference
            && diagnostic.Severity == "error"
            && diagnostic.PackageId == "a.mod"
            && diagnostic.Message.Contains("forceLoadBefore"));
        result.MissingReferences.Should().ContainSingle()
            .Which.Should().Contain("inactive.mod");
        result.HasBlockingIssues.Should().BeTrue();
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
    public void AnAlternativePackageIdSatisfiesADependency()
    {
        var dependency = new RimWorldDependency("dep.primary", "Primary", null, ["dep.alternative"]);
        var dependent = TestTree.Mod("b.dependent") with
        {
            Dependencies = ["dep.primary"],
            DependencyDetails = [dependency],
        };

        var result = RimWorldSorter.Sort(
            [dependent, TestTree.Mod("a.other"), TestTree.Mod("dep.alternative")],
            "1.7");

        result.MissingDependencies.Should().BeEmpty();
        result.Order.Should().Equal("a.other", "dep.alternative", "b.dependent");
    }

    [Fact]
    public void CommunityRulesAddEdgesTiersAndIncompatibilities()
    {
        var rules = RimWorldRules.Parse("""
            {
              "rules": {
                "b.dependent": { "loadAfter": { "a.base": { "name": "Base" } } },
                "z.bottom": { "loadBottom": { "value": true } },
                "y.top": { "loadTop": { "value": true } },
                "c.enemy": { "incompatibleWith": { "d.enemy": {} } },
                "f.framework": { "isFramework": true }
              }
            }
            """);

        var result = RimWorldSorter.Sort(
            [
                TestTree.Mod("z.bottom"),
                TestTree.Mod("b.dependent"),
                TestTree.Mod("a.base"),
                TestTree.Mod("y.top"),
                TestTree.Mod("c.enemy"),
                TestTree.Mod("d.enemy"),
                TestTree.Mod("f.framework"),
            ],
            "1.7",
            rules: rules);

        result.Order.Should().Equal(
            "y.top", "a.base", "b.dependent", "c.enemy", "d.enemy", "f.framework", "z.bottom");
        result.RulesApplied.Should().Be(5);
        result.IncompatiblePairs.Should().ContainSingle()
            .Which.Should().Contain("c.enemy").And.Contain("d.enemy");
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.UnusedFramework
            && diagnostic.PackageId == "f.framework");
    }

    [Fact]
    public void ReportsATopRuleThatAHardDependencyCouldNotHonor()
    {
        var rules = RimWorldRules.Parse("""
            { "rules": { "a.top": { "loadTop": { "value": true } } } }
            """);
        var result = RimWorldSorter.Sort(
            [
                TestTree.Mod("a.top", dependencies: ["z.base"]),
                TestTree.Mod("z.base"),
            ],
            "1.7",
            rules: rules);

        result.Order.Should().Equal("z.base", "a.top");
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.RuleConflict
            && diagnostic.PackageId == "a.top");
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
