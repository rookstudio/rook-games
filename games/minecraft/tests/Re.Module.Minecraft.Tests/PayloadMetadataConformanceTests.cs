using Re.Module.Minecraft;
using Re.Module.Testing;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Every payload the Minecraft module declares or returns must resolve through
/// registered source-generated metadata; shared Launcher payloads and the module's status fetch
/// payload are covered explicitly.</summary>
public sealed class PayloadMetadataConformanceTests
{
    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        ModulePayloadConformance.AssertGenerated(
            typeof(MinecraftModule).Assembly,
            inheritAttributes: false);
        ModulePayloadConformance.AssertGenerated(
            typeof(StatusView),
            "the status fetch payload is module-owned");
        ModulePayloadConformance.AssertGenerated(
            typeof(LauncherInstanceView),
            "shared Launcher payloads are covered by the host's built-in context");
        ModulePayloadConformance.AssertGenerated(
            typeof(LauncherPlayView),
            "shared Launcher payloads are covered by the host's built-in context");
        ModulePayloadConformance.AssertGenerated(
            typeof(LauncherServerBrowserList),
            "the module's server-browser payload is registered by its own context");
        ModulePayloadConformance.AssertGenerated(
            typeof(LauncherServerJoin),
            "the module's server-browser join payload is registered by its own context");
        ModulePayloadConformance.AssertGenerated(
            typeof(MinecraftLaunchRefusalView),
            "the module's typed launch-gate refusal payload is registered by its own context");
    }
}
