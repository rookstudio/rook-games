using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Module.SS14;

namespace Re.Module.SS14.Tests;

/// <summary>The SS14 module package must copy a valid sandbox declaration whose origins are
/// exact HTTPS grants, and its manifest must not claim the host-only account-provider family.</summary>
public sealed class SS14GrantsTests
{
    private static readonly string[] Settings =
    [
        "RL_SS14_ROOT",
        "RL_SS14_HUB",
        "RL_SS14_AUTH_URL",
        "RL_SS14_AUTH_FALLBACK_URL",
        "RL_SS14_BUILDS_URL",
        "RL_SS14_MODULES_URL",
        "RL_SS14_PUBLIC_KEY",
        "RL_SS14_LOADER",
        "RL_SS14_RID",
        "RL_SS14_NO_DEFAULT_HUBS",
    ];

    [Fact]
    public void SandboxGrantsParseAndResolveThroughDeclaredManifestSettingsAndCapabilities()
    {
        var directory = Path.GetDirectoryName(typeof(SS14Module).Assembly.Location)!;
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
                ("ss14-dir", "game", "read", true),
            });
        parsed.Origins.Select(origin => (origin.Host, origin.Port)).Should().BeEquivalentTo(new[]
        {
            ("auth.spacestation14.com", 443),
            ("auth.fallback.spacestation14.com", 443),
            ("hub.spacestation14.com", 443),
            ("hub.fallback.spacestation14.com", 443),
            ("robust-builds.cdn.spacestation14.com", 443),
            ("robust-builds.fallback.cdn.spacestation14.com", 443),
        });
        parsed.Origins.Should().OnlyContain(origin =>
            !origin.Host.Contains('*') && origin.PathPrefix.StartsWith('/')
            && origin.Port == 443);
        parsed.Credentials.Should().BeEmpty();
        parsed.Launchables.Should().BeEmpty();

        var manifestPath = Path.Combine(directory, "module.json");
        File.Exists(manifestPath).Should().BeTrue("the module output must copy module.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = manifest.RootElement;
        root.GetProperty("id").GetString().Should().Be("ss14");
        root.GetProperty("kind").GetString().Should().Be("game");
        var settings = root.GetProperty("settings").EnumerateArray()
            .Select(setting => setting.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        settings.Should().Contain(Settings);
        var capabilities = root.GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        capabilities.Should().Contain([
            "ss14:servers",
            "ss14:accounts",
            "ss14:launch",
            "ss14:session",
        ]);
        capabilities.Should().NotContain("accounts:provider",
            "the SS14 provider is a host-trusted package component, not a guest game contribution");
        root.GetProperty("afterOptional").EnumerateArray()
            .Select(item => item.GetString()!)
            .Should().Contain("accounts")
            .And.NotContain("accounts.ss14");
        File.Exists(Path.Combine(directory, "components.json")).Should().BeTrue(
            "the game package carries the account provider declaration");
    }
}
