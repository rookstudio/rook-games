using FluentAssertions;
using Re.Eco.Minecraft.Servers;

namespace Re.Module.Minecraft.Tests;

/// <summary>The server-list commands edit an instance's own <c>servers.dat</c> through the real
/// parser and dispatcher: the selected instance is the default, <c>--instance</c> overrides it,
/// and a malformed or missing selection refuses before any file is written.</summary>
public sealed class MinecraftServerTests
{
    [Fact]
    public async Task Adds_lists_and_removes_servers()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var root = fixture.StorageRoot(instance);

        var added = await fixture.Ok(
            "minecraft", "server", "add", "Survival", "play.example.com",
            "--hidden", "--accept-textures");
        (added.StandardOutput + added.StandardError).Should().Contain("Survival");

        var listed = MinecraftServers.List(root).Should().ContainSingle().Subject;
        listed.Name.Should().Be("Survival");
        listed.Port.Should().Be(25565);
        listed.Hidden.Should().BeTrue();
        listed.AcceptTextures.Should().BeTrue();

        var listing = await fixture.Ok("minecraft", "server", "list");
        (listing.StandardOutput + listing.StandardError)
            .Should().Contain("Survival").And.Contain("play.example.com");

        var unconfirmed = await fixture.Host.RunAsync(
            "minecraft", "server", "remove", "Survival");
        unconfirmed.Succeeded.Should().BeFalse();
        (unconfirmed.StandardOutput + unconfirmed.StandardError).Should().Contain("--yes");
        MinecraftServers.List(root).Should().ContainSingle();

        await fixture.Ok("minecraft", "server", "remove", "Survival", "--yes");
        MinecraftServers.List(root).Should().BeEmpty();
    }

    [Fact]
    public async Task Defaults_the_port_and_accepts_ipv6()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var root = fixture.StorageRoot(instance);

        await fixture.Ok("minecraft", "server", "add", "Local", "[::1]:25566");
        await fixture.Ok("minecraft", "server", "add", "Bare", "2001:db8::1");
        await fixture.Ok("minecraft", "server", "add", "Named", "example.com", "--port", "25567");

        var servers = MinecraftServers.List(root);
        servers.Select(server => server.Address).Should().BeEquivalentTo(
            "[::1]:25566", "[2001:db8::1]", "example.com:25567");
        servers.Single(server => server.Name == "Local").Port.Should().Be(25566);
        servers.Single(server => server.Name == "Bare").Port.Should().Be(25565);
    }

    [Fact]
    public async Task A_malformed_file_is_refused_and_left_alone()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var path = Path.Combine(fixture.StorageRoot(instance), "servers.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var garbage = new byte[] { 1, 2, 3, 4, 5 };
        File.WriteAllBytes(path, garbage);

        var run = await fixture.Host.RunAsync(
            "minecraft", "server", "add", "Anything", "example.com");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError).Should().Contain("unreadable");
        File.ReadAllBytes(path).Should().Equal(garbage);
    }

    [Fact]
    public async Task No_selected_instance_is_a_refusal()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();

        var run = await fixture.Host.RunAsync("minecraft", "server", "list");

        run.Succeeded.Should().BeFalse();
        (run.StandardOutput + run.StandardError)
            .Should().Contain("No Minecraft instance is selected");
    }

    [Fact]
    public async Task Instance_option_targets_a_sibling_instead_of_the_selection()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var first = await fixture.CreateInstanceAsync("First");
        var second = await fixture.CreateInstanceAsync("Second");
        await fixture.Ok("minecraft", "instance", "use", "First");

        await fixture.Ok(
            "minecraft", "server", "add", "Sibling", "sibling.example.com",
            "--instance", "Second");

        MinecraftServers.List(fixture.StorageRoot(second)).Should().ContainSingle();
        MinecraftServers.List(fixture.StorageRoot(first)).Should().BeEmpty();
        File.Exists(Path.Combine(fixture.StorageRoot(first), "servers.dat")).Should().BeFalse();

        var listing = await fixture.Ok(
            "--json", "minecraft", "server", "list", "--instance", "Second");
        listing.StandardOutput.Should().Contain("Sibling");
    }
}
