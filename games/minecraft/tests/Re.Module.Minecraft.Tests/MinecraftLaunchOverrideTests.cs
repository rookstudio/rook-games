using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;

namespace Re.Module.Minecraft.Tests;

/// <summary>A per-launch --server/--port override reaches the described launch command without
/// rewriting the instance's saved launch settings.</summary>
public sealed class MinecraftLaunchOverrideTests
{
    [Fact]
    public async Task LaunchServerOverrideReachesTheRequestAndLeavesTheDescriptorUntouched()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await InstallLicensedInstanceAsync(fixture);
        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo", "--server", "old.example.test");

        var launched = await fixture.Ok(
            "minecraft", "instance", "launch", "Demo",
            "--server", "new.example.test", "--port", "25566");

        launched.StandardOutput.Should().Contain("--quickPlayMultiplayer")
            .And.Contain("new.example.test:25566");
        var show = await fixture.Ok("minecraft", "instance", "show", "Demo");
        show.StandardOutput.Should().Contain("old.example.test")
            .And.NotContain("new.example.test");
    }

    [Fact]
    public async Task LaunchPreviewUsesProviderSuppliedSessionIdentity()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await InstallLicensedInstanceAsync(fixture);
        await fixture.SelectAlternativeSessionAccountAsync("Alex");

        var preview = await fixture.Ok("minecraft", "instance", "launch", "Demo");

        preview.StandardOutput.Should().Contain("--username Alex")
            .And.Contain("--userType custom")
            .And.Contain("${re_minecraft_access_token}")
            .And.NotContain("alternate-token-Alex");
    }

    [Fact]
    public async Task AlternativeProviderCanInstallAndLaunchWithoutClaimingJavaOwnership()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(alternateDownloads: true);
        await fixture.SelectAlternativeSessionAccountAsync("Alex");
        await InstallInstanceAsync(fixture);
        var status = await fixture.Host.Games.Single().InspectAsync();
        status.Facts["ownership"].Should().Be("not-verified");
        status.Targets.Single().Facts["launch.session"].Should().Be("minecraft:game-session");
        var preview = await fixture.Ok("minecraft", "instance", "launch", "Demo");
        preview.StandardOutput.Should().Contain("--username Alex").And.Contain("--userType custom")
            .And.NotContain("alternate-token-Alex");
        var offline = await fixture.Host.RunAsync("minecraft", "instance", "launch", "Demo", "--offline");
        offline.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task LaunchServerOverrideRefusesInvalidPortAndBlankAddressBeforeAnyEffect()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var badPort = await fixture.Host.RunAsync(
            "minecraft", "instance", "launch", "Demo", "--port", "70000");
        badPort.Succeeded.Should().BeFalse();
        (badPort.StandardOutput + badPort.StandardError).Should().Contain("--port");

        var blank = await fixture.Host.RunAsync(
            "minecraft", "instance", "launch", "Demo", "--server", "  ");
        blank.Succeeded.Should().BeFalse();
        (blank.StandardOutput + blank.StandardError).Should().Contain("--server");
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static async Task InstallLicensedInstanceAsync(MinecraftModuleFixture fixture)
    {
        await fixture.SelectOfficialAccountAsync("Alex");
        await InstallInstanceAsync(fixture);
    }

    private static async Task InstallInstanceAsync(MinecraftModuleFixture fixture)
    {
        MapMojangMetadata(fixture);
        var javaHome = Path.Combine(fixture.Paths.Data, "fake-jdk");
        Directory.CreateDirectory(Path.Combine(javaHome, "bin"));
        var java = Path.Combine(javaHome, "bin", "java");
        await File.WriteAllTextAsync(java, string.Empty);
        await File.WriteAllTextAsync(
            Path.Combine(javaHome, "release"), "JAVA_VERSION=\"17.0.1\"\n");
        await fixture.Ok(
            "minecraft", "instance", "create", "Demo",
            "--game-version", "1.20.1", "--java", java);
        await fixture.Ok(
            "minecraft", "instance", "install", "Demo", "--allow-sources", "all");
    }

    private static void MapMojangMetadata(MinecraftModuleFixture fixture)
    {
        var versionJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "1.20.1",
            type = "release",
            mainClass = "net.minecraft.client.main.Main",
            arguments = new
            {
                game = new object[]
                {
                    "--username", "${auth_player_name}",
                    "--uuid", "${auth_uuid}",
                    "--accessToken", "${auth_access_token}",
                    "--userType", "${user_type}",
                },
                jvm = Array.Empty<object>(),
            },
            libraries = Array.Empty<object>(),
            javaVersion = new { component = "jdk", majorVersion = 17 },
            releaseTime = "2023-06-12T00:00:00Z",
            time = "2023-06-12T00:00:00Z",
        });
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            latest = new { release = "1.20.1", snapshot = "1.20.1" },
            versions = new[]
            {
                new
                {
                    id = "1.20.1",
                    type = "release",
                    url = "https://piston-meta.mojang.com/v1/versions/1.20.1.json",
                    sha1 = Convert.ToHexStringLower(SHA1.HashData(versionJson)),
                    time = "2023-06-12T00:00:00Z",
                    releaseTime = "2023-06-12T00:00:00Z",
                },
            },
        });
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/index.json"
                && request.RequestUri.Host == "meta.prismlauncher.org",
            _ => Bytes("{\"packages\":[]}"u8.ToArray()));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/mc/game/version_manifest_v2.json",
            _ => Bytes(manifest));
        fixture.Http.Map(
            request => request.RequestUri!.AbsolutePath == "/v1/versions/1.20.1.json",
            _ => Bytes(versionJson));
    }

    private static HttpResponseMessage Bytes(byte[] body) => new(System.Net.HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(body),
    };
}
