using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Module.RimWorld;

namespace Re.Module.RimWorld.Tests;

/// <summary>Every payload the RimWorld module declares must resolve through registered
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
        using var fixture = new RimWorldFixture();
        await using var host = await fixture.StartAsync();

        var declared = typeof(RimWorldModule).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<PayloadAttribute>(inherit: false))
            .Select(attribute => attribute.PayloadType)
            .Where(type => type != typeof(void) && !type.ContainsGenericParameters)
            .Distinct()
            .ToArray();

        declared.Should().NotBeEmpty();
        foreach (var type in declared)
            Generated(type).Should().BeTrue(
                $"{type.FullName} must have registered source-generated payload metadata");
    }
}
