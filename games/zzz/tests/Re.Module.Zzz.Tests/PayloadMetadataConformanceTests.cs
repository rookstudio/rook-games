using Re.Module.Testing;
using Re.Module.Zzz;

namespace Re.Module.Zzz.Tests;

/// <summary>Every payload the ZZZ module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await ZzzModuleFixture.StartAsync(install: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(ZzzModule).Assembly,
            inheritAttributes: false);
    }
}
