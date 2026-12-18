using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Module.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Every payload the Minecraft module declares or returns must resolve through
/// registered source-generated metadata; shared Launcher payloads and the module's status fetch
/// payload are covered explicitly.</summary>
public sealed class PayloadMetadataConformanceTests
{
    private static readonly MethodInfo HasGeneratedMetadata =
        Type.GetType("Re.Product.PayloadJson, Re.Product", throwOnError: true)!
            .GetMethod(
                "HasGeneratedMetadata",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static bool Generated(Type type) =>
        (bool)HasGeneratedMetadata.Invoke(null, [type])!;

    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var declared = typeof(MinecraftModule).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<PayloadAttribute>(inherit: false))
            .Select(attribute => attribute.PayloadType)
            .Where(type => type != typeof(void) && !type.ContainsGenericParameters)
            .Distinct()
            .ToArray();

        declared.Should().NotBeEmpty();
        foreach (var type in declared)
            Generated(type).Should().BeTrue(
                $"{type.FullName} must have registered source-generated payload metadata");

        Generated(typeof(StatusView)).Should().BeTrue(
            "the status fetch payload is module-owned");
        Generated(typeof(LauncherInstanceView)).Should().BeTrue(
            "shared Launcher payloads are covered by the host's built-in context");
        Generated(typeof(LauncherPlayView)).Should().BeTrue(
            "shared Launcher payloads are covered by the host's built-in context");
        Generated(typeof(LauncherServerBrowserList)).Should().BeTrue(
            "the module's server-browser payload is registered by its own context");
        Generated(typeof(LauncherServerJoin)).Should().BeTrue(
            "the module's server-browser join payload is registered by its own context");
        Generated(typeof(MinecraftLaunchRefusalView)).Should().BeTrue(
            "the module's typed launch-gate refusal payload is registered by its own context");
    }
}
