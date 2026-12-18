using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Module.SS14;

namespace Re.Module.SS14.Tests;

/// <summary>Every payload the SS14 module declares must resolve through registered
/// source-generated metadata rather than the reflection fallback.</summary>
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
        await using var fixture = await SS14ModuleFixture.StartAsync();
        var declared = typeof(SS14Module).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<PayloadAttribute>(inherit: false))
            .Select(attribute => attribute.PayloadType)
            .Where(type => type != typeof(void) && !type.ContainsGenericParameters)
            .Distinct()
            .ToArray();

        declared.Should().NotBeEmpty();
        foreach (var type in declared)
            Generated(type).Should().BeTrue(
                $"{type.FullName} must have registered source-generated payload metadata");
        Generated(typeof(Re.Product.LauncherServerBrowserList)).Should().BeTrue(
            "SS14's server browser runtime payload is registered by its own context");
        Generated(typeof(Re.Product.LauncherServerJoin)).Should().BeTrue(
            "SS14's server-join runtime payload is registered by its own context");
    }
}
