using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>ReLib owns Minecraft's launch schema and native planning; this module is the only
/// ecosystem boundary that may reference it. The kernel stays a generic archive/store/process
/// engine and receives projected trees, not ReLib types.</summary>
public sealed class AssemblyBoundaryTests
{
    [Fact]
    public void TheMinecraftAssemblyOwnsTheNativePlanningBoundary()
    {
        var referenced = typeof(MinecraftEngine).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        referenced.Should().Contain(name =>
            name.StartsWith("ReLib", StringComparison.Ordinal),
            "the ecosystem boundary is where ReLib's launch and native schema live");
        referenced.Should().NotContain("Re.Kernel",
            "the game module talks to the host through contracts, not the kernel implementation");
    }
}
