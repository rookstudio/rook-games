using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Drg.Tests;

/// <summary>The built DRG module package must copy a valid sandbox declaration whose roots,
/// origins and launchables resolve through declared manifest settings without any credential.</summary>
public sealed class DrgGrantsTests
{
    [Fact]
    public void SandboxGrantsParseAndResolveThroughDeclaredManifestSettingsAndCapabilities()
    {
        var directory = ModuleOutputDirectory();
        var grantsPath = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(grantsPath).Should().BeTrue(
            "the module output must copy sandbox.grants.json");

        ModuleSandboxGrants.TryParse(File.ReadAllText(grantsPath), out var grants, out var error)
            .Should().BeTrue(error);
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.State[0].MaxBytes.Should().Be(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Cache[0].MaxBytes.Should().Be(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Roots.Select(root => (root.Name, root.Role, root.Access, root.Optional))
            .Should().BeEquivalentTo(new[]
            {
                ("drg-dir", "game", "write", true),
                ("relib-steam-root", "runtime", "read", true),
                ("steam-root", "library", "read", true),
            });
        parsed.Origins.Select(origin => (origin.Name, origin.Host, origin.Port, origin.PathPrefix))
            .Should().BeEquivalentTo(new[]
            {
                ("modio-catalogue", "mod.io", 443, "/v1/games/@drg/mods"),
                ("modio-downloads", "g-2475.modapi.io", 443, "/"),
            });
        parsed.Origins.Should().OnlyContain(origin =>
            !origin.Host.Contains('*') && origin.PathPrefix.StartsWith('/'));
        parsed.Credentials.Should().BeEmpty();
        parsed.Endpoints.Should().BeEmpty();
        parsed.Exports.Should().BeEmpty();
        parsed.Launchables.Select(launchable => (
                launchable.Name,
                launchable.Target,
                launchable.Schemes?.ToArray() ?? []))
            .Should().BeEquivalentTo(new[]
            {
                ("drg-steam", "store-app", Array.Empty<string>()),
                ("drg-steam-unmodded", "store-app", Array.Empty<string>()),
                ("steam-uri", "external-uri", new[] { "steam" }),
            });

        var manifestPath = Path.Combine(ModuleSourceDirectory(), "module.json");
        File.Exists(manifestPath).Should().BeTrue();
        var sourceGrants = Path.Combine(ModuleSourceDirectory(), "sandbox.grants.json");
        File.ReadAllText(grantsPath).Should().Be(File.ReadAllText(sourceGrants));
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = manifest.RootElement;
        root.GetProperty("id").GetString().Should().Be("drg");
        root.GetProperty("kind").GetString().Should().Be("game");
        var settings = root.GetProperty("settings").EnumerateArray()
            .Select(setting => setting.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        settings.Should().Contain(["RELIB_STEAM_ROOT", "RL_STEAM_ROOT", "RL_DRG_DIR"]);
        settings.Should().NotContain("RL_MODIO_TOKEN");
        foreach (var grant in parsed.Roots)
        {
            var setting = grant.Name.StartsWith("relib-", StringComparison.Ordinal)
                ? "RELIB_" + grant.Name[6..]
                : grant.Name.StartsWith("rl-", StringComparison.Ordinal)
                    ? "RL_" + grant.Name[3..]
                    : "RL_" + grant.Name;
            setting = setting.Replace('-', '_').ToUpperInvariant();
            settings.Should().Contain(setting,
                $"root grant '{grant.Name}' must resolve from a declared manifest setting");
        }
        var capabilities = root.GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        capabilities.Should().Contain([
            "drg:profiles",
            "drg:mods",
            "drg:audit",
            "drg:launch",
            "drg:integration",
        ]);
        root.GetProperty("contributes").GetProperty("commandRoots").EnumerateArray()
            .Select(item => item.GetString())
            .Should().Contain("library").And.Contain("share");
        root.GetProperty("contributes").GetProperty("games").EnumerateArray()
            .Select(game => game.GetProperty("id").GetString())
            .Should().Contain("eco:drg");
    }

    [Fact]
    public void PackageCopiesComponentsManifestAndComponentAssemblies()
    {
        var output = ModuleOutputDirectory();
        var outputComponents = Path.Combine(output, "components.json");
        File.Exists(outputComponents).Should().BeTrue(
            "the module output must copy components.json");
        var sourceComponents = Path.Combine(ModuleSourceDirectory(), "components.json");
        File.Exists(sourceComponents).Should().BeTrue();
        File.ReadAllText(outputComponents).Should().Be(File.ReadAllText(sourceComponents));

        using var document = JsonDocument.Parse(File.ReadAllText(outputComponents));
        var root = document.RootElement;
        root.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        var components = root.GetProperty("components").EnumerateArray()
            .Select(component => (
                Id: component.GetProperty("id").GetString(),
                Assembly: component.GetProperty("assembly").GetString(),
                Entry: component.GetProperty("entry").GetString(),
                Placement: component.GetProperty("placement").GetString()))
            .ToArray();
        components.Should().BeEquivalentTo(new[]
        {
            (
                Id: "drg-codec",
                Assembly: "Re.Module.DrgCodec.dll",
                Entry: "Re.Module.DrgCodec.DrgCodecModule",
                Placement: "host-trusted"),
        }, options => options.WithStrictOrdering());
        foreach (var component in components)
        {
            File.Exists(Path.Combine(output, component.Assembly!)).Should().BeTrue(
                $"the module output must carry component assembly {component.Assembly}");
        }
        File.Exists(Path.Combine(output, "Re.Module.DrgMint.dll")).Should().BeFalse(
            "drg-mint is an independent optional package, not a component of drg");
    }

    private static string ModuleOutputDirectory()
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
            "Re.Module.Drg",
            "bin",
            configuration,
            "net10.0");
        if (!File.Exists(Path.Combine(output, "Re.Module.Drg.dll")))
            throw new DirectoryNotFoundException($"DRG module output not found at {output}.");
        return output;
    }

    private static string ModuleSourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "modules", "Re.Module.Drg");
            if (File.Exists(Path.Combine(candidate, "module.json")))
                return candidate;
        }
        throw new DirectoryNotFoundException(
            "Could not locate games/drg/modules/Re.Module.Drg from the test output directory.");
    }
}
