using Re.Module.Hsr;
using Re.Module.Testing;

namespace Re.Module.Hsr.Tests;

/// <summary>Every payload the HSR module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await HsrModuleFixture.StartAsync(install: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(HsrModule).Assembly,
            inheritAttributes: false);
    }
}
