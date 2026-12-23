using Re.Module.SS14;
using Re.Module.Testing;

namespace Re.Module.SS14.Tests;

/// <summary>Every payload the SS14 module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await SS14ModuleFixture.StartAsync();
        ModulePayloadConformance.AssertGenerated(
            typeof(SS14Module).Assembly,
            inheritAttributes: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(Re.Product.LauncherServerBrowserList),
            "SS14's server browser runtime payload is registered by its own context");
        ModulePayloadConformance.AssertGenerated(
            typeof(Re.Product.LauncherServerJoin),
            "SS14's server-join runtime payload is registered by its own context");
    }
}
