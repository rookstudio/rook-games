using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;
using Re.Steam;

namespace Re.Eco.Terraria.Tests;

/// <summary>Two modules that both reference <c>Re.Steam</c> must see one assembly identity. The
/// loader uses one collectible-never context for module dependencies; this fixture proves the
/// shared-game-library policy has runtime consequences, not just provenance metadata.</summary>
public sealed class SteamAssemblyInteropTests
{
    [Fact]
    public void TwoModulesReferencingSteamShareOneAssemblyIdentity()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rl-steam-interop",
            Guid.NewGuid().ToString("N"));
        try
        {
            SteamInteropModuleB.Reset();
            var assembly = typeof(SteamInteropModuleA).Assembly.Location;
            WriteModule(root, "steam-interop-a", "Re.Eco.Terraria.Tests.SteamInteropModuleA", assembly, null);
            WriteModule(
                root,
                "steam-interop-b",
                "Re.Eco.Terraria.Tests.SteamInteropModuleB",
                assembly,
                ["steam-interop-a"]);

            var services = new ModuleServices();
            var loaded = LauncherModuleLoader.Load(
                root,
                services,
                ModuleTrustPolicy.Permissive);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().HaveCount(2);
            services.Require<Func<bool>>()().Should().BeTrue(
                "both modules resolve Re.Steam from the one module load context");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static void WriteModule(
        string root,
        string id,
        string entry,
        string assembly,
        IReadOnlyList<string>? after)
    {
        var directory = Path.Combine(root, id);
        Directory.CreateDirectory(directory);
        var assemblyName = Path.GetFileName(assembly);
        File.Copy(assembly, Path.Combine(directory, assemblyName));
        var deps = Path.ChangeExtension(assembly, ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)));
        var steam = typeof(SteamApp).Assembly.Location;
        File.Copy(steam, Path.Combine(directory, Path.GetFileName(steam)));
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                packageFormat = 2,
                id,
                version = "1.0.0",
                assembly = assemblyName,
                entry,
                minHostApi = 5,
                after,
            }));
    }
}
