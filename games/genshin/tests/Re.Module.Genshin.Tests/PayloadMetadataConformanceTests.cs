using Re.Module.Genshin;
using Re.Module.Testing;

namespace Re.Module.Genshin.Tests;

/// <summary>Every payload the Genshin module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await GenshinModuleFixture.StartAsync(install: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(GenshinModule).Assembly,
            inheritAttributes: false);
    }
}
