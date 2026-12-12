using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Module.Testing;
using Re.Platform;
using Re.Platform.Local;
using Re.Testing;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineModuleTests
{
    [Fact]
    public void RegistersTheUnofficialSurfaceAndEveryCommand()
    {
        var root = TestTree.Root();
        try
        {
            var services = Services(root);
            var module = new HytaleOfflineModule();
            var report = ModuleConformance.Inspect(module, services);

            report.IsValid.Should().BeTrue(
                string.Join("; ", report.Issues.Select(issue => issue.Message)));
            report.Commands.Should().HaveCount(11);
            module.Groups.Should().ContainSingle().Which.Name.Should().Be("hytale-offline");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ModuleServices Services(string root)
    {
        var services = new ModuleServices();
        services.Provide<IStore>(new InMemoryStore());
        services.Provide<IJavaRuntimeProbe>(TestTree.Probe());
        services.Provide(new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal))
            .WithSettings(Settings));
        return services;
    }

    private static readonly string[] Settings =
    [
        "RL_HYTALE_ROOT",
        "RL_HYTALE_GAME_DIR",
        "RL_HYTALE_USER_DATA",
        "RL_HYTALE_JAVA",
        "RL_HYTALE_OFFLINE_DATA",
        "RL_HYTALE_OFFLINE_AGENT",
        "RL_HYTALE_OFFLINE_PORT",
    ];
}
