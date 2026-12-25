using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Minecraft.Tests;

/// <summary>The Minecraft module package must copy a valid sandbox declaration and manifest whose
/// settings and account capabilities resolve every declared root, credential and guest launch
/// binding.</summary>
public sealed class MinecraftGrantsTests
{
    [Fact]
    public void SandboxGrantsParseAndResolveThroughDeclaredManifestSettingsAndCapabilities()
    {
        var directory = Path.GetDirectoryName(typeof(MinecraftModule).Assembly.Location)!;
        var grantsPath = Path.Combine(directory, "sandbox.grants.json");
        File.Exists(grantsPath).Should().BeTrue(
            "the module output must copy sandbox.grants.json");

        ModuleSandboxGrants.TryParse(File.ReadAllText(grantsPath), out var grants, out var error)
            .Should().BeTrue(error);
        var parsed = grants!;
        parsed.State.Should().ContainSingle().Which.Name.Should().Be("state");
        parsed.Cache.Should().ContainSingle().Which.Name.Should().Be("cache");
        parsed.State[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Cache[0].MaxBytes.Should().BeGreaterThan(0)
            .And.BeLessOrEqualTo(ModuleSandboxGrantsFile.MaxStorageBytes);
        parsed.Roots.Select(root => (root.Name, root.Role, root.Access, root.Optional))
            .Should().BeEquivalentTo(new[]
            {
                ("kernel-world", "game", "write", false),
                ("kernel-store", "content-store", "write", false),
                ("system-jvms", "runtime", "read", true),
                ("prism-instances", "library", "read", true),
            });
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "piston-meta.mojang.com" && origin.PathPrefix == "/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "meta.prismlauncher.org" && origin.PathPrefix == "/v1/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "api.modrinth.com" && origin.PathPrefix == "/v2/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "api.curseforge.com" && origin.PathPrefix == "/v1/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "api.adoptium.net" && origin.PathPrefix == "/v3/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "github.com" && origin.PathPrefix == "/adoptium/");
        parsed.Origins.Should().Contain(origin =>
            origin.Host == "objects.githubusercontent.com");
        parsed.Origins.Should().OnlyContain(origin =>
            !origin.Host.Contains('*') && origin.PathPrefix.StartsWith('/')
            && origin.Port == 443);

        var credential = parsed.Credentials.Should().ContainSingle().Subject;
        credential.Name.Should().Be("curseforge-key");
        credential.Usage.Should().Be("http");
        credential.Origins.Should().Equal("curseforge-api");
        credential.Header.Should().Be("x-api-key");
        credential.Prefix.Should().BeNull();
        credential.Setting.Should().Be("RELIB_CURSEFORGE_API_KEY");
        credential.Optional.Should().BeTrue(
            "a clean install must register and play without a CurseForge key; the host injects the header only when configured, and keyed CurseForge operations defer authentication to that grant");
        parsed.Launchables.Should().BeEmpty();

        var manifestPath = Path.Combine(directory, "module.json");
        File.Exists(manifestPath).Should().BeTrue("the module output must copy module.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var settings = manifest.RootElement.GetProperty("settings").EnumerateArray()
            .Select(setting => setting.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        settings.Should().Contain(["RELIB_CURSEFORGE_API_KEY", "RL_PRISM_INSTANCES"]);
        foreach (var root in parsed.Roots)
        {
            var setting = root.Name.StartsWith("relib-", StringComparison.Ordinal)
                ? "RELIB_" + root.Name[6..].Replace('-', '_').ToUpperInvariant()
                : "RL_" + root.Name.Replace('-', '_').ToUpperInvariant();
            if (root.Name == "prism-instances")
                settings.Should().Contain(setting,
                    $"root grant '{root.Name}' must resolve from a declared manifest setting");
        }
        foreach (var declared in parsed.Credentials.Where(item => item.Setting is not null))
            settings.Should().Contain(declared.Setting!,
                $"credential grant '{declared.Name}' must resolve from a declared manifest setting");

        var capabilities = manifest.RootElement.GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        capabilities.Should().Contain(["minecraft:game-session", "minecraft:java-session"]);
    }
}
