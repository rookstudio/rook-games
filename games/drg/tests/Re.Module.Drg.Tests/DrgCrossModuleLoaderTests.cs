using System.Collections;
using System.Reflection;
using FluentAssertions;
using Re.Abi;
using Re.Host;
using Re.Module.Drg;
using Re.Module.DrgMint;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Testing;

namespace Re.Module.Drg.Tests;

/// <summary>Composes the two shipping modules through the real loader and broker, not through a
/// service bag seeded by the test. This is the composition that exposed the early-bound lookup.</summary>
public sealed class DrgCrossModuleLoaderTests
{
    [Fact]
    public async Task LoaderComposesTheMintExportIntoTheDrgSlot()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        CopyModule(
            modules,
            "drg",
            typeof(DrgModule).Assembly.Location,
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "kind": "game",
              "distribution": "registry",
              "version": "0.1.0-pre",
              "id": "drg",
              "assembly": "Re.Module.Drg.dll",
              "entry": "Re.Module.Drg.DrgModule",
              "minHostApi": 5,
              "settings": ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_MODIO_TOKEN"],
              "contributes": {
                "games": [{ "id": "eco:drg", "name": "Deep Rock Galactic" }]
              }
            }
            """);
        CopyModule(
            modules,
            "drg-mint",
            typeof(DrgMintModule).Assembly.Location,
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "kind": "extension",
              "distribution": "registry",
              "version": "0.1.0-pre",
              "id": "drg-mint",
              "assembly": "Re.Module.DrgMint.dll",
              "entry": "Re.Module.DrgMint.DrgMintModule",
              "minHostApi": 5,
              "afterOptional": ["drg"],
              "capabilities": ["drg-mint:integration"]
            }
            """);

        var services = new ModuleServices();
        var data = tree.PathFor("data");
        services.Provide(new ProductPaths(
            Path.Combine(data, "data"),
            Path.Combine(data, "config"),
            Path.Combine(data, "cache"),
            Path.Combine(data, "run")));
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RELIB_STEAM_ROOT"] = tree.PathFor("steam"),
            }).WithSettings(["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_MODIO_TOKEN"]));
        services.Provide(new HttpClient());

        using var loaded = LauncherModuleLoader.Load(modules, services);
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Select(module => module.Module.Id)
            .Should().Equal("drg", "drg-mint");
        loaded.Plugins.Select(plugin => plugin.Id.Value)
            .Should().Contain("re.product.drg")
            .And.Contain("re.product.drg-mint");

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        foreach (var (id, plugin) in loaded.Plugins)
            host.AddPlugin(id, plugin, TrustLevel.Unsigned);
        await host.BuildAsync();

        host.State(new PluginId("re.product.drg")).Should().Be(PluginState.Active);
        host.State(new PluginId("re.product.drg-mint")).Should().Be(PluginState.Active);
        // Module assemblies load in a collectible ALC, so the test cannot name the slot by its
        // compile-time type. Read the same service and provider by full name; this also proves the
        // provider instance came from the module generation that registered it.
        var slot = FindService(services, "Re.Module.Drg.DrgIntegrationSlot");
        slot.Should().NotBeNull();
        var provider = slot!.GetType().GetProperty("Provider")!.GetValue(slot);
        provider.Should().NotBeNull();
        provider!.GetType().FullName.Should().Be("Re.Module.DrgMint.DrgMintProvider");
    }

    private static object? FindService(ModuleServices services, string fullName)
    {
        var field = typeof(ModuleServices).GetField(
            "_services", BindingFlags.Instance | BindingFlags.NonPublic);
        var values = (IDictionary)field!.GetValue(services)!;
        foreach (DictionaryEntry entry in values)
            if (entry.Key is Type type && string.Equals(type.FullName, fullName, StringComparison.Ordinal))
                return entry.Value;
        return null;
    }

    private static void CopyModule(
        string modules, string id, string assemblyLocation, string manifest)
    {
        var directory = Path.Combine(modules, id);
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(assemblyLocation)!;
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), overwrite: true);
        File.WriteAllText(Path.Combine(directory, "module.json"), manifest);
    }

    private sealed class TempTree : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "rook-drg-loader-tests", Guid.NewGuid().ToString("n"));

        public string PathFor(string relative)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(path);
            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp tree is not a test failure.
            }
        }
    }
}
