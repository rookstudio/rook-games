using System.Text.Json;
using FluentAssertions;
using Re.Module.Hytale;
using Re.Module.Sdk;

namespace Re.Eco.Hytale.Tests;

/// <summary>The Hytale module package must copy a valid sandbox declaration whose roots,
/// credentials and settings resolve through its manifest, and its guest capability set must not
/// claim the host-only account-provider family.</summary>
public sealed class HytaleGrantsTests
{
    private static readonly string[] Settings =
    [
        "RL_HYTALE_ROOT",
        "RL_HYTALE_GAME_DIR",
        "RL_HYTALE_USER_DATA",
        "RL_HYTALE_JAVA",
        "RL_HYTALE_CURSEFORGE_KEY",
    ];

    [Fact]
    public void SandboxGrantsParseAndResolveThroughDeclaredManifestSettingsAndCapabilities()
    {
        var directory = Path.GetDirectoryName(typeof(HytaleModule).Assembly.Location)!;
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
                ("hytale-root", "game", "write", true),
                ("hytale-game-dir", "game", "write", true),
                ("hytale-user-data", "user-config", "write", true),
            });
        parsed.Origins.Should().OnlyContain(origin =>
            !origin.Host.Contains('*')
            && origin.PathPrefix.StartsWith('/')
            && origin.Port == 443);
        parsed.Origins.Select(origin => (origin.Host, origin.PathPrefix)).Should().Contain(
        [
            ("oauth.accounts.hytale.com", "/oauth2/"),
            ("launcher.hytale.com", "/version/"),
            ("account-data.hytale.com", "/"),
            ("cdn.hytale.com", "/"),
            ("broth.itch.zone", "/butler/"),
            ("api.modifold.com", "/projects"),
            ("cdn.modifold.com", "/"),
            ("api.curseforge.com", "/v1/"),
            ("edge.forgecdn.net", "/files/"),
            ("api.adoptium.net", "/v3/assets/latest/"),
            ("github.com", "/adoptium/"),
            ("release-assets.githubusercontent.com", "/"),
            ("objects.githubusercontent.com", "/"),
        ]);

        var credential = parsed.Credentials.Should().ContainSingle().Subject;
        credential.Name.Should().Be("curseforge-api-key");
        credential.Usage.Should().Be("http");
        credential.Origins.Should().Equal("curseforge-api");
        credential.Header.Should().Be("x-api-key");
        credential.Prefix.Should().BeNull();
        credential.Setting.Should().Be("RL_HYTALE_CURSEFORGE_KEY");
        credential.Optional.Should().BeTrue();
        parsed.Launchables.Should().BeEmpty();

        var manifestPath = Path.Combine(directory, "module.json");
        File.Exists(manifestPath).Should().BeTrue("the module output must copy module.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var settings = manifest.RootElement.GetProperty("settings").EnumerateArray()
            .Select(setting => setting.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        settings.Should().Contain(Settings);
        foreach (var root in parsed.Roots)
        {
            var setting = "RL_" + root.Name.Replace('-', '_').ToUpperInvariant();
            settings.Should().Contain(setting,
                $"root grant '{root.Name}' must resolve from a declared manifest setting");
        }
        foreach (var declared in parsed.Credentials.Where(item => item.Setting is not null))
            settings.Should().Contain(declared.Setting!,
                $"credential grant '{declared.Name}' must resolve from a declared manifest setting");

        var capabilities = manifest.RootElement.GetProperty("capabilities").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        capabilities.Should().Contain([
            "hytale:game-session",
            "hytale:online",
            "hytale:launch",
            "hytale:install",
            "hytale:packages",
        ]);
        capabilities.Should().NotContain("accounts:provider",
            "the OAuth provider is a host-trusted package component, not a guest game contribution");
        manifest.RootElement.GetProperty("afterOptional").EnumerateArray()
            .Select(item => item.GetString()!)
            .Should().Contain("accounts")
            .And.NotContain("accounts.hytale");
        File.Exists(Path.Combine(directory, "components.json")).Should().BeTrue(
            "the game package carries the account provider declaration");
    }
}
