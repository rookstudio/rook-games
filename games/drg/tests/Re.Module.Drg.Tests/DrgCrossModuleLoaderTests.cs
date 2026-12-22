using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Testing;

namespace Re.Module.Drg.Tests;

/// <summary>Composes the shipping DRG package and the independent optional Mint package through
/// the real loader and broker. DRG owns the contract point; Mint is not a component of the game
/// package and reaches the point only through the public extension contract.</summary>
public sealed class DrgCrossModuleLoaderTests
{
    private const string DrgManifest =
        """
        {
          "schemaVersion": 5,
          "packageFormat": 2,
          "kind": "game",
          "distribution": "bundled",
          "version": "0.1.0-pre",
          "id": "drg",
          "assembly": "Re.Module.Drg.dll",
          "entry": "Re.Module.Drg.DrgModule",
          "minHostApi": 5,
          "settings": ["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_DRG_DIR"],
          "contributes": {
            "games": [{ "id": "eco:drg", "name": "Deep Rock Galactic" }]
          }
        }
        """;

    private const string MintManifest =
        """
        {
          "schemaVersion": 5,
          "packageFormat": 2,
          "kind": "extension",
          "distribution": "bundled",
          "version": "0.1.0-pre",
          "id": "drg-mint",
          "assembly": "Re.Module.DrgMint.dll",
          "entry": "Re.Module.DrgMint.DrgMintModule",
          "minHostApi": 5,
          "afterOptional": ["drg"],
          "capabilities": ["drg-mint:integration"]
        }
        """;

    [Fact]
    public async Task OneDrgPackageCarriesOnlyTheRequiredCodecComponent()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        var package = Package(
            tree,
            modules,
            "drg",
            ModuleOutputDirectory("Re.Module.Drg"),
            DrgManifest);

        File.Exists(Path.Combine(package, "Re.Module.DrgCodec.dll")).Should().BeTrue(
            "the package must carry the required drg-codec component assembly");
        File.Exists(Path.Combine(package, "Re.Module.DrgMint.dll")).Should().BeFalse(
            "drg-mint is an independent package, not a component of drg");
        File.Exists(Path.Combine(package, "components.json")).Should().BeTrue(
            "the module output must copy components.json");
        using (var components = JsonDocument.Parse(
                   File.ReadAllText(Path.Combine(package, "components.json"))))
        {
            components.RootElement.GetProperty("components").EnumerateArray()
                .Select(component => component.GetProperty("id").GetString())
                .Should().Equal("drg-codec");
        }

        using var loaded = LauncherModuleLoader.Load(modules, CreateServices(tree));
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Select(module => module.Module.Id).Should().Equal(["drg"]);
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().Contain("re.product.drg");
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().Contain("re.product.drg-codec");
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().NotContain("re.product.drg-mint");

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        foreach (var (id, plugin) in loaded.Plugins)
            host.AddPlugin(id, plugin, TrustLevel.Unsigned);
        await host.BuildAsync();

