using Re.Module.Honkai;
using Re.Module.Testing;

namespace Re.Module.Honkai.Tests;

/// <summary>Every payload the Honkai module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await HonkaiModuleFixture.StartAsync(install: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(HonkaiModule).Assembly,
            inheritAttributes: false);
    }
}
