using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Packaging.Tests;

/// <summary>Checks the package-facing metadata every official game module ships. These tests do not
/// start a module or a game; they catch an id/entry/contract/registry mismatch before a package is
/// published.</summary>
public sealed class ModuleManifestTests
{
    private static readonly string[] Games = ["drg", "minecraft", "rimworld", "sunrise", "terraria", "valheim"];

    [Fact]
    public void EveryGameManifestMatchesItsAssemblyAndRegistryEntry()
    {
        var root = RepositoryRoot();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in Games)
        {
            var moduleDirectory = Path.Combine(root, "games", game, "modules");
            var manifests = Directory.GetDirectories(moduleDirectory)
                .Select(directory => Path.Combine(directory, "module.json"))
                .Where(File.Exists)
                .ToArray();
            manifests.Should().ContainSingle($"{game} should own one module manifest");
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifests[0]));
            var value = manifest.RootElement;
            var id = value.GetProperty("id").GetString();
            id.Should().Be(game);
            ids.Add(id!).Should().BeTrue($"module id '{id}' must be unique");
            value.GetProperty("kind").GetString().Should().Be("game");
            value.GetProperty("distribution").GetString().Should().Be("registry");
            value.GetProperty("minHostApi").GetInt32().Should().Be(ModuleContract.Version);
            value.TryGetProperty("version", out var version).Should().BeTrue();
            version.GetString().Should().NotBeNullOrWhiteSpace();

            var entry = value.GetProperty("entry").GetString();
            entry.Should().NotBeNullOrWhiteSpace();
            var assemblyName = value.GetProperty("assembly").GetString()
                ?? throw new InvalidOperationException($"{game} manifest has no assembly");
            var assembly = Assembly.Load(Path.GetFileNameWithoutExtension(assemblyName));
            var type = assembly.GetType(entry!, throwOnError: false);
            type.Should().NotBeNull($"manifest entry '{entry}' must exist in {assemblyName}");
            typeof(ILauncherModule).IsAssignableFrom(type).Should().BeTrue();
            assembly.GetCustomAttribute<LauncherModuleContractAttribute>()!.Version
                .Should().Be(ModuleContract.Version);

            var registryEntry = Path.Combine(root, "games", game, "registries", game, "modules", $"{game}.json");
            File.Exists(registryEntry).Should().BeTrue($"{game} needs a child registry entry");
            using var registry = JsonDocument.Parse(File.ReadAllText(registryEntry));
            registry.RootElement.GetProperty("minHostApi").GetInt32()
                .Should().Be(ModuleContract.Version);
            registry.RootElement.GetProperty("version").GetString().Should().Be(version.GetString());
            var after = value.TryGetProperty("after", out var afterElement)
                ? afterElement.EnumerateArray().Select(item => item.GetString()).Where(item => item is not null)
                    .ToArray()
                : [];
            var dependencies = registry.RootElement.GetProperty("dependencies").EnumerateArray()
                .Select(item => item.GetProperty("id").GetString())
                .Where(item => item is not null)
                .ToArray();
            foreach (var dependency in after.OfType<string>())
            {
                if (dependency == "accounts")
                {
                    dependencies.Should().Contain("accounts",
                        $"the manifest's hard 'after' edge for {game} must be visible to the registry");
                }
            }
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "rook-games.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not find rook-games.slnx above the test output.");
    }
}
