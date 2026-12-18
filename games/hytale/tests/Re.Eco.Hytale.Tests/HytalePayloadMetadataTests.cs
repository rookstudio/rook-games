using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Module.Hytale;

namespace Re.Eco.Hytale.Tests;

public sealed partial class HytaleModuleTests
{
    private static readonly MethodInfo PayloadHasGeneratedMetadata =
        Type.GetType("Re.Product.PayloadJson, Re.Product", throwOnError: true)!
            .GetMethod(
                "HasGeneratedMetadata",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static bool HasGeneratedPayloadMetadata(Type type) =>
        (bool)PayloadHasGeneratedMetadata.Invoke(null, [type])!;

    [Fact]
    public async Task EveryDeclaredPayloadHasRegisteredSourceGeneratedMetadata()
    {
        var root = TestTree.NewRoot();
        try
        {
            await using var host = await StartAsync(root, gameDirectory: null);
            var declared = typeof(HytaleModule).Assembly.GetTypes()
                .SelectMany(type => type.GetCustomAttributes<PayloadAttribute>(inherit: false))
                .Select(attribute => attribute.PayloadType)
                .Where(type => type != typeof(void) && !type.ContainsGenericParameters)
                .Distinct()
                .ToArray();

            declared.Should().NotBeEmpty();
            foreach (var type in declared)
                HasGeneratedPayloadMetadata(type).Should().BeTrue(
                    $"{type.FullName} must have registered source-generated payload metadata");
            HasGeneratedPayloadMetadata(typeof(HytaleCatalogSearch)).Should().BeTrue(
                "catalog payloads defined by the ecosystem assembly are covered by Hytale's context");
            HasGeneratedPayloadMetadata(typeof(HytaleStatusView)).Should().BeTrue(
                "module-owned Hytale payloads are covered by Hytale's context");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
