using Re.Module.Drg;
using Re.Module.Testing;

namespace Re.Module.Drg.Tests;

/// <summary>Every payload the DRG module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(DrgModule).Assembly,
            inheritAttributes: false);
    }
}
