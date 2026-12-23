using Re.Module.Testing;

namespace Re.Module.HoYo.Tests;

/// <summary>Every payload the HoYo module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture =
            await HoYoModuleFixture.StartAsync(GenshinTestProfile.Instance, install: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(HoYoModule).Assembly,
            inheritAttributes: false);
    }
}
