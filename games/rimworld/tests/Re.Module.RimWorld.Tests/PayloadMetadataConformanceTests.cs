using Re.Module.RimWorld;
using Re.Module.Testing;

namespace Re.Module.RimWorld.Tests;

/// <summary>Every payload the RimWorld module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        using var fixture = new RimWorldFixture();
        await using var host = await fixture.StartAsync();
        ModulePayloadConformance.AssertGenerated(
            typeof(RimWorldModule).Assembly,
            inheritAttributes: false);
    }
}
