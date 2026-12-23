using Re.Module.Sunrise;
using Re.Module.Testing;

namespace Re.Module.Sunrise.Tests;

/// <summary>Every payload the Sunrise module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await SunriseModuleFixture.StartAsync();
        ModulePayloadConformance.AssertGenerated(
            typeof(SunriseModule).Assembly,
            inheritAttributes: false);
    }
}