        host.State(new PluginId("re.product.drg")).Should().Be(PluginState.Active);
        host.State(new PluginId("re.product.drg-codec")).Should().Be(PluginState.Active);
        var integration = host.Resolve(new ExtensionPointId("drg/integration@2"));
        integration.TryGetSingle(out _).Should().BeFalse(
            "the official DRG package works without any optional integration provider");
        var codec = host.Resolve(new ExtensionPointId("drg/pak-codec@1"));
        codec.Status.Should().Be(ExtensionPointStatus.Ready);
        codec.TryGetSingle(out var pakCodec).Should().BeTrue();
        pakCodec!.Source.Value.Should().Be("re.product.drg-codec");
    }

    [Fact]
    public async Task SeparateMintPackageContributesToThePublicDrgContract()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        var drgPackage = Package(
            tree,
            modules,
            "drg",
            ModuleOutputDirectory("Re.Module.Drg"),
            DrgManifest);
        var mintPackage = Package(
            tree,
            modules,
            "drg-mint",
            ModuleOutputDirectory("Re.Module.DrgMint"),
            MintManifest);

        File.Exists(Path.Combine(drgPackage, "Re.Module.DrgMint.dll")).Should().BeFalse();
        File.Exists(Path.Combine(mintPackage, "Re.Module.DrgMint.dll")).Should().BeTrue(
            "the independent package carries its own provider assembly");
        File.Exists(Path.Combine(mintPackage, "components.json")).Should().BeFalse(
            "the community package is a module, not a component of drg");

        using var loaded = LauncherModuleLoader.Load(modules, CreateServices(tree));
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Select(module => module.Module.Id)
            .Should().BeEquivalentTo(["drg", "drg-mint"]);
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().Contain("re.product.drg");
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().Contain("re.product.drg-codec");
        loaded.Plugins.Select(plugin => plugin.Id.Value).Should().Contain("re.product.drg-mint");

        var host = new PluginHost(
            new InMemoryStore(),
            new InMemoryEvents(),
            new InMemoryJobs(),
            new InMemorySecretVault());
        foreach (var (id, plugin) in loaded.Plugins)
            host.AddPlugin(id, plugin, TrustLevel.Unsigned);
        await host.BuildAsync();

        host.State(new PluginId("re.product.drg")).Should().Be(PluginState.Active);
        host.State(new PluginId("re.product.drg-codec")).Should().Be(PluginState.Active);
        host.State(new PluginId("re.product.drg-mint")).Should().Be(PluginState.Active);
        var integration = host.Resolve(new ExtensionPointId("drg/integration@2"));
        integration.Status.Should().Be(ExtensionPointStatus.Ready);
        integration.TryGetSingle(out var mint).Should().BeTrue();
        mint!.Source.Value.Should().Be("re.product.drg-mint");
        var describe = await host.InvokeAsync(
            new ExtensionPointId("drg/integration@2"),
            mint.ContributionId,
            "describe",
            "{}"u8.ToArray());
        describe.Ok.Should().BeTrue(describe.ErrorMessage);
        using var document = JsonDocument.Parse(describe.Value);
        document.RootElement.GetProperty("id").GetString().Should().Be("drg-mint");
    }

    [Fact]
    public void LoaderRefusesAPackageWithAnUnsupportedComponentPlacement()
    {
        using var tree = new TempTree();
        var modules = tree.PathFor("modules");
        Package(
            tree,
            modules,
            "drg",
            ModuleOutputDirectory("Re.Module.Drg"),
            DrgManifest);
        var components = Path.Combine(modules, "drg", "components.json");
        File.WriteAllText(
            components,
            """
            {
              "schemaVersion": 1,
              "components": [
                {
                  "id": "drg-codec",
                  "assembly": "Re.Module.DrgCodec.dll",
                  "entry": "Re.Module.DrgCodec.DrgCodecModule",
                  "placement": "guest"
                }
              ]
            }
            """);

        using var loaded = LauncherModuleLoader.Load(modules, CreateServices(tree));

        loaded.Errors.Should().NotBeEmpty();
        loaded.Modules.Should().BeEmpty();
        loaded.Plugins.Should().BeEmpty();
    }

    private static ModuleServices CreateServices(TempTree tree)
    {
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
            }).WithSettings(["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_DRG_DIR"]));
        services.Provide(new HttpClient());
        return services;
    }

    /// <summary>Copies one built module payload into its own package directory and writes the
    /// module manifest. Component assemblies and components.json are only copied when they are
    /// actually present in that project's build output.</summary>
    private static string Package(
        TempTree tree,
        string modules,
        string directoryName,
        string source,
        string manifest)
    {
        var package = Path.Combine(modules, directoryName);
        Directory.CreateDirectory(package);
        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, "module.json", StringComparison.Ordinal))
                continue;
            File.Copy(file, Path.Combine(package, name), overwrite: true);
        }
        var runtimes = Path.Combine(source, "runtimes");
        if (Directory.Exists(runtimes))
            CopyDirectory(runtimes, Path.Combine(package, "runtimes"));
        File.WriteAllText(Path.Combine(package, "module.json"), manifest);
        return package;
    }

    private static string ModuleOutputDirectory(string projectName)
    {
        var configuration = AppContext.BaseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.Ordinal)
            ? "Release"
            : "Debug";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "rook-games.slnx")))
        {
            directory = directory.Parent;
        }
        if (directory is null)
        {
            throw new DirectoryNotFoundException(
                "Could not locate rook-games.slnx from the test output directory.");
        }
        var output = Path.Combine(
            directory.FullName,
            "games",
            "drg",
            "modules",
            projectName,
            "bin",
            configuration,
            "net10.0");
        if (!File.Exists(Path.Combine(output, projectName + ".dll")))
            throw new DirectoryNotFoundException($"Module output not found at {output}.");
        return output;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.GetDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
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
