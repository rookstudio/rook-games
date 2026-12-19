using FluentAssertions;
using Re.Eco.HoYo;
using Re.Product;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoGameStatusTests
{
    [Fact]
    public async Task StatusPublishesClientSideFact()
    {
        using var tree = new TempTree();
        var root = tree.Install();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(root);
        var platform = new TestHoYoPlatform { IsWindows = false };
        var discovery = new HoYoDiscovery(Game.Descriptor, platform, settings);
        using var http = new HttpClient();
        var update = new HoYoClientUpdate(
            Game.Descriptor,
            discovery,
            settings,
            new HoYoVersionSource(http, Game.Descriptor));
        var verify = new HoYoClientVerify(Game.Descriptor, discovery, platform);
        var diagnostics = new HoYoDiagnostics(Game.Descriptor, discovery, platform);
        var captures = new HoYoCaptureSource(Game.Descriptor, discovery);
        var game = new HoYoGameStatus(
            Game.Descriptor,
            discovery,
            update,
            verify,
            platform,
            diagnostics,
            captures);

        var status = await game.InspectAsync();

        status.Facts.Should().ContainKey("side");
        status.Facts["side"].Should().Be("client");
    }
}
