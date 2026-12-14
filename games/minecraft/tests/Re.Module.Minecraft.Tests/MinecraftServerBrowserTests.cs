using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Servers;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The platform's neutral server browser reads each instance's saved
/// <c>servers.dat</c> through the real editor parser. A row is a saved entry: players, latency and
/// favorites are absent because the file does not carry them.</summary>
public sealed class MinecraftServerBrowserTests
{
    [Fact]
    public async Task AnInstanceWithoutServersReportsAnEmptyList()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");

        var result = await Browser(fixture).ListAsync(new ServerBrowserQuery());

        result.Servers.Should().BeEmpty();
        result.Next.Should().BeNull();
    }

    [Fact]
    public async Task SavedEntriesAreExposedWithoutInventingLiveFacts()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var root = fixture.StorageRoot(instance);
        MinecraftServers.Add(root, "Survival", "play.example.com", hidden: true);
        MinecraftServers.Add(root, "Creative", "[::1]:25566");

        var result = await Browser(fixture).ListAsync(new ServerBrowserQuery());

        result.Servers.Select(server => server.Name).Should().Equal("Creative", "Survival");
        var survival = result.Servers.Single(server => server.Name == "Survival");
        survival.Address.Should().Be("play.example.com");
        survival.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        survival.Id.Should().Be($"{instance}:Survival");
        survival.Status.Should().Be("saved");
        survival.Players.Should().BeNull();
        survival.MaxPlayers.Should().BeNull();
        survival.PingMs.Should().BeNull();
        survival.Favorite.Should().BeFalse();
        survival.PasswordProtected.Should().BeFalse();
        survival.Facts["instance"].Should().Be(instance);
        survival.Facts["hidden"].Should().Be("yes");
        survival.Facts["acceptTextures"].Should().Be("no");
        survival.Facts["icon"].Should().Be("no");
        result.Servers.Select(server => server.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task SearchMatchesEitherTheDisplayNameOrTheAddress()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var root = fixture.StorageRoot(instance);
        MinecraftServers.Add(root, "Survival", "play.example.com");
        MinecraftServers.Add(root, "Creative", "creative.example.org");

        var byName = await Browser(fixture).ListAsync(new ServerBrowserQuery(Search: "surv"));
        byName.Servers.Should().ContainSingle()
            .Which.Name.Should().Be("Survival");

        var byAddress = await Browser(fixture).ListAsync(
            new ServerBrowserQuery(Search: "EXAMPLE.ORG"));
        byAddress.Servers.Should().ContainSingle()
            .Which.Name.Should().Be("Creative");
    }

    [Fact]
    public async Task LimitBoundsTheAlreadySortedRows()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        var root = fixture.StorageRoot(instance);
        MinecraftServers.Add(root, "Charlie", "charlie.example.com");
        MinecraftServers.Add(root, "Alpha", "alpha.example.com");
        MinecraftServers.Add(root, "Bravo", "bravo.example.com");

        var result = await Browser(fixture).ListAsync(new ServerBrowserQuery(Limit: 2));

        result.Servers.Select(server => server.Name).Should().Equal("Alpha", "Bravo");
    }

    [Fact]
    public async Task AnUnreadableListIsSkippedWithoutHidingTheOtherInstance()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var broken = await fixture.CreateInstanceAsync("Broken");
        var healthy = await fixture.CreateInstanceAsync("Healthy");
        Directory.CreateDirectory(fixture.StorageRoot(broken));
        File.WriteAllText(
            Path.Combine(fixture.StorageRoot(broken), MinecraftServers.FileName),
            "not gzip nbt");
        MinecraftServers.Add(fixture.StorageRoot(healthy), "Survival", "play.example.com");

        var result = await Browser(fixture).ListAsync(new ServerBrowserQuery());

        result.Servers.Should().ContainSingle()
            .Which.Facts["instance"].Should().Be(healthy);
        result.Next.Should().Contain(broken);
    }

    [Fact]
    public async Task SavedRowResolvesToTheInstanceLaunchJoinCommand()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        MinecraftServers.Add(fixture.StorageRoot(instance), "Survival", "play.example.com");
        var browser = Browser(fixture);
        var rows = await browser.ListAsync(new ServerBrowserQuery());
        var row = rows.Servers.Should().ContainSingle().Subject;
        row.CanJoin.Should().BeTrue();

        var join = browser.Should().BeAssignableTo<IServerBrowserJoin>().Subject;
        var resolved = await join.ResolveJoinAsync(
            new ServerBrowserJoinRequest(MinecraftPlugin.EcosystemId, row.Id));

        resolved.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        resolved.ServerId.Should().Be(row.Id);
        resolved.SubjectKind.Should().Be(MinecraftPlugin.Kind);
        resolved.SubjectId.Should().Be(instance);
        resolved.Command.Route.Should().Be("minecraft instance launch");
        resolved.Command.Arguments.Should().Equal(
            instance, "--server", "play.example.com", "--port", "25565", "--allow-launch");
        resolved.Summary.Should().Contain("Survival");
    }

    [Fact]
    public async Task JoinResolvesByParsedAddressAndRefusesUnknownOrMalformedRequests()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instance = await fixture.CreateInstanceAsync("Demo");
        MinecraftServers.Add(fixture.StorageRoot(instance), "V6", "[::1]:25566");
        var join = Browser(fixture).Should().BeAssignableTo<IServerBrowserJoin>().Subject;

        var byAddress = await join.ResolveJoinAsync(new ServerBrowserJoinRequest(
            MinecraftPlugin.EcosystemId,
            ServerId: string.Empty,
            Address: "[::1]:25566"));
        byAddress.SubjectId.Should().Be(instance);
        byAddress.Command.Arguments.Should().Equal(
            instance, "--server", "::1", "--port", "25566", "--allow-launch");

        var unknown = () => join.ResolveJoinAsync(new ServerBrowserJoinRequest(
            MinecraftPlugin.EcosystemId, "demo:missing"));
        var unknownFailure = await unknown.Should().ThrowAsync<InvalidOperationException>();
        unknownFailure.Which.Message.Should().Contain(ServerBrowserErrorCodes.JoinUnknown);

        var wrongGame = () => join.ResolveJoinAsync(new ServerBrowserJoinRequest(
            "eco:other", "demo:V6"));
        var wrongFailure = await wrongGame.Should().ThrowAsync<InvalidOperationException>();
        wrongFailure.Which.Message.Should().Contain(ServerBrowserErrorCodes.JoinUnavailable);

        var malformed = () => join.ResolveJoinAsync(new ServerBrowserJoinRequest(
            MinecraftPlugin.EcosystemId, "demo:V6", Address: "not a server"));
        var malformedFailure = await malformed.Should().ThrowAsync<InvalidOperationException>();
        malformedFailure.Which.Message.Should().Contain(ServerBrowserErrorCodes.JoinRefused);
    }

    private static IServerBrowser Browser(MinecraftModuleFixture fixture) =>
        fixture.Host.Services.Find<ServerBrowserRegistry>()!.List()
            .Single(browser => browser.GameId == MinecraftPlugin.EcosystemId);
}
