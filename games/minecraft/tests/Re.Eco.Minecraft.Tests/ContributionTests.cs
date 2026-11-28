using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions.Components;

namespace Re.Eco.Minecraft.Tests;

/// <summary>What this ecosystem says to the platform, and whether the platform accepts it at the
/// tier the composition root actually registers it at. A contribution to a point nobody declared is
/// silently unknown and one below a point's trust floor is silently denied, so an ecosystem can be
/// entirely correct and entirely absent at the same time - which is exactly what these tests are
/// for.</summary>
public sealed class ContributionTests
{
    [Fact]
    public async Task EveryContributionIsHonoredAtTheTierTheCompositionRootRegistersItAt()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        // Empty diagnostics is the assertion: Signed is what PlatformTrust.Clamp gives an
        // ecosystem, and a policy this side of the platform drifted above it would show up here as
        // a denial rather than as a missing verb somebody notices in a release.
        eco.Host.Diagnostics(MinecraftPlugin.Id).Should().BeEmpty();
        eco.Host.State(MinecraftPlugin.Id).Should().Be(PluginState.Active);
        eco.Host.Failed.Should().BeNull();
    }

    [Fact]
    public async Task TheKindItDeclaresClaimsTheVerbItImplements()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var kinds = eco.Host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions;

        var kind = kinds.Should().ContainSingle().Which.Value;
        kind.Kind.Should().Be(MinecraftPlugin.Kind);
        kind.DisplayName.Should().NotBeEmpty("a person reads this, not the kind string");

        // Claiming the aspect and exporting the implementation are two halves of one statement: a
        // kind that claimed a verb it cannot serve would be routed to and then fail.
        kind.Aspects.Should().Contain(
            new[]
            {
                Aspects.Reconcilable,
                Aspects.Launchable,
                Aspects.Snapshotable,
                Aspects.Presentable,
            });
        eco.Planner.Should().BeAssignableTo<IReconcilable>();
        eco.Launch.Should().BeAssignableTo<ILaunchable>();
        eco.Snapshots.Should().BeAssignableTo<ISnapshotable>();
        eco.Settings.Should().BeAssignableTo<IPresentable>();
    }

    [Fact]
    public async Task EverySourceItWillReachIsDeclaredBeforeItReachesOne()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var declared = eco.Host
            .ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions
            .Select(c => c.Value)
            .ToList();

        // Declared up front, in full: a person is shown these prefixes and consents to them, and
        // the broker then grants exactly them. A host added later without a declaration is refused.
        declared.Should().BeEquivalentTo(Layout.Sources);
        declared.Should().OnlyContain(s => s.Kind == "net");
    }

    [Fact]
    public async Task EveryContributionComesFromThisEcosystemAndNotFromTheFixture()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var sources = eco.Host
            .ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions;

        sources.Should().OnlyContain(c => c.Source == MinecraftPlugin.Id);
    }

    [Fact]
    public async Task AnEcosystemBelowThePointsTrustFloorIsDeniedRatherThanTrusted()
    {
        var host = await TestHost.CreateBuilder()
            .AddPlugin(VocabularyPlugin.Id, new VocabularyPlugin(), TrustLevel.Trusted)
            .AddPlugin(
                MinecraftPlugin.Id,
                new MinecraftPlugin(
                    new HttpClient(new CannedHttp()), new FakeSource((MetaComponent?)null), Cache()),
                TrustLevel.Unsigned)
            .BuildAsync();

        var verdicts = host.Diagnostics(MinecraftPlugin.Id);

        // Denied, and still active: the trust floor decides whether a declaration is heard, not
        // whether a plugin loads. An ecosystem that crashed on being refused would take the process
        // down over a decision that was made about it, correctly.
        verdicts.Should().HaveCount(23);
        verdicts.Should().OnlyContain(v => v.Verdict == ContributionVerdict.DeniedByTrust);
        host.State(MinecraftPlugin.Id).Should().Be(PluginState.Active);

        // And nothing it said is in the vocabulary, which is the point of the floor.
        host.ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions.Should().BeEmpty();
        host.ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEcosystemWhoseVocabularyNobodyDeclaredIsUnknownRatherThanSilent()
    {
        // No vocabulary plugin at all, which is what a host that never installed one looks like.
        var host = await TestHost.CreateBuilder()
            .AddPlugin(
                MinecraftPlugin.Id,
                new MinecraftPlugin(
                    new HttpClient(new CannedHttp()), new FakeSource((MetaComponent?)null), Cache()),
                TrustLevel.Signed)
            .BuildAsync();

        var verdicts = host.Diagnostics(MinecraftPlugin.Id);

        // UnknownToHost is reported and not fatal, which is the platform being able to run without
        // a vocabulary - and the reason the honored-at-Signed test above has to exist at all.
        verdicts.Should().OnlyContain(v => v.Verdict == ContributionVerdict.UnknownToHost);
        host.State(MinecraftPlugin.Id).Should().Be(PluginState.Active);
    }

    /// <summary>A metadata cache nothing in these two tests ever writes to.</summary>
    private static string Cache() =>
        Path.Combine(Path.GetTempPath(), "re.eco.minecraft.tests", Guid.NewGuid().ToString("n"));
}
