using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>Invariant 8b for an ecosystem that is not a sample: contributed code describes and
/// never draws, so a feature cannot come to exist in one surface and nowhere else. The check is a
/// reference list rather than a review, because that is the only form of it that survives the next
/// person in a hurry.</summary>
public sealed class SurfaceAgnosticTests
{
    /// <summary>Assemblies only a surface may reference.</summary>
    private static readonly string[] SurfaceAssemblies =
    [
        "Re.Cli.UiKit",
        "Re.Cli",
        "Re.Cli.App",
        "Spectre.Console",
        "Re.Host",
    ];

    private static IReadOnlyList<string> References => typeof(MinecraftPlugin).Assembly
        .GetReferencedAssemblies()
        .Select(a => a.Name)
        .Where(name => name is not null)
        .Select(name => name!)
        .ToList();

    [Fact]
    public void Inv08b_TheEcosystemReferencesNoSurfaceAssembly()
    {
        var offenders = References
            .Where(name => SurfaceAssemblies.Contains(name, StringComparer.Ordinal))
            .ToArray();

        offenders.Should().BeEmpty(
            "an ecosystem tied to one surface is a feature that exists in one surface, and this "
            + $"one reaches {string.Join(", ", offenders)}");
    }

    [Fact]
    public void TheEcosystemReachesNoKernelAndNoHost()
    {
        // An ecosystem that could reach the kernel would not need a capability, and one that could
        // reach the host would be scheduling itself. It gets the contracts and the vocabulary.
        References.Should().NotContain("Re.Kernel").And.NotContain("Re.Host");
        References.Should().Contain("Re.Abi")
            .And.Contain("Re.Kernel.Contracts")
            .And.Contain("Re.Vocab.Core");
    }

    [Fact]
    public void TheMetadataEngineIsThisOnePluginsBusiness()
    {
        // ReLib reads Minecraft's own manifests, and it is referenced here and nowhere else in the
        // tree: a platform that knew Minecraft's metadata format would have stopped being one.
        References.Should().Contain("ReLib");
    }

    [Fact]
    public void ThePluginIsTheOnlyThingThisEcosystemOffersThePlatform()
    {
        var published = typeof(MinecraftPlugin).Assembly.GetExportedTypes();

        // The planner, the layout and the metadata source are all behind it. What is public is what
        // the platform is entitled to, and everything else stays free to change.
        published.Should().ContainSingle().Which.Should().Be(typeof(MinecraftPlugin));
    }
}
