using Re.Module.Terraria;
using Re.Module.Testing;

namespace Re.Module.Terraria.Tests;

/// <summary>Every payload the Terraria module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(TerrariaModule).Assembly,
            inheritAttributes: false);
    }
}
